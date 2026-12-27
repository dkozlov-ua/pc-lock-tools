using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcLockTools.Core;
using PcLockTools.Services;

namespace PcLockTools.ViewModels
{
    /// <summary>
    /// The window. Every control saves at once, and every saved change (from here or the tray menu)
    /// comes back through <see cref="SettingsStore.Changed"/> and <see cref="Refresh"/>, which
    /// shows it. Events from other threads are posted to the UI thread first.
    /// </summary>
    public sealed class MainViewModel : ObservableObject, IDisposable
    {
        internal const string OffKey = "Off";
        internal const string CustomKey = "Custom";

        internal const string NoServiceText =
            "The PC lock tools service isn't running, so Windows asks for your password at every wake. Install PC lock tools again if this stays.";
        internal const string ModernStandbyText =
            "This PC has Modern Standby, and Windows also asks on its own. In Windows Settings > Accounts > Sign-in options, set \"If you've been away, when should Windows require you to sign in again?\" to Never.";

        private readonly SettingsStore _settings;
        private readonly IAwayGuard _guard;
        private readonly IServiceLink _service;
        private readonly IStartupRegistration _startup;
        private readonly Action<Action> _post;
        private readonly Func<bool> _modernStandbyAsks;
        private bool _started;

        public MainViewModel(SettingsStore settings, IAwayGuard guard, IServiceLink service, IUpdater updater, IStartupRegistration startup,
            Action<Action> post, Action exit, Action<string>? openFolder = null, Func<bool>? modernStandbyAsks = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _guard = guard ?? throw new ArgumentNullException(nameof(guard));
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _startup = startup ?? throw new ArgumentNullException(nameof(startup));
            _post = post ?? throw new ArgumentNullException(nameof(post));
            _modernStandbyAsks = modernStandbyAsks ?? (() => false);

            Update = new UpdateViewModel(updater, exit);
            Choices =
            [
                new ChoiceViewModel(OffKey, "Off", Choose),
                .. AppSettings.Presets.Select(m => new ChoiceViewModel(m.ToString(CultureInfo.InvariantCulture), Durations.InWords(m), Choose)),
                new ChoiceViewModel(CustomKey, "Custom", Choose),
            ];
            ExitCommand = new RelayCommand(exit);
            OpenDataFolderCommand = new RelayCommand(() => openFolder?.Invoke(AppPaths.DataDir));
        }

        public UpdateViewModel Update { get; }

        /// <summary>The big buttons: Off, the times, Custom.</summary>
        public IReadOnlyList<ChoiceViewModel> Choices { get; }

        public IRelayCommand ExitCommand { get; }
        public IRelayCommand OpenDataFolderCommand { get; }

        private LockState _state = LockState.On;
        /// <summary>What the tray icon shows.</summary>
        public LockState State
        {
            get => _state;
            private set => SetProperty(ref _state, value);
        }

        private string _problem = string.Empty;
        /// <summary>What keeps PC lock tools from locking as chosen; empty when nothing does.</summary>
        public string Problem
        {
            get => _problem;
            private set
            {
                if (SetProperty(ref _problem, value)) OnPropertyChanged(nameof(HasProblem));
            }
        }

        public bool HasProblem => Problem.Length > 0;

        private string _customText = string.Empty;
        /// <summary>The custom time in minutes, as typed. Saved once it is a number in range.</summary>
        public string CustomText
        {
            get => _customText;
            set
            {
                if (!SetProperty(ref _customText, value ?? string.Empty)) return;
                bool valid = TryParseMinutes(_customText, out int minutes);
                CustomProblem = valid ? string.Empty : $"A whole number of minutes, from {AppSettings.MinMinutes} to {AppSettings.MaxMinutes} (a week).";
                if (valid) Save(s => s with { CustomMinutes = minutes });
            }
        }

        private string _customProblem = string.Empty;
        public string CustomProblem
        {
            get => _customProblem;
            private set
            {
                if (SetProperty(ref _customProblem, value)) OnPropertyChanged(nameof(HasCustomProblem));
            }
        }

