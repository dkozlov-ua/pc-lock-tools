using System;

namespace PcLockTools.Core
{
    /// <summary>What Windows says about the session at one moment.</summary>
    /// <param name="NowUtc">The wall clock. It alone keeps counting through sleep, hibernation and a dead battery.</param>
    /// <param name="Idle">Time since the last keyboard or mouse input; null when Windows does not say.</param>
    /// <param name="IsLocked">The session is locked; null when Windows does not say.</param>
    public readonly record struct SessionReading(DateTime NowUtc, TimeSpan? Idle, bool? IsLocked);

    public enum AwayVerdict
    {
        /// <summary>Nothing to do.</summary>
        Stay,

        /// <summary>The limit has passed: lock.</summary>
        Lock,

        /// <summary>The PC slept and is awake again, within the limit.</summary>
        AwakeInTime,
    }

    /// <param name="Away">Time since the last input before this absence.</param>
    /// <param name="Slept">The absence had a sleep in it.</param>
    public readonly record struct AwayResult(AwayVerdict Verdict, TimeSpan Away, bool Slept);

    /// <summary>
    /// Decides when an absence has been long enough to lock. Pure: <see cref="AwayGuard"/> feeds
    /// it readings.
    ///
    /// THE ONE INVARIANT. The away time is the wall-clock time since the last input, and
    /// <see cref="LastInputUtc"/> moves forward to a new input only after the time between the two
    /// has been found shorter than the limit. That order is the whole trick: waking a PC is itself
    /// an input. The key that wakes it resets Windows' idle timer, so "how idle are you?" answers
    /// "one second" however long the night was. Here that key is just the next input, and what
    /// counts is how long after the previous one it came.
    ///
    /// The clock starts afresh in one other case: the session was unlocked, so whoever is there has
    /// just signed in.
    ///
    /// Every doubt counts towards locking. A needless lock costs a password; a missed one leaves
    /// the PC open.
    /// </summary>
    public sealed class AwayClock
    {
        /// <summary>A gap between two readings longer than this means the process was frozen: the PC slept.</summary>
        internal static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(30);

        // Rounding between the tick counter Windows reports input in and the wall clock: an "input"
        // this little after the last known one is the same one.
        private static readonly TimeSpan SameInput = TimeSpan.FromMilliseconds(500);

        // An input this long before the reading that found the PC awake is the key that woke it.
        private static readonly TimeSpan WakeInput = TimeSpan.FromSeconds(10);

        private DateTime _lastReadingUtc;
        private DateTime? _wokeUtc;
        private bool _wasLocked;

        public AwayClock(SessionReading first)
        {
            _lastReadingUtc = first.NowUtc;
            LastInputUtc = first.NowUtc - (first.Idle ?? TimeSpan.Zero);
            _wasLocked = first.IsLocked == true;
        }

        public DateTime LastInputUtc { get; private set; }

        /// <summary>The session was unlocked: the clock starts now.</summary>
        public void Unlocked(DateTime nowUtc)
        {
            LastInputUtc = nowUtc;
            _lastReadingUtc = nowUtc;
            _wokeUtc = null;
            _wasLocked = false;
        }

        /// <summary>Windows says the PC woke up. Needed only for sleeps shorter than <see cref="SleepGap"/>: longer ones show as a gap.</summary>
        public void Woke(DateTime nowUtc) => _wokeUtc ??= nowUtc;

        public AwayResult Read(SessionReading reading, TimeSpan limit, bool lockWhileAwake)
        {
            DateTime now = reading.NowUtc;
            TimeSpan gap = now - _lastReadingUtc;
            _lastReadingUtc = now;
            bool justWoke = gap > SleepGap;
            if (justWoke) _wokeUtc = now;

            if (reading.IsLocked == true)
            {
                // Nothing to decide. The clock restarts at the unlock; see below.
                LastInputUtc = now;
                _wokeUtc = null;
                _wasLocked = true;
                return default;
            }
            if (_wasLocked)
            {
                // Unlocked since the last reading, perhaps within a second of waking (Windows Hello):
                // the hours before that were spent locked and must not lock again.
                Unlocked(now);
                return default;
            }

            if (now < LastInputUtc)
            {
                // The clock was set back past the last input. What is left is Windows' own idle time.
                LastInputUtc = now - (reading.Idle ?? TimeSpan.Zero);
            }

            bool slept = _wokeUtc != null;
            TimeSpan away = now - LastInputUtc;

            if (reading.Idle is { } idle && now - idle > LastInputUtc + SameInput)
            {
                // A new input. How long after the previous one did it come?
                DateTime input = now - idle;
                TimeSpan absence = input - LastInputUtc;
                // Not moved forward when it is a lock: until the session is locked, every reading
                // must keep saying so.
                if (absence >= limit && (slept || lockWhileAwake)) return new AwayResult(AwayVerdict.Lock, absence, slept);

                LastInputUtc = input;
                // Someone is there again, unless that input came before the sleep.
                if (_wokeUtc is { } woke && input >= woke - WakeInput) _wokeUtc = null;
                if (justWoke && _wokeUtc == null) return new AwayResult(AwayVerdict.AwakeInTime, absence, true);
                slept = _wokeUtc != null;
                away = idle;
            }

            if (away >= limit && (slept || lockWhileAwake)) return new AwayResult(AwayVerdict.Lock, away, slept);
            return new AwayResult(justWoke ? AwayVerdict.AwakeInTime : AwayVerdict.Stay, away, slept);
        }
    }
}
