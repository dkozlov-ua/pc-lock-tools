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
        internal const int ShownEvents = 5;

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
        private readonly TimeProvider _time;
        private bool _started;

        public MainViewModel(SettingsStore settings, IAwayGuard guard, IServiceLink service, IUpdater updater, IStartupRegistration startup,
            Action<Action> post, Action exit, Action<string>? openFolder = null, Func<bool>? modernStandbyAsks = null, TimeProvider? time = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _guard = guard ?? throw new ArgumentNullException(nameof(guard));
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _startup = startup ?? throw new ArgumentNullException(nameof(startup));
            _post = post ?? throw new ArgumentNullException(nameof(post));
            _modernStandbyAsks = modernStandbyAsks ?? (() => false);
            _time = time ?? TimeProvider.System;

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

        private string _status = string.Empty;
        /// <summary>What happens when you are away, in a sentence.</summary>
        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        private string _problem = string.Empty;
        /// <summary>What keeps PC lock tools from doing that; empty when nothing does.</summary>
        public string Problem
        {
            get => _problem;
            private set
            {
                if (SetProperty(ref _problem, value)) OnPropertyChanged(nameof(HasProblem));
            }
        }

        public bool HasProblem => Problem.Length > 0;

        private string _wakeStatus = string.Empty;
        /// <summary>Who asks for the password at a wake now.</summary>
        public string WakeStatus
        {
            get => _wakeStatus;
            private set => SetProperty(ref _wakeStatus, value);
        }

        private IReadOnlyList<EventLine> _events = [];
        public IReadOnlyList<EventLine> Events
        {
            get => _events;
            private set
            {
                if (_events.SequenceEqual(value)) return;
                _events = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasEvents));
            }
        }

        public bool HasEvents => Events.Count > 0;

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

        public bool LockWhileAwake
        {
            get => _settings.Current.LockWhileAwake;
            set
            {
                Save(s => s with { LockWhileAwake = value });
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
            OnPropertyChanged(nameof(LockWhileAwake));

            HandoverState? windows = _service.State;
            string limit = Durations.InWords(s.AwayMinutes);
            Status = !s.Enabled
                ? windows == null ? "PC lock tools doesn't lock this PC."
                    : windows.WindowsAsks ? "PC lock tools doesn't lock this PC. Windows asks for your password at every wake."
                    : "PC lock tools doesn't lock this PC, and Windows doesn't ask for your password at a wake."
                : s.LockWhileAwake
                    ? $"Locks {limit} after you last touch the keyboard or mouse. Time asleep counts."
                    : $"Locks at a wake when you last touched the keyboard or mouse {limit} ago or more. While the PC stays awake, it isn't locked.";
            WakeStatus = windows == null ? _service.IsMissing ? "Windows asks (no service)" : "…"
                : windows.WindowsAsks ? "Windows asks every time"
                : s.Enabled ? "PC lock tools decides" : "Nobody asks";

            Problem = _settings.Problem ?? (!s.Enabled ? windows?.Problem : _guard.Problem ?? windows?.Problem ??
                (_service.IsMissing ? NoServiceText : _modernStandbyAsks() ? ModernStandbyText : null)) ?? string.Empty;
            State = HasProblem ? LockState.Attention : s.Enabled ? LockState.On : LockState.Off;

            Events = [.. _guard.Events.Take(ShownEvents).Select(Line)];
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

        private EventLine Line(GuardEvent e)
        {
            DateTime at = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(e.AtUtc, DateTimeKind.Utc), _time.LocalTimeZone);
            // "t" is the short time only on its own: in "ddd t" it is the first letter of AM or PM.
            string time = at.ToString("t", CultureInfo.CurrentCulture);
            if (at.Date != _time.GetLocalNow().Date) time = at.ToString("ddd", CultureInfo.CurrentCulture) + " " + time;
            string away = Durations.Brief(e.Away);
            return e.Kind switch
            {
                GuardEventKind.Locked => new EventLine(time, $"Locked after {away} away", false),
                GuardEventKind.LockFailed => new EventLine(time, $"Could not lock after {away} away", true),
                _ => new EventLine(time, $"Woke after {away} away, not locked", false),
            };
        }

        public void Dispose()
        {
            _settings.Changed -= OnChanged;
            _guard.Changed -= OnChanged;
            _service.Changed -= OnChanged;
        }
    }
}
