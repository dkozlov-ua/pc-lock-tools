using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using PcLockTools.Core;
using PcLockTools.Services;
using PcLockTools.ViewModels;

namespace PcLockTools
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design", "CA1001:Types that own disposable fields should be disposable",
        Justification = "WPF owns the Application's lifetime; OnExit disposes them.")]
    public partial class App : Application
    {
        private ServiceLink? _service;
        private AwayGuard? _guard;
        private MainViewModel? _viewModel;
        private MainWindow? _window;
        private TrayIcon? _tray;
        private ScreenPowerNotification? _screen;
        private RegisteredWaitHandle? _showWait;

        /// <summary>
        /// Set by Program.Main alone. WPF queues OnStartup from the Application's constructor, not
        /// from Run: a test that only wants the resources would start the real app too, and that
        /// one guards the real session, which it can lock.
        /// </summary>
        internal bool IsStartedByMain { get; init; }

        protected override void OnStartup(StartupEventArgs e)
        {
            if (!IsStartedByMain) return;

            // The file sink first: a WinExe's console output goes nowhere.
            Log.Initialize();
            try
            {
                Log.Info($"App.OnStartup: starting {Program.Version}{AppInstance.Suffix}{(Program.IsDryRun ? " (dry run)" : string.Empty)}...");
                base.OnStartup(e);

                Simulator? simulator = Simulator.FromEnvironment();
                var updater = new UpdateService();
                StartupManager.EnableByDefaultForFreshInstall(updater.IsInstallation);
                // Self-heal a stale Run value (another path, an old command line) so logon never
                // starts an old binary. Installations only: a dev run must not steal it.
                StartupManager.RepairIfStale(updater.IsInstallation);
                UpdateService.DeleteDownloadedSetups();

                var settings = new SettingsStore();
                ISession session = simulator != null ? simulator : Program.IsDryRun ? new DryRunSession() : new WindowsSession();
                _guard = new AwayGuard(session, settings);
                _service = new ServiceLink(ServicePipe.PipeName(AppInstance.Suffix), settings);

                _viewModel = new MainViewModel(settings, _guard, _service, updater, StartupManager.Instance,
                    post: action => Dispatcher.BeginInvoke(action),
                    exit: Shutdown,
                    openFolder: simulator != null
                        ? path => Log.Info($"Simulator: would open {path}.")
                        : path => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose(),
                    modernStandbyAsks: simulator != null ? null : ModernStandby.AsksOnItsOwn);
                _window = new MainWindow(_viewModel);
                MainWindow = _window;
                _viewModel.Start();
                _tray = new TrayIcon(_viewModel, toggleWindow: _window.Toggle, showWindow: _window.ShowFlyout, exit: Shutdown);

                if (simulator == null)
                {
                    SystemEvents.SessionSwitch += OnSessionSwitch;
                    SystemEvents.PowerModeChanged += OnPowerModeChanged;
                    // In Modern Standby the first sign of a wake is the screen.
                    _screen = ScreenPowerNotification.TryRegister(state => { if (state == ScreenPower.On) _guard?.Check(); });
                }
                // Watching before the service hears of it: it turns Windows' own lock off.
                _guard.Start();
                // A dry run locks nothing, so Windows must go on asking.
                if (!Program.IsDryRun) _service.Start();

                // A second launch (the Start menu shortcut, say) opens this window.
                if (Program.ShowSignal is { } signal)
                {
                    _showWait = ThreadPool.RegisterWaitForSingleObject(signal,
                        (_, _) => Dispatcher.BeginInvoke(() => _window?.ShowFlyout()),
                        null, Timeout.Infinite, executeOnlyOnce: false);
                }

                if (!Program.StartsInBackground) _window.ShowFlyout();

                Log.Info("App.OnStartup: started.");
            }
            catch (Exception ex)
            {
                Log.Error("CRITICAL STARTUP ERROR: " + ex);
                Shutdown(-1);
            }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            Log.Info($"App: session {e.Reason}.");
            if (e.Reason == SessionSwitchReason.SessionUnlock) _guard?.Unlocked();
            else _guard?.Check();
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.StatusChange) return;
            Log.Info($"App: {(e.Mode == PowerModes.Resume ? "the PC woke up" : "the PC goes to sleep")}.");
            if (e.Mode == PowerModes.Resume) _guard?.Woke();
            else _guard?.Check(); // the last input before the sleep, to the second
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // Static events: they would keep the app's objects alive and call them.
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _screen?.Dispose();
            _showWait?.Unregister(null);
            _viewModel?.Dispose();
            // The service first: Windows has its own lock back before this one stops watching.
            _service?.Dispose();
            _guard?.Dispose();
            _tray?.Dispose();
            _window?.CloseForExit();
            Log.Info("App: exited.");
            base.OnExit(e);
        }

        // Once per session, so a handler that keeps throwing doesn't open a dialog each time the
        // previous one closes.
        private bool _crashDialogShown;

        private void App_DispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("CRITICAL RUNTIME ERROR: " + e.Exception);
            e.Handled = true;
            if (_crashDialogShown) return;
            _crashDialogShown = true;

            try
            {
                MessageBox.Show(
                    $"{e.Exception.Message}\n\nPC lock tools keeps running. The details are in {AppPaths.LogFile}.",
                    "PC lock tools: something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception dialogEx)
            {
                Log.Error($"App: crash dialog failed to show: {dialogEx}");
            }
        }
    }
}
