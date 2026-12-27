using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using PcLockTools.Core;

namespace PcLockTools.Service
{
    /// <summary>
    /// PcLockTools.Service.exe.
    ///
    /// Command line:
    ///   (none, from the Service Control Manager)   run as the PcLockTools service
    ///   --console        run in the foreground as the current user, on the simulated power plans of
    ///                    PCLOCKTOOLS_SIMULATOR, until Ctrl+C: development and the UI tests
    ///   --give-back      give Windows its own lock at a wake back, should the service not have: the
    ///                    uninstall runs it after removing the service (needs administrator rights)
    ///   --ask-always     make Windows ask at every wake on every power plan: the setup runs it when
    ///                    it has removed Sleep lock guard, which had turned that off
    ///   --smoke --data-dir &lt;dir&gt;   the packaging check: compose the service against a throwaway folder
    /// </summary>
    public static class Program
    {
        internal const string GiveBackArgument = "--give-back";
        internal const string AskAlwaysArgument = "--ask-always";

        // Held for the whole life of the service process, in a static field so the GC never
        // collects it: the setup waits for it to go before it replaces the files.
        private static Mutex? _processMutex;

        public static int Main(string[] args)
        {
            if (Has(args, "--smoke")) return RunSmoke(args);
            if (Has(args, "--console")) return RunConsole();
            if (Has(args, GiveBackArgument)) return RunOnce(GiveBackArgument, h => h.GiveBack());
            if (Has(args, AskAlwaysArgument)) return RunOnce(AskAlwaysArgument, h => h.AskAlways());
            if (Environment.UserInteractive)
            {
                Console.Error.WriteLine("PcLockTools.Service.exe runs as the PcLockTools Windows service, which the setup installs.");
                Console.Error.WriteLine($"For development: PcLockTools.Service.exe --console, with {Simulator.EnvironmentVariable} set.");
                return 1;
            }

            _processMutex = ProcessMutex();
            using var service = new LockService();
            ServiceBase.Run(service);
            return 0;
        }

        /// <summary>
        /// The mutex the setup waits on. SYSTEM's default permissions would let no one else see
        /// it, so the setup (elevated, but not SYSTEM) is allowed to: anyone signed in may wait on it.
        /// </summary>
        private static Mutex ProcessMutex()
        {
            var security = new MutexSecurity();
            security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                MutexRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                MutexRights.Synchronize, AccessControlType.Allow));
            return MutexAcl.Create(initiallyOwned: false, ServicePipe.ProcessMutexName, out _, security);
        }

        private static int RunOnce(string what, Func<WakeHandover, bool> change)
        {
            try
            {
                bool done = change(ServiceRuntime.InstalledHandover());
                Log.Info($"{what}: {(done ? "done" : "not every power plan took it")}.");
                return done ? 0 : 1;
            }
            catch (Exception ex)
            {
                Log.Error($"{what}: {ex}");
                return 1;
            }
        }

        private static int RunConsole()
        {
            // Only ever simulated: run as an ordinary user it could not change the real setting,
            // and run as an administrator it must not fight the installed service over it.
            if (Simulator.FromEnvironment() is not { } simulator)
            {
                Console.Error.WriteLine($"--console needs {Simulator.EnvironmentVariable}: it never changes the real power plans.");
                return 1;
            }

            using var stopped = new ManualResetEventSlim();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                stopped.Set();
            };
            using (ServiceRuntime runtime = ServiceRuntime.ForSimulator(simulator.PlansFile, pipe: true))
            {
                runtime.Start();
                Console.WriteLine($"PC lock tools service {ServiceRuntime.Version} in the console; Ctrl+C stops it.");
                stopped.Wait();
            }
            return 0;
        }

        /// <summary>The packaging check (scripts\Test-PublishOutput.ps1): can the published service compose itself.</summary>
        private static int RunSmoke(string[] args)
        {
            try
            {
                string dataDir = Value(args, "--data-dir") ?? throw new ArgumentException("--data-dir is required for --smoke.");
                AppPaths.UseDataDirectoryForCurrentProcess(dataDir);
                using (ServiceRuntime runtime = ServiceRuntime.ForSimulator(Path.Combine(AppPaths.DataDir, "plans.json"), pipe: false))
                {
                    runtime.Start();
                }
                // Only read: that the power API answers in the published build.
                var setting = new WindowsWakeSetting();
                Log.Info($"Service smoke: {setting.Plans().Count} power plan(s); the active one has {setting.Read(setting.ActivePlan())}.");
                Log.Info("Service smoke: completed.");
                return File.Exists(AppPaths.ServiceLogFile) ? 0 : 2;
            }
            catch (Exception ex)
            {
                try { Log.Error("Service smoke failed: " + ex); } catch { }
                return 2;
            }
        }

        private static bool Has(string[] args, string name) =>
            args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

        private static string? Value(string[] args, string name)
        {
            int at = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }
    }
}
