using System;
using System.Linq;
using PcLockTools.Core;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>The watcher around the decision: locking, trying again, turning off, and what it reports.</summary>
    public sealed class AwayGuardTests : IDisposable
    {
        private readonly TempDataScope _data = new();
        private readonly FakeSession _session = new();
        private readonly SettingsStore _settings = new();
        private readonly AwayGuard _guard;
        private int _changed;

        public AwayGuardTests()
        {
            _guard = new AwayGuard(_session, _settings);
            _guard.Changed += () => _changed++;
            _session.Poll = _guard.Check;
        }

        public void Dispose()
        {
            _guard.Dispose();
            _data.Dispose();
        }

        [Fact]
        public void It_locks_once_and_says_so()
        {
            _session.Sleep(TimeSpan.FromMinutes(65));
            _session.Wait(TimeSpan.FromMinutes(5));

            Assert.Equal(1, _session.Locks);
            GuardEvent e = Assert.Single(_guard.Events);
            Assert.Equal(GuardEventKind.Locked, e.Kind);
            Assert.Equal(65, (int)e.Away.TotalMinutes);
            Assert.True(e.Slept);
            Assert.Equal(1, _changed);
        }

        [Fact]
        public void A_locked_pc_is_not_locked_again_all_night()
        {
            _session.Wait(TimeSpan.FromMinutes(61));
            _session.Wait(TimeSpan.FromHours(10));

            Assert.Equal(1, _session.Locks);
        }

        [Fact]
        public void A_wake_within_the_limit_is_reported_once()
        {
            _session.Sleep(TimeSpan.FromMinutes(45));
            _session.Wait(TimeSpan.FromMinutes(1));

            Assert.Equal(0, _session.Locks);
            Assert.Equal(GuardEventKind.StayedUnlocked, Assert.Single(_guard.Events).Kind);
        }

        [Fact]
        public void The_limit_is_the_one_chosen_now()
        {
            _session.Wait(TimeSpan.FromMinutes(14));
            Assert.True(_settings.TryUpdate(s => s with { PresetMinutes = 15 }));
            _session.Wait(TimeSpan.FromMinutes(2));

            Assert.Equal(1, _session.Locks);
        }

        [Fact]
        public void Off_never_locks_and_on_starts_afresh()
        {
            _settings.TryUpdate(s => s with { Enabled = false });
            _session.Sleep(TimeSpan.FromHours(5), wokenByKey: false);
            _session.Wait(TimeSpan.FromHours(2));
            Assert.Equal(0, _session.Locks);
            Assert.Empty(_guard.Events);

            _settings.TryUpdate(s => s with { Enabled = true });
            _session.Wait(TimeSpan.FromMinutes(59));
            Assert.Equal(0, _session.Locks);
            _session.Wait(TimeSpan.FromMinutes(2));
            Assert.Equal(1, _session.Locks);
        }

        [Fact]
        public void A_lock_windows_did_not_carry_out_is_tried_again()
        {
            _session.IgnoresLock = true;
            _session.Sleep(TimeSpan.FromMinutes(65));
            _session.Wait(TimeSpan.FromSeconds(20));
            Assert.Equal(1, _session.Locks);
            _session.Wait(TimeSpan.FromSeconds(20));
            Assert.Equal(2, _session.Locks);
            Assert.Single(_guard.Events);
        }

        [Fact]
        public void It_does_not_lock_for_ever_when_windows_never_says_locked()
        {
            _session.KnowsLocked = false;
            _session.Sleep(TimeSpan.FromMinutes(65));
            for (int i = 0; i < 20; i++)
            {
                _session.Touch();
                _session.Wait(TimeSpan.FromMinutes(1));
            }

            Assert.Equal(AwayGuard.MaxLockTries, _session.Locks);
        }

        [Fact]
        public void An_unlock_starts_the_time_again()
        {
            _session.KnowsLocked = false;
            _session.Sleep(TimeSpan.FromMinutes(65));
            Assert.Equal(1, _session.Locks);

            _guard.Unlocked();
            _session.Wait(TimeSpan.FromMinutes(59));
            Assert.Equal(1, _session.Locks);
            _session.Wait(TimeSpan.FromSeconds(75));
            Assert.Equal(2, _session.Locks);
        }

        [Fact]
        public void A_refused_lock_is_a_problem_until_one_works()
        {
            _session.RefusesToLock = true;
            _session.Sleep(TimeSpan.FromMinutes(65));
            Assert.NotNull(_guard.Problem);
            Assert.Equal(GuardEventKind.LockFailed, Assert.Single(_guard.Events).Kind);

            _session.RefusesToLock = false;
            _session.Wait(TimeSpan.FromSeconds(40));
            Assert.Null(_guard.Problem);
            Assert.True(_session.IsLocked);
        }

        [Fact]
        public void It_keeps_the_latest_events_newest_first()
        {
            for (int i = 0; i < AwayGuard.MaxEvents + 5; i++) _session.Sleep(TimeSpan.FromMinutes(10 + i));

            Assert.Equal(AwayGuard.MaxEvents, _guard.Events.Count);
            Assert.True(_guard.Events[0].AtUtc > _guard.Events[^1].AtUtc);
            Assert.Equal(10 + AwayGuard.MaxEvents + 4, (int)_guard.Events[0].Away.TotalMinutes);
        }

        [Fact]
        public void After_its_end_it_locks_nothing()
        {
            _guard.Dispose();
            _session.Sleep(TimeSpan.FromHours(5));
            _guard.Woke();
            _guard.Unlocked();

            Assert.Equal(0, _session.Locks);
        }
    }
}
