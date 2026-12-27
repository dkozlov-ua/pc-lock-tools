using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using PcLockTools.Core;
using PcLockTools.Services;
using PcLockTools.ViewModels;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>The update button: check, offer, install.</summary>
    public sealed class UpdateViewModelTests : IDisposable
    {
        private readonly TempDataScope _data = new();
        private readonly FakeUpdater _updater = new();
        private readonly UpdateViewModel _viewModel;
        private bool _exited;

        public UpdateViewModelTests() => _viewModel = new UpdateViewModel(_updater, () => _exited = true);

        public void Dispose() => _data.Dispose();

        [Fact]
        public async Task The_latest_version_stays()
        {
            await _viewModel.ActAsync();

            Assert.Equal("You have the latest version.", _viewModel.Status);
            Assert.Equal("Check for updates", _viewModel.ActionText);
            Assert.False(_viewModel.IsBusy);
        }

        [Fact]
        public async Task A_newer_release_is_offered_then_installed_and_the_app_exits()
        {
            _updater.Result = FakeUpdater.Newer();
            await _viewModel.ActAsync();
            Assert.Equal("Update to 1.1.0", _viewModel.ActionText);
            Assert.Equal("What is new", _viewModel.Notes);
            Assert.Empty(_updater.Started);

            await _viewModel.ActAsync();
            Assert.Equal(("setup.exe", "abc"), Assert.Single(_updater.Started));
            Assert.True(_exited);
        }

        [Fact]
        public async Task A_dev_run_is_sent_to_the_release_page()
        {
            _updater.IsInstallation = false;
            _updater.Result = FakeUpdater.Newer();
            await _viewModel.ActAsync();

            Assert.Contains(UpdateService.ReleasesPageUrl, _viewModel.Status, StringComparison.Ordinal);
            await _viewModel.ActAsync(); // checks again, installs nothing
            Assert.Empty(_updater.Started);
        }

        [Fact]
        public async Task A_failed_check_says_why()
        {
            _updater.CheckFailure = new HttpRequestException("no route");
            await _viewModel.ActAsync();

            Assert.Equal("Could not check for updates: no route", _viewModel.Status);
            Assert.False(_viewModel.IsBusy);
        }

        [Fact]
        public async Task A_failed_download_or_setup_can_be_tried_again()
        {
            _updater.Result = FakeUpdater.Newer();
            await _viewModel.ActAsync();
            _updater.DownloadFailure = new IOException("disk full");
            await _viewModel.ActAsync();
            Assert.Equal("The update failed: disk full", _viewModel.Status);
            Assert.Equal("Update to 1.1.0", _viewModel.ActionText);

            _updater.DownloadFailure = null;
            _updater.InstallFailure = new InvalidDataException("another file");
            await _viewModel.ActAsync();
            Assert.False(_exited);

            _updater.InstallFailure = null;
            await _viewModel.ActAsync();
            Assert.True(_exited);
        }

        [Fact]
        public async Task Long_notes_are_cut()
        {
            _updater.Result = FakeUpdater.Newer(new string('x', 5000));
            await _viewModel.ActAsync();

            Assert.True(_viewModel.Notes.Length <= UpdateViewModel.MaxNotesLength + 2);
        }
    }
}
