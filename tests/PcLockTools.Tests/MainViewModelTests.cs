using System;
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
            Assert.Equal(LockState.On, _viewModel.State);
            Assert.False(_viewModel.HasProblem);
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
        public void The_sleep_option_is_the_opposite_of_the_saved_setting()
        {
            // settings.json kept its LockWhileAwake when the option was turned around in 1.1.0, so an
            // update locks just as before.
            Assert.True(_settings.Current.LockWhileAwake);
            Assert.False(_viewModel.OnlyAfterSleep);

            _viewModel.OnlyAfterSleep = true;
            Assert.False(_settings.Current.LockWhileAwake);

            _settings.TryUpdate(s => s with { LockWhileAwake = true });
            Assert.False(_viewModel.OnlyAfterSleep);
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

            _guard.Set(null);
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
