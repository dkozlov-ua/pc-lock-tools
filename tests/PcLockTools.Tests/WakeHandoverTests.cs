using System;
using System.Collections.Generic;
using System.IO;
using PcLockTools.Core;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>
    /// Taking Windows' own lock over and giving it back. What must never happen: PC lock tools is gone
    /// and Windows does not ask either, when it did before.
    /// </summary>
    public sealed class WakeHandoverTests
    {
        private static readonly Guid Balanced = FakeWakeSetting.Balanced;
        private static readonly Guid Saver = FakeWakeSetting.Saver;
        private static readonly Guid Vendor = FakeWakeSetting.Vendor;

        private readonly FakeWakeSetting _windows = new();
        private readonly FakeOriginalValues _originals = new();
        private readonly WakeHandover _handover;

        public WakeHandoverTests() => _handover = new WakeHandover(_windows, _originals);

        [Fact]
        public void Every_plan_stops_asking_and_gets_its_own_value_back()
        {
            Assert.Null(_handover.TakeOver());
            Assert.All(_windows.Values.Values, v => Assert.Equal(WakeValue.DoesNotAsk, v));
            Assert.False(_handover.WindowsAsks());

            Assert.True(_handover.GiveBack());
            Assert.Equal(WakeValue.Asks, _windows.Values[Balanced]);
            Assert.Equal(new WakeValue(0, 1), _windows.Values[Saver]); // off when plugged in was the user's choice
            Assert.Null(_originals.Saved);
            Assert.Equal(2, _windows.Applied);
        }

        [Fact]
        public void Taking_over_twice_keeps_the_first_values()
        {
            _handover.TakeOver();
            _handover.TakeOver();
            _handover.GiveBack();

            Assert.Equal(WakeValue.Asks, _windows.Values[Balanced]);
        }

        [Fact]
        public void Nothing_to_give_back_changes_nothing()
        {
            Assert.True(_handover.GiveBack());
            Assert.Equal(0, _windows.Applied);
        }

        [Fact]
        public void The_values_are_saved_before_the_first_plan_changes()
        {
            _windows.BeforeWrite = _ => Assert.NotNull(_originals.Saved);

            _handover.TakeOver();
        }

        [Fact]
        public void A_crash_halfway_is_put_right_by_the_next_start()
        {
            int writes = 0;
            _windows.BeforeWrite = _ => { if (++writes == 2) throw new InvalidOperationException("power cut"); };
            Assert.Throws<InvalidOperationException>(() => _handover.TakeOver());
            _windows.BeforeWrite = null;

            Assert.True(new WakeHandover(_windows, _originals).GiveBack());

            Assert.Equal(WakeValue.Asks, _windows.Values[Balanced]);
            Assert.Equal(new WakeValue(0, 1), _windows.Values[Saver]);
        }

        [Fact]
        public void A_plan_made_meanwhile_asks_afterwards()
        {
            _handover.TakeOver();
            _windows.Values[Vendor] = _windows.Values[Balanced]; // copied from one that does not ask

            _handover.GiveBack();

            Assert.Equal(WakeValue.Asks, _windows.Values[Vendor]);
        }

        [Fact]
        public void When_no_plan_asked_a_new_one_does_not_either()
        {
            _windows.Values[Balanced] = WakeValue.DoesNotAsk;
            _windows.Values[Saver] = WakeValue.DoesNotAsk;
            _handover.TakeOver();
            _windows.Values[Vendor] = WakeValue.DoesNotAsk;

            Assert.True(_handover.GiveBack());

            Assert.All(_windows.Values.Values, v => Assert.Equal(WakeValue.DoesNotAsk, v));
        }

        [Fact]
        public void Asking_turned_on_by_someone_else_is_reported_and_left_on()
        {
            _handover.TakeOver();
            _windows.Values[Balanced] = WakeValue.Asks;

            Assert.NotNull(_handover.TakeOver());
            Assert.Equal(WakeValue.Asks, _windows.Values[Balanced]);

            // Off and on again, as the message says, takes over.
            _handover.GiveBack();
            Assert.Null(_handover.TakeOver());
            Assert.False(_handover.WindowsAsks());
        }

        [Fact]
        public void A_plan_that_refuses_its_value_is_tried_again()
        {
            _handover.TakeOver();
            _windows.Refusing.Add(Balanced);
            Assert.False(_handover.GiveBack());
            Assert.NotNull(_originals.Saved);

            _windows.Refusing.Clear();
            Assert.True(_handover.GiveBack());
            Assert.Equal(WakeValue.Asks, _windows.Values[Balanced]);
        }

        [Fact]
        public void A_policy_is_said_to_be_in_the_way()
        {
            _windows.IsSetByPolicy = true;

            Assert.Contains("policy", _handover.TakeOver(), StringComparison.Ordinal);
            Assert.Null(_originals.Saved);
        }

        [Fact]
        public void Damaged_values_come_back_as_asking()
        {
            _handover.TakeOver();
            _originals.Saved = new Dictionary<Guid, WakeValue>(OriginalValuesText.Parse("{\"111"));

            Assert.True(_handover.GiveBack());
            Assert.All(_windows.Values.Values, v => Assert.Equal(WakeValue.Asks, v));
        }

        [Fact]
        public void Ask_always_sets_every_plan()
        {
            _windows.Values[Balanced] = WakeValue.DoesNotAsk; // what Sleep lock guard left

            Assert.True(_handover.AskAlways());
            Assert.All(_windows.Values.Values, v => Assert.Equal(WakeValue.Asks, v));
        }

        [Fact]
        public void The_values_survive_in_a_file()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
            var file = new FileOriginalValues(path);
            Assert.Null(file.Load());
            file.Save(new Dictionary<Guid, WakeValue> { [Saver] = new(0, 1) });
            Assert.Equal(new WakeValue(0, 1), file.Load()![Saver]);
            file.Clear();
            Assert.Null(file.Load());
        }
    }

    /// <summary>Whom the service lets keep Windows from asking.</summary>
    public sealed class GuardRegistryTests : IDisposable
    {
        private readonly FakeWakeSetting _windows = new();
        private readonly FakeOriginalValues _originals = new();
        private readonly GuardRegistry _registry;
        private uint? _screen = 1;
        private int _changed;

        public GuardRegistryTests()
        {
            _registry = new GuardRegistry(new WakeHandover(_windows, _originals), () => _screen);
            _registry.Changed += () => _changed++;
            _registry.Start();
        }

        public void Dispose() => _registry.Dispose();

        [Fact]
        public void Windows_asks_until_someone_guards_the_screens_session()
        {
            Assert.True(_registry.State.WindowsAsks);

            _registry.Set("app", 1, true);
            Assert.Equal(new HandoverState(false, null), _registry.State);
            Assert.Equal(1, _changed);

            _registry.Set("app", 1, false);
            Assert.Equal(new HandoverState(true, null), _registry.State);
            Assert.Equal(WakeValue.Asks, _windows.Values[FakeWakeSetting.Balanced]);
        }

        [Fact]
        public void Another_users_guard_does_not_count()
        {
            _registry.Set("app", 1, true);
            _screen = 2; // someone else signs in at the PC
            _registry.Refresh();
            Assert.True(_registry.State.WindowsAsks);

            _screen = 1;
            _registry.Refresh();
            Assert.False(_registry.State.WindowsAsks);
        }

        [Fact]
        public void With_nobody_at_the_screen_windows_asks()
        {
            _registry.Set("app", 1, true);
            _screen = null;
            _registry.Refresh();

            Assert.True(_registry.State.WindowsAsks);
        }

        [Fact]
        public void One_of_two_guards_leaving_changes_nothing()
        {
            _registry.Set("a", 1, true);
            _registry.Set("b", 1, true); // the old app and its update, for a moment
            _registry.Set("a", 0, false);

            Assert.False(_registry.State.WindowsAsks);
        }

        [Fact]
        public void The_end_of_the_service_gives_windows_its_lock_back()
        {
            _registry.Set("app", 1, true);
            _registry.Dispose();

            Assert.Equal(WakeValue.Asks, _windows.Values[FakeWakeSetting.Balanced]);
            Assert.Null(_originals.Saved);
            _registry.Set("late", 1, true);
            Assert.Equal(WakeValue.Asks, _windows.Values[FakeWakeSetting.Balanced]);
        }

        [Fact]
        public void A_start_puts_right_what_a_crash_left()
        {
            _registry.Set("app", 1, true);
            using var next = new GuardRegistry(new WakeHandover(_windows, _originals), () => _screen);

            next.Start();

            Assert.Equal(WakeValue.Asks, _windows.Values[FakeWakeSetting.Balanced]);
        }

        [Fact]
        public void A_failure_is_told_as_windows_asking()
        {
            _windows.BeforeWrite = _ => throw new System.ComponentModel.Win32Exception(5);
            _registry.Set("app", 1, true);

            Assert.True(_registry.State.WindowsAsks);
            Assert.NotNull(_registry.State.Problem);
        }
    }
}
