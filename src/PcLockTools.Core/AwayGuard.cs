using System;
using System.Collections.Generic;
using System.Threading;

namespace PcLockTools.Core
{
    /// <summary>The Windows session PC lock tools runs in: read, and locked.</summary>
    public interface ISession
    {
        SessionReading Read();

        /// <summary>Asks Windows to lock the session; false when it refuses. Locking takes a moment longer than the call.</summary>
        bool Lock();
    }

    public enum GuardEventKind
    {
        Locked,
        StayedUnlocked,
        LockFailed,
    }

    /// <summary>One decision, for the window's list and the log.</summary>
    public sealed record GuardEvent(DateTime AtUtc, GuardEventKind Kind, TimeSpan Away, bool Slept);

    /// <summary>What the window shows of the watcher.</summary>
    public interface IAwayGuard
    {
        /// <summary>There is a new event or problem. Raised on the thread that found it.</summary>
        event Action? Changed;

        /// <summary>The latest decisions, newest first.</summary>
        IReadOnlyList<GuardEvent> Events { get; }

        /// <summary>Why the PC could not be locked; null when all is well.</summary>
        string? Problem { get; }
    }

    /// <summary>
    /// The watcher: reads the session every <see cref="PollInterval"/>, and at once when Windows
    /// says something happened, and locks when <see cref="AwayClock"/> says so.
    ///
    /// It must run in the user's own session: LockWorkStation acts on the caller's, so the service,
    /// in session 0, could not lock anything the user sees.
    /// </summary>
    public sealed class AwayGuard : IAwayGuard, IDisposable
    {
        /// <summary>How late a lock can be. Reading the idle time costs next to nothing.</summary>
        public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

        /// <summary>How long Windows gets to lock before it is asked again.</summary>
        internal static readonly TimeSpan RetryLockAfter = TimeSpan.FromSeconds(30);

        /// <summary>
        /// After this many tries with the session still not locked, as far as Windows says, the
        /// clock starts again: if it is Windows' answer that is wrong, whoever is there would
        /// otherwise be locked out every <see cref="RetryLockAfter"/> for good.
        /// </summary>
        internal const int MaxLockTries = 5;

        internal const int MaxEvents = 20;

        private readonly object _sync = new();
        private readonly ISession _session;
        private readonly SettingsStore _settings;
        private readonly AwayClock _clock;
        private readonly Timer _timer;
        private readonly List<GuardEvent> _events = [];
        private bool _wasEnabled;
        private DateTime? _lockAskedUtc;
        private int _lockTries;
        private string? _problem;
        private bool _disposed;

        public AwayGuard(ISession session, SettingsStore settings)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _wasEnabled = settings.Current.Enabled;
            _clock = new AwayClock(session.Read());
            _timer = new Timer(_ => Check(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public event Action? Changed;

        public IReadOnlyList<GuardEvent> Events
        {
            get { lock (_sync) return [.. _events]; }
        }

        public string? Problem
        {
            get { lock (_sync) return _problem; }
        }

        public void Start()
        {
            AppSettings s = _settings.Current;
            Log.Info($"AwayGuard: watching; {(s.Enabled ? $"locks after {Durations.InWords(s.AwayMinutes)}" : "off")}.");
            _timer.Change(PollInterval, PollInterval);
        }

        /// <summary>The PC woke up. Checks at once rather than at the next poll.</summary>
        public void Woke()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _clock.Woke(_session.Read().NowUtc);
            }
            Check();
        }

        /// <summary>The user has just unlocked the session: the away time starts again.</summary>
        public void Unlocked()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _clock.Unlocked(_session.Read().NowUtc);
                _lockAskedUtc = null;
                _lockTries = 0;
            }
        }

        /// <summary>Reads the session and locks it if it is time to.</summary>
        public void Check()
        {
            bool changed;
            try
            {
                lock (_sync)
                {
                    if (_disposed) return;
                    changed = CheckLocked();
                }
            }
            catch (Exception ex)
            {
                // The next poll must still come: a watcher that dies quietly never locks again.
                Log.Error($"AwayGuard: a check failed: {ex}");
                return;
            }
            if (changed) Changed?.Invoke();
        }

        private bool CheckLocked()
        {
            AppSettings settings = _settings.Current;
            SessionReading reading = _session.Read();

            if (reading.IsLocked == true)
            {
                _lockAskedUtc = null;
                _lockTries = 0;
            }
            if (settings.Enabled && !_wasEnabled)
            {
                // Just turned on, so someone is there: the time while it was off does not count.
                _clock.Unlocked(reading.NowUtc);
            }
            _wasEnabled = settings.Enabled;

            AwayResult result = _clock.Read(reading, settings.AwayLimit, settings.LockWhileAwake);
            if (!settings.Enabled) return false;
            switch (result.Verdict)
            {
                case AwayVerdict.Lock:
                    return Lock(reading.NowUtc, result);
                case AwayVerdict.AwakeInTime:
                    Log.Info($"AwayGuard: awake after {result.Away.TotalMinutes:F1} min away, under the limit of {settings.AwayMinutes} min: not locked.");
                    Add(new GuardEvent(reading.NowUtc, GuardEventKind.StayedUnlocked, result.Away, true));
                    return true;
                default:
                    return false;
            }
        }

        private bool Lock(DateTime now, AwayResult result)
        {
            // Asked a moment ago: give Windows time. A clock set back must not stop the next try.
            if (_lockAskedUtc is { } asked && now >= asked && now - asked < RetryLockAfter) return false;

            bool firstTry = _lockTries == 0;
            _lockAskedUtc = now;
            _lockTries++;
            Log.Info($"AwayGuard: LOCK: {result.Away.TotalMinutes:F1} min away{(result.Slept ? ", asleep for some of it" : ", awake")}" +
                     (firstTry ? "." : $" (try {_lockTries})."));
            bool accepted = _session.Lock();
            if (!accepted) Log.Error("AwayGuard: Windows refused to lock the session.");

            if (_lockTries >= MaxLockTries)
            {
                Log.Error($"AwayGuard: the session is still not locked after {_lockTries} tries; the away time starts again.");
                _clock.Unlocked(now);
                _lockAskedUtc = null;
                _lockTries = 0;
            }

            string? problem = accepted ? null : "Windows refused to lock the PC. A policy may have turned locking off.";
            GuardEventKind kind = accepted ? GuardEventKind.Locked : GuardEventKind.LockFailed;
            bool changed = firstTry || problem != _problem;
            _problem = problem;
            if (firstTry) Add(new GuardEvent(now, kind, result.Away, result.Slept));
            return changed;
        }

        private void Add(GuardEvent e)
        {
            _events.Insert(0, e);
            if (_events.Count > MaxEvents) _events.RemoveAt(_events.Count - 1);
        }

        public void Dispose()
        {
            lock (_sync) _disposed = true;
            _timer.Dispose();
        }
    }
}
