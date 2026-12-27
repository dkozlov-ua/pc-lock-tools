using System;
using System.Diagnostics;
using System.ServiceProcess;
using PcLockTools.Core;

namespace PcLockTools.Service
{
    /// <summary>
    /// The Windows service: started at boot by the Service Control Manager as LocalSystem. It turns
    /// Windows' own lock at a wake off while PC lock tools guards the session at the screen, and on
    /// when it does not. It writes no files; what it does is in the event log (Application,
    /// source PcLockTools).
    /// </summary>
    internal sealed class LockService : ServiceBase
    {
        private ServiceRuntime? _runtime;

        public LockService()
        {
            ServiceName = ServicePipe.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanHandleSessionChangeEvent = true;
            AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            Log.EventSink = (message, isError) =>
                EventLog.WriteEntry(message, isError ? EventLogEntryType.Error : EventLogEntryType.Information);
            try
            {
                _runtime = ServiceRuntime.ForService();
                _runtime.Start();
            }
            catch (Exception ex)
            {
                Log.Error($"LockService: could not start: {ex}");
                ExitCode = 1;
                throw;
            }
        }

        protected override void OnStop() => StopRuntime();

        protected override void OnShutdown() => StopRuntime();

        /// <summary>Someone signed in or out, or switched users: another session may be at the screen.</summary>
        protected override void OnSessionChange(SessionChangeDescription changeDescription) => _runtime?.Registry.Refresh();

        private void StopRuntime()
        {
            _runtime?.Dispose();
            _runtime = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StopRuntime();
            base.Dispose(disposing);
        }
    }
}
