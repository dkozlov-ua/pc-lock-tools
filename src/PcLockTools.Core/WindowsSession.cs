using System;
using System.Runtime.InteropServices;

namespace PcLockTools.Core
{
    /// <summary>The session this process runs in, as Windows has it.</summary>
    public sealed partial class WindowsSession : ISession
    {
        private const int WtsCurrentSession = -1;
        private const int WtsSessionInfoEx = 25;

        // WTSINFOEXW: a DWORD level, then, aligned to 8, WTSINFOEX_LEVEL1_W { ULONG SessionId;
        // int SessionState; LONG SessionFlags; ... }.
        private const int SessionFlagsOffset = 8 + 4 + 4;
        private const int SessionStateLock = 0;
        private const int SessionStateUnlock = 1;

        public SessionReading Read() => new(DateTime.UtcNow, Idle(), IsLocked());

        public bool Lock() => LockWorkStation();

        private static TimeSpan? Idle()
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            // Null, not zero: "unknown" read as "input just now" would start the away time again
            // at every poll, and nothing would ever lock.
            if (!GetLastInputInfo(ref info)) return null;
            // Unchecked: the 32-bit counter wraps after 49.7 days, and the difference survives it.
            return TimeSpan.FromMilliseconds(unchecked(GetTickCount() - info.Time));
        }

        private static bool? IsLocked()
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, WtsCurrentSession, WtsSessionInfoEx, out IntPtr buffer, out int size)) return null;
            try
            {
                if (size < SessionFlagsOffset + sizeof(int) || Marshal.ReadInt32(buffer) != 1) return null;
                return Marshal.ReadInt32(buffer, SessionFlagsOffset) switch
                {
                    SessionStateLock => true,
                    SessionStateUnlock => false,
                    _ => null,
                };
            }
            finally
            {
                WTSFreeMemory(buffer);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint Size;
            public uint Time;
        }

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetLastInputInfo(ref LastInputInfo info);

        [LibraryImport("kernel32.dll")]
        private static partial uint GetTickCount();

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool LockWorkStation();

        [LibraryImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int size);

        [LibraryImport("wtsapi32.dll")]
        private static partial void WTSFreeMemory(IntPtr memory);
    }

    /// <summary>
    /// The real session, never locked: what it would have done is in the log. For trying a build
    /// by hand (<c>--dry-run</c>) without being locked out of the PC.
    /// </summary>
    public sealed class DryRunSession : ISession
    {
        private readonly WindowsSession _session = new();

        public SessionReading Read() => _session.Read();

        public bool Lock()
        {
            Log.Info("DryRunSession: would lock now.");
            return true;
        }
    }
}
