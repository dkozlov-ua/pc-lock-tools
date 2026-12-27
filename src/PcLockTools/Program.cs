using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using PcLockTools.Core;
using PcLockTools.Services;

namespace PcLockTools
{
    /// <summary>
    /// Process entry point. The smoke test and the single-instance guard decide before WPF starts
    /// whether there is a window to run at all, so the entry point is here (StartupObject in
    /// the csproj) rather than App.xaml's.
    ///
    /// Command line:
    ///   (none)                    open the window, or the running app's window
    ///   --background              start in the tray without opening the window (logon, an update's relaunch)
    ///   --dry-run                 never lock: write to the log what would have been. For trying a build by hand
    ///   --smoke --data-dir &lt;dir&gt;  the packaging check: compose the app's services against a throwaway folder
    /// </summary>
    public static class Program
    {
        // Held for the whole life of the process. In a static field so the GC never collects it
        // (and releases the mutex) while the app runs.
        private static Mutex? _singleInstanceMutex;

        // installer\PcLockTools.iss waits on this for the app to exit before it replaces the files:
        // InstallerScriptTests pins it. A named AppInstance appends its suffix.
        internal const string SingleInstanceMutexName = "Local\\PcLockTools-SingleInstance";

        internal const string DryRunArgument = "--dry-run";

        // Set by a second launch: the running window opens.
        private static string ShowSignalName => $"Local\\PcLockTools{AppInstance.Suffix}-Show";

        internal static EventWaitHandle? ShowSignal { get; private set; }

        internal static bool StartsInBackground { get; private set; }

        internal static bool IsDryRun { get; private set; }

        internal static string Version =>
            "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?");

        [STAThread]
        public static int Main(string[] args)
        {
            if (HasArgument(args, "--smoke"))
                return RunLaunchSmoke(args);

            // Two would lock twice and quarrel over settings.json. "Local\": one per signed-in user session.
            _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName + AppInstance.Suffix, out bool createdNew);
            if (!createdNew)
            {
                // A plain second launch, such as the Start menu shortcut: open the running window.
                if (!HasArgument(args, StartupManager.BackgroundArgument))
                {
                    try
                    {
                        using var running = EventWaitHandle.OpenExisting(ShowSignalName);
                        running.Set();
                    }
                    catch (Exception ex) { try { Log.Info($"Could not ask the running app to open: {ex.Message}"); } catch { } }
                }
                return 0;
            }

            StartsInBackground = HasArgument(args, StartupManager.BackgroundArgument);
            IsDryRun = HasArgument(args, DryRunArgument);
            ShowSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);

            var app = new App { IsStartedByMain = true };
            app.InitializeComponent();
            return app.Run();
        }

        private static bool HasArgument(string[] args, string name) =>
            args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>The packaging check (scripts\Test-PublishOutput.ps1): can the published app compose itself.</summary>
        private static int RunLaunchSmoke(string[] args)
        {
            try
            {
                int at = Array.FindIndex(args, a => string.Equals(a, "--data-dir", StringComparison.OrdinalIgnoreCase));
                if (at < 0 || at + 1 >= args.Length) throw new ArgumentException("--data-dir is required for --smoke.");
                AppPaths.UseDataDirectoryForCurrentProcess(args[at + 1]);
                Directory.CreateDirectory(AppPaths.DataDir);
                Log.Initialize(AppPaths.LogFile);
                Log.Info($"Launch smoke: starting {Version}, data dir {AppPaths.DataDir}.");

                var settings = new SettingsStore();
                // Read, never locked: that Windows answers the published build.
                SessionReading reading = new WindowsSession().Read();
                Log.Info($"Launch smoke: idle for {reading.Idle}, locked: {reading.IsLocked}.");
                using (var guard = new AwayGuard(new DryRunSession(), settings)) guard.Check();
                var icon = TrayIconRenderer.RenderIco(LockState.On, [16, 32]);
                Log.Info($"Launch smoke: tray icon drawn ({icon.Length} bytes).");

                Log.Info("Launch smoke: completed.");
                return File.Exists(AppPaths.LogFile) ? 0 : 2;
            }
            catch (Exception ex)
            {
                try { Log.Error("Launch smoke failed: " + ex); } catch { }
                return 2;
            }
        }
    }
}
