using System;
using System.Collections.Generic;
using System.Threading;

namespace PcLockTools.Core
{
    /// <summary>Who asks for the password at a wake now, as the service tells the window.</summary>
    /// <param name="WindowsAsks">Windows does, at every wake.</param>
    /// <param name="Problem">Why, when PC lock tools should be the one; null otherwise.</param>
    public sealed record HandoverState(bool WindowsAsks, string? Problem);

    /// <summary>
    /// The service's side of the bargain: Windows' own lock is off only while a PC lock tools that
    /// is turned on is connected from the session at the screen. The app exits, crashes, is turned
    /// off, or someone else signs in at the PC: it is back at once.
    ///
    /// A connection is all that counts, not a sign of life now and then. In Modern Standby Windows
    /// freezes the user's apps while services still run for moments, so a missed sign of life would
    /// give Windows its lock back in the middle of a sleep, and every wake would ask.
    /// </summary>
    public sealed class GuardRegistry : IDisposable
    {
        private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(30);

        private readonly object _sync = new();
        private readonly WakeHandover _handover;
        private readonly Func<uint?> _screenSession;
        private readonly Dictionary<object, uint> _guarding = [];
        private readonly Timer _timer;
        private bool _disposed;

        /// <param name="screenSession">The session at the PC's own screen; null when there is none.</param>
        public GuardRegistry(WakeHandover handover, Func<uint?> screenSession)
        {
            _handover = handover ?? throw new ArgumentNullException(nameof(handover));
            _screenSession = screenSession ?? throw new ArgumentNullException(nameof(screenSession));
            State = new HandoverState(true, null);
            _timer = new Timer(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>Raised under no lock, on the thread that caused it.</summary>
        public event Action? Changed;

        public HandoverState State { get; private set; }

        /// <summary>Begins with Windows in charge, whatever the last run left behind.</summary>
        public void Start()
        {
            Refresh();
            _timer.Change(RecheckInterval, RecheckInterval);
        }

        /// <summary><paramref name="client"/>, in <paramref name="session"/>, locks the PC from now on (or no longer does).</summary>
        public void Set(object client, uint session, bool guarding)
        {
            lock (_sync)
            {
                if (guarding) _guarding[client] = session;
                else _guarding.Remove(client);
            }
            Refresh();
        }

        /// <summary>Looks again at who guards what, and puts Windows' lock right.</summary>
        public void Refresh()
        {
            lock (_sync)
            {
                if (_disposed) return;
                HandoverState state;
                try
                {
                    if (_screenSession() is { } screen && _guarding.ContainsValue(screen))
                    {
                        string? problem = _handover.TakeOver();
                        state = new HandoverState(_handover.WindowsAsks(), problem);
                    }
                    else
                    {
                        bool back = _handover.GiveBack();
                        state = new HandoverState(_handover.WindowsAsks(),
                            back ? null : "Windows' own lock could not be turned back on. PC lock tools keeps trying.");
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException
                                               or System.Security.SecurityException)
                {
                    Log.Error($"GuardRegistry: {ex}");
                    state = new HandoverState(true, $"Windows' lock setting could not be changed: {ex.Message}");
                }
                if (state == State) return;
                State = state;
                Log.Info($"GuardRegistry: {(state.WindowsAsks ? "Windows asks at every wake" : "PC lock tools decides at a wake")}." +
                         (state.Problem != null ? " " + state.Problem : string.Empty));
            }
            Changed?.Invoke();
        }

        /// <summary>The service stops: Windows takes its lock back.</summary>
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _guarding.Clear();
            }
            Refresh();
            lock (_sync) _disposed = true;
            _timer.Dispose();
        }
    }
}