        public bool HasCustomProblem => CustomProblem.Length > 0;

        /// <summary>Only an absence in which the PC slept locks it: the opposite of <see cref="AppSettings.LockWhileAwake"/>.</summary>
        public bool OnlyAfterSleep
        {
            get => !_settings.Current.LockWhileAwake;
            set
            {
                Save(s => s with { LockWhileAwake = !value });
                OnPropertyChanged();
            }
        }

        public bool StartWithWindows
        {
            get => _startup.IsEnabled;
            set
            {
                StartupProblem = _startup.TrySetEnabled(value) ? string.Empty : "Start with Windows could not be changed; see the log.";
                OnPropertyChanged();
            }
        }

        private string _startupProblem = string.Empty;
        public string StartupProblem
        {
            get => _startupProblem;
            private set
            {
                if (SetProperty(ref _startupProblem, value)) OnPropertyChanged(nameof(HasStartupProblem));
            }
        }

        public bool HasStartupProblem => StartupProblem.Length > 0;

        public void Start()
        {
            if (_started) return;
            _started = true;
            _settings.Changed += OnChanged;
            _guard.Changed += OnChanged;
            _service.Changed += OnChanged;
            Refresh();
        }

        /// <summary>Off, a time or Custom: from a button or the tray menu.</summary>
        public void Choose(string key) => Save(s => key switch
        {
            OffKey => s with { Enabled = false },
            CustomKey => s with { Enabled = true, UseCustom = true },
            _ => s with { Enabled = true, UseCustom = false, PresetMinutes = int.Parse(key, CultureInfo.InvariantCulture) },
        });

        /// <summary>The window is about to open: show what may have changed without a word, such as Windows' own settings.</summary>
        public void OnOpening()
        {
            Refresh();
            OnPropertyChanged(nameof(StartWithWindows));
        }

        /// <summary>The window hid: a custom time left half-typed goes back to the saved one.</summary>
        public void OnHidden() => ShowCustom(force: true);

        private void Save(Func<AppSettings, AppSettings> change)
        {
            // Refused (the disk is full, say): the controls go back to what is saved, with the reason.
            if (!_settings.TryUpdate(change)) Refresh();
        }

        private void OnChanged() => _post(Refresh);

        internal void Refresh()
        {
            AppSettings s = _settings.Current;
            string chosen = !s.Enabled ? OffKey : s.UseCustom ? CustomKey : s.PresetMinutes.ToString(CultureInfo.InvariantCulture);
            foreach (ChoiceViewModel choice in Choices)
            {
                choice.ShowChosen(choice.Key == chosen);
                if (choice.Key == CustomKey) choice.Hint = Durations.InWords(s.CustomMinutes);
            }
            ShowCustom(force: false);
            OnPropertyChanged(nameof(OnlyAfterSleep));

            HandoverState? windows = _service.State;
            Problem = _settings.Problem ?? (!s.Enabled ? windows?.Problem : _guard.Problem ?? windows?.Problem ??
                (_service.IsMissing ? NoServiceText : _modernStandbyAsks() ? ModernStandbyText : null)) ?? string.Empty;
            State = HasProblem ? LockState.Attention : s.Enabled ? LockState.On : LockState.Off;
        }

        private void ShowCustom(bool force)
        {
            // Not over what is being typed: "9" on the way to "90" is saved as it goes, and comes back here.
            int saved = _settings.Current.CustomMinutes;
            if (!force && (HasCustomProblem || (TryParseMinutes(_customText, out int typed) && typed == saved))) return;
            CustomProblem = string.Empty;
            SetProperty(ref _customText, saved.ToString(CultureInfo.InvariantCulture), nameof(CustomText));
        }

        private static bool TryParseMinutes(string text, out int minutes) =>
            int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out minutes) &&
            minutes is >= AppSettings.MinMinutes and <= AppSettings.MaxMinutes;

        public void Dispose()
        {
            _settings.Changed -= OnChanged;
            _guard.Changed -= OnChanged;
            _service.Changed -= OnChanged;
        }
    }
}
