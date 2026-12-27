using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using PcLockTools.Core;

namespace PcLockTools.Service
{
    /// <summary>
    /// Everything the service runs. The installed one (<see cref="ForService"/>) changes Windows'
    /// power plans; the console mode (<see cref="ForSimulator"/>) changes simulated ones in a file.
    /// </summary>
    internal sealed partial class ServiceRuntime : IDisposable
    {
        private const uint NoSession = 0xFFFFFFFF;

        private readonly ServiceServer? _server;

        private ServiceRuntime(WakeHandover handover, Func<uint?> screenSession, string? pipeName)
        {
            Registry = new GuardRegistry(handover, screenSession);
            if (pipeName != null) _server = new ServiceServer(Registry, pipeName);
        }

        public GuardRegistry Registry { get; }

        public static string Version =>
            "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?");

        public static WakeHandover InstalledHandover() => new(new WindowsWakeSetting(), new RegistryOriginalValues());

        public static ServiceRuntime ForService() => new(InstalledHandover(), ScreenSession, ServicePipe.PipeName(string.Empty));

        /// <summary>The simulated plans in <paramref name="plansFile"/>; every client counts as the one at the screen's session, this process's.</summary>
        public static ServiceRuntime ForSimulator(string plansFile, bool pipe)
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Log.Initialize(AppPaths.ServiceLogFile);
            using var self = Process.GetCurrentProcess();
            uint session = (uint)self.SessionId;
            var handover = new WakeHandover(new SimulatedWakeSetting(plansFile),
                new FileOriginalValues(Path.Combine(AppPaths.DataDir, "original-plans.json")));
            return new ServiceRuntime(handover, () => session, pipe ? ServicePipe.PipeName(AppInstance.Suffix) : null);
        }

        public void Start()
        {
            Registry.Start();
            _server?.Start();
            Log.Info($"ServiceRuntime: started {Version}.");
        }

        public void Dispose()
        {
            // The registry last: it gives Windows its lock back once no client can ask otherwise.
            _server?.Dispose();
            Registry.Dispose();
            Log.Info("ServiceRuntime: stopped.");
        }

        private static uint? ScreenSession()
        {
            uint session = WTSGetActiveConsoleSessionId();
            return session == NoSession ? null : session;
        }

        [LibraryImport("kernel32.dll")]
        private static partial uint WTSGetActiveConsoleSessionId();
    }
}
