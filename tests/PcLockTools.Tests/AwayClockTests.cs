using System;
using PcLockTools.Core;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>The decision itself, fed by a session on a clock of its own. The limit is an hour.</summary>
    public sealed class AwayClockTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromMinutes(60);

        private readonly FakeSession _session = new();
        private readonly AwayClock _clock;
        private AwayResult _last;
        private AwayResult? _lock;
        private bool _lockWhileAwake = true;

        public AwayClockTests()
        {
            _clock = new AwayClock(_session.Read());
            _session.Poll = Poll;
        }

        private void Poll()
        {
            _last = _clock.Read(_session.Read(), Limit, _lockWhileAwake);
            if (_last.Verdict == AwayVerdict.Lock) _lock ??= _last;
        }

        private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

        [Theory]
        // Idle, then asleep, in minutes: Sleep lock guard's own table of what should happen.
        [InlineData(15, 50, true)]
        [InlineData(15, 30, false)]
        [InlineData(15, 0, false)]
        [InlineData(0, 15, false)]
        [InlineData(65, 0, true)]
        [InlineData(0, 65, true)]
        public void Time_idle_and_time_asleep_add_up(int idle, int asleep, bool locks)
        {
            _session.Wait(Minutes(idle));
            if (asleep > 0) _session.Sleep(Minutes(asleep));

            Assert.Equal(locks, _lock != null);
        }

        [Fact]
        public void The_key_that_wakes_the_pc_does_not_hide_the_night()
        {
            _session.Sleep(TimeSpan.FromHours(9), wokenByKey: true);

            Assert.Equal(AwayVerdict.Lock, _last.Verdict);
            Assert.InRange(_last.Away.TotalHours, 8.99, 9.01);
            Assert.True(_last.Slept);
        }

        [Fact]
        public void A_wake_without_a_key_locks_too()
        {
            _session.Sleep(TimeSpan.FromHours(9), wokenByKey: false); // the lid, the power button, a timer

            Assert.Equal(AwayVerdict.Lock, _last.Verdict);
        }

        [Fact]
        public void A_sleep_too_short_to_notice_still_counts()
        {
            // 59 min 50 s idle, a 20 s sleep that leaves no gap, and a key: over the hour.
            _session.Wait(Minutes(60) - TimeSpan.FromSeconds(10));
            _session.Sleep(TimeSpan.FromSeconds(20));

            Assert.Equal(AwayVerdict.Lock, _last.Verdict);
        }

        [Fact]
        public void A_short_sleep_says_so_and_starts_the_time_again()
        {
            _session.Sleep(Minutes(45));

            Assert.Equal(AwayVerdict.AwakeInTime, _last.Verdict);
            Assert.InRange(_last.Away.TotalMinutes, 44.9, 45.1);

            _session.Wait(Minutes(30));
            Assert.Null(_lock); // 75 minutes since the first input, 30 since the last
        }

        [Fact]
        public void Without_an_input_after_the_wake_the_time_runs_on()
        {
            _session.Sleep(Minutes(45), wokenByKey: false);
            Assert.Equal(AwayVerdict.AwakeInTime, _last.Verdict);

            _session.Wait(Minutes(14));
            Assert.Null(_lock);
            _session.Wait(Minutes(2));
            Assert.NotNull(_lock);
        }

        [Fact]
        public void Several_sleeps_in_one_absence_add_up()
        {
            for (int i = 0; i < 3; i++)
            {
                _session.Sleep(Minutes(25), wokenByKey: false);
                _session.Wait(TimeSpan.FromSeconds(10));
            }

            Assert.NotNull(_lock);
        }

        [Fact]
        public void Someone_at_the_keyboard_is_never_locked_out()
        {
            for (int i = 0; i < 100; i++)
            {
                _session.Wait(Minutes(5));
                _session.Touch();
            }

            Assert.Null(_lock);
        }

        [Fact]
        public void An_input_just_before_the_sleep_counts_from_there()
        {
            _session.Wait(Minutes(30));
            _session.Touch(); // no poll sees it before the sleep
            _session.Sleep(Minutes(45), wokenByKey: false);
            Assert.Null(_lock);

            _session.Wait(Minutes(10));
            _session.Touch();
            _session.Sleep(Minutes(70), wokenByKey: false);
            Assert.NotNull(_lock);
        }

        [Fact]
        public void It_keeps_saying_lock_until_the_session_is_locked()
        {
            _session.Sleep(Minutes(65));
            _session.Touch(); // whoever woke it types on
            _session.Wait(TimeSpan.FromSeconds(6));

            Assert.Equal(AwayVerdict.Lock, _last.Verdict);
        }

        [Fact]
        public void Time_spent_locked_does_not_lock_again_after_the_unlock()
        {
            _session.IsLocked = true;
            _session.Wait(TimeSpan.FromSeconds(4));
            _session.Sleep(TimeSpan.FromHours(9), wokenByKey: false);
            // Windows Hello: unlocked a moment after the wake, before any poll, without a key.
            _session.IsLocked = false;
            _session.Wait(TimeSpan.FromSeconds(4));

            Assert.Null(_lock);

            _session.Wait(Minutes(61));
            Assert.NotNull(_lock); // and the time runs again from the unlock
        }

        [Fact]
        public void Asleep_while_locked_and_unlocked_before_the_first_poll()
        {
            _session.IsLocked = true;
            _session.Wait(TimeSpan.FromSeconds(4));
            _session.Poll = null;
            _session.Sleep(TimeSpan.FromHours(9));
            _session.IsLocked = false;
            _session.Poll = Poll;
            _session.Wait(TimeSpan.FromSeconds(2));

            Assert.Null(_lock);
        }

        [Fact]
        public void An_unknown_idle_time_is_not_an_input()
        {
            _session.KnowsIdle = false;
            _session.Wait(Minutes(61));

            Assert.NotNull(_lock);
        }

        [Fact]
        public void An_unknown_lock_state_counts_as_unlocked()
        {
            _session.KnowsLocked = false;
            _session.Sleep(Minutes(61));

            Assert.NotNull(_lock);
        }

        [Fact]
        public void A_clock_set_forward_locks_rather_than_not()
        {
            _session.SetClock(TimeSpan.FromHours(3));
            _session.Wait(TimeSpan.FromSeconds(2));

            Assert.NotNull(_lock);
        }

        [Fact]
        public void A_clock_set_back_does_not_put_the_lock_off_for_hours()
        {
            _session.Wait(Minutes(10));
            _session.SetClock(TimeSpan.FromHours(-3));
            _session.Wait(Minutes(51));

            Assert.NotNull(_lock);
        }

        [Fact]
        public void An_idle_pc_can_be_left_alone_while_it_stays_awake()
        {
            _lockWhileAwake = false;
            _session.Wait(Minutes(150)); // a film
            _session.Touch();
            _session.Wait(TimeSpan.FromSeconds(4));

            Assert.Null(_lock);
        }

        [Fact]
        public void A_sleep_after_that_counts_the_idle_time_before_it()
        {
            _lockWhileAwake = false;
            _session.Wait(Minutes(50));
            _session.Sleep(Minutes(15));

            Assert.NotNull(_lock);
        }

        [Fact]
        public void After_a_short_sleep_it_is_awake_again()
        {
            _lockWhileAwake = false;
            _session.Sleep(Minutes(20));
            _session.Wait(Minutes(90));

            Assert.Null(_lock); // that sleep belonged to an earlier absence
        }

        [Fact]
        public void A_sleep_shorter_than_the_gap_counts_when_windows_reports_it()
        {
            _lockWhileAwake = false;
            _session.Wait(Minutes(70));
            Assert.Null(_lock);

            _clock.Woke(_session.Now);
            _session.Wait(TimeSpan.FromSeconds(2));

            Assert.NotNull(_lock);
        }
    }
}
