using System;
using System.Globalization;
using System.IO;
using System.Linq;
using PcLockTools.Core;
using PcLockTools.Services;
using PcLockTools.ViewModels;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>What the window says and saves.</summary>
    public sealed class MainViewModelTests : IDisposable
    {
        private readonly TempDataScope _data = new();
        private readonly SettingsStore _settings = new();
        private readonly FakeGuard _guard = new();
        private readonly FakeServiceLink _service = new();
        private readonly FakeStartupRegistration _startup = new();
        private readonly MainViewModel _viewModel;
        private bool _modernStandbyAsks;
        private string? _opened;

        public MainViewModelTests()
        {
            _viewModel = new MainViewModel(_settings, _guard, _service, new FakeUpdater(), _startup,
                post: action => action(), exit: () => { }, openFolder: path => _opened = path, modernStandbyAsks: () => _modernStandbyAsks);
            _viewModel.Start();
        }

        public void Dispose()
        {
            _viewModel.Dispose();
            _data.Dispose();
        }

        private string Chosen => _viewModel.Choices.Single(c => c.IsChosen).Key;

        private ChoiceViewModel Choice(string key) => _viewModel.Choices.Single(c => c.Key == key);

        [Fact]
        public void It_opens_on_an_hour()
        {
            Assert.Equal(["Off", "15", "30", "60", "120", "Custom"], _viewModel.Choices.Select(c => c.Key));
            Assert.Equal("60", Chosen);
            Assert.Equal("Locks 1 hour after you last touch the keyboard or mouse. Time asleep counts.", _viewModel.Status);
            Assert.Equal("PC lock tools decides", _viewModel.WakeStatus);
            Assert.Equal(LockState.On, _viewModel.State);
            Assert.False(_viewModel.HasProblem);
            Assert.False(_viewModel.HasEvents);
        }

        [Fact]
        public void A_button_saves_its_time_and_unchecks_the_others()
        {
            Choice("15").IsChosen = true;

            Assert.Equal(15, _settings.Current.AwayMinutes);
            Assert.Equal("15", Chosen);
        }

        [Fact]
        public void Off_keeps_the_time_for_the_next_on()
        {
            Choice("30").IsChosen = true;
            Choice("Off").IsChosen = true;
            _service.Set(new HandoverState(WindowsAsks: true, null));

            Assert.False(_settings.Current.Enabled);
            Assert.Equal(30, _settings.Current.PresetMinutes);
            Assert.Equal(LockState.Off, _viewModel.State);
            Assert.Equal("PC lock tools doesn't lock this PC. Windows asks for your password at every wake.", _viewModel.Status);
            Assert.Equal("Windows asks every time", _viewModel.WakeStatus);
        }

        [Fact]
        public void Off_says_so_when_windows_never_asked_either()
        {
            _viewModel.Choose("Off");
            _service.Set(new HandoverState(WindowsAsks: false, null));

            Assert.Contains("Windows doesn't ask", _viewModel.Status, StringComparison.Ordinal);
            Assert.Equal("Nobody asks", _viewModel.WakeStatus);
        }

        [Fact]
        public void The_custom_time_is_saved_as_it_is_typed()
        {
            Assert.Equal("240", _viewModel.CustomText);
            Assert.Equal("4 hours", Choice("Custom").Hint);

            _viewModel.CustomText = "9";
            Assert.Equal("9", _viewModel.CustomText); // not taken back while typing
            _viewModel.CustomText = "90";
            _viewModel.Choose("Custom");

            Assert.Equal(90, _settings.Current.AwayMinutes);
            Assert.Equal("1 h 30 min", Choice("Custom").Hint);
            Assert.Contains("Locks 1 h 30 min after", _viewModel.Status, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("-5")]
        [InlineData("1.5")]
        [InlineData("abc")]
        [InlineData("10081")]
        public void A_custom_time_that_is_none_is_refused_and_forgotten_on_closing(string typed)
        {
            _viewModel.CustomText = typed;
            _service.Set(new HandoverState(true, null)); // something else changes meanwhile

            Assert.Equal(typed, _viewModel.CustomText);
            Assert.True(_viewModel.HasCustomProblem);
            Assert.Equal(240, _settings.Current.CustomMinutes);

            _viewModel.OnHidden();
            Assert.Equal("240", _viewModel.CustomText);
            Assert.False(_viewModel.HasCustomProblem);
        }

        [Fact]
        public void An_idle_pc_left_alone_is_described_as_such()
        {
            _viewModel.LockWhileAwake = false;

            Assert.False(_settings.Current.LockWhileAwake);
            Assert.StartsWith("Locks at a wake when", _viewModel.Status, StringComparison.Ordinal);
        }

        [Fact]
        public void A_missing_service_is_a_problem_only_once_it_is_known()
        {
            _service.Set(null);
            Assert.False(_viewModel.HasProblem); // still connecting

            _service.Set(null, missing: true);
            Assert.Equal(MainViewModel.NoServiceText, _viewModel.Problem);
            Assert.Equal(LockState.Attention, _viewModel.State);

            _viewModel.Choose("Off"); // off, Windows asking is what the user wants
            Assert.False(_viewModel.HasProblem);
            Assert.Equal(LockState.Off, _viewModel.State);
        }

        [Fact]
        public void What_the_service_and_the_guard_report_is_shown()
        {
            _service.Set(new HandoverState(true, "A policy decides."));
            Assert.Equal("A policy decides.", _viewModel.Problem);

            _guard.Set("Windows refused to lock.");
            Assert.Equal("Windows refused to lock.", _viewModel.Problem);

            _guard.Set();
            _service.Set(new HandoverState(false, null));
            Assert.False(_viewModel.HasProblem);
        }

        [Fact]
        public void Modern_standby_is_looked_at_again_when_the_window_opens()
        {
            _modernStandbyAsks = true;
            _viewModel.OnOpening();
            Assert.Equal(MainViewModel.ModernStandbyText, _viewModel.Problem);

            _modernStandbyAsks = false;
            _viewModel.OnOpening();
            Assert.False(_viewModel.HasProblem);
        }

        [Fact]
        public void The_latest_decisions_are_listed()
        {
            DateTime now = DateTime.UtcNow;
            _guard.Set(null,
                new GuardEvent(now, GuardEventKind.Locked, TimeSpan.FromMinutes(95), true),
                new GuardEvent(now.AddDays(-2), GuardEventKind.StayedUnlocked, TimeSpan.FromMinutes(22), true),
                new GuardEvent(now.AddDays(-3), GuardEventKind.LockFailed, TimeSpan.FromMinutes(61), false));

            Assert.Equal(["Locked after 1 h 35 min away", "Woke after 22 min away, not locked", "Could not lock after 1 h 1 min away"],
                _viewModel.Events.Select(e => e.Text));
            Assert.Equal([false, false, true], _viewModel.Events.Select(e => e.IsProblem));
            Assert.True(_viewModel.HasEvents);
        }

        [Theory]
        [InlineData("HH:mm", "16:25", "Sat 16:25")]
        [InlineData("h:mm tt", "4:25 PM", "Sat 4:25 PM")]
        public void A_decision_has_its_time_and_before_today_its_day(string shortTime, string today, string yesterday)
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.DateTimeFormat.ShortTimePattern = shortTime;
            CultureInfo.CurrentCulture = culture;
            try
            {
                var time = new FixedTime(new DateTimeOffset(2026, 12, 27, 18, 0, 0, TimeSpan.Zero)); // a Sunday
                using var viewModel = new MainViewModel(_settings, _guard, _service, new FakeUpdater(), _startup,
                    post: action => action(), exit: () => { }, time: time);
                viewModel.Start();
                var at = new DateTime(2026, 12, 27, 16, 25, 0, DateTimeKind.Utc);
                _guard.Set(null,
                    new GuardEvent(at, GuardEventKind.Locked, TimeSpan.FromMinutes(60), true),
                    new GuardEvent(at.AddDays(-1), GuardEventKind.Locked, TimeSpan.FromMinutes(60), true));

                Assert.Equal([today, yesterday], viewModel.Events.Select(e => e.Time));
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        private sealed class FixedTime(DateTimeOffset now) : TimeProvider
        {
            public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

            public override DateTimeOffset GetUtcNow() => now;
        }

        [Fact]
        public void Only_a_few_decisions_are_listed()
        {
            _guard.Set(null, [.. Enumerable.Range(0, 12).Select(i =>
                new GuardEvent(DateTime.UtcNow.AddMinutes(-i), GuardEventKind.Locked, TimeSpan.FromMinutes(60 + i), false))]);

            Assert.Equal(MainViewModel.ShownEvents, _viewModel.Events.Count);
            Assert.Equal("Locked after 1 h away", _viewModel.Events[0].Text);
        }

        [Fact]
        public void A_change_that_cannot_be_saved_goes_back_with_the_reason()
        {
            Directory.CreateDirectory(AppPaths.SettingsFile); // a folder where the file goes

            Choice("15").IsChosen = true;

            Assert.Equal("60", Chosen);
            Assert.True(_viewModel.HasProblem);
        }

        [Fact]
        public void Start_with_windows_shows_what_the_registry_took()
        {
            _viewModel.StartWithWindows = true;
            Assert.True(_startup.IsEnabled);

            _startup.Refuses = true;
            _viewModel.StartWithWindows = false;
            Assert.True(_viewModel.StartWithWindows);
            Assert.True(_viewModel.HasStartupProblem);
        }

        [Fact]
        public void The_data_folder_opens()
        {
            _viewModel.OpenDataFolderCommand.Execute(null);

            Assert.Equal(AppPaths.DataDir, _opened);
        }
    }
}
