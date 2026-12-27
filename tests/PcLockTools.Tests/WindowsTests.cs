using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using PcLockTools.Core;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>What Windows itself answers. Read only: nothing here locks the PC or changes a power plan.</summary>
    public sealed class WindowsTests
    {
        [Fact]
        public void Every_power_plan_says_whether_it_asks()
        {
            var setting = new WindowsWakeSetting();
            IReadOnlyList<Guid> plans = setting.Plans();

            Assert.Contains(setting.ActivePlan(), plans);
            Assert.All(plans, plan =>
            {
                WakeValue value = Assert.IsType<WakeValue>(setting.Read(plan));
                Assert.InRange(value.Ac, 0u, 1u);
                Assert.InRange(value.Dc, 0u, 1u);
            });
            _ = setting.IsSetByPolicy; // answers
        }

        [Fact]
        public void The_session_has_an_idle_time_and_a_lock_state()
        {
            SessionReading reading = new WindowsSession().Read();

            Assert.True(reading.Idle >= TimeSpan.Zero);
            Assert.NotNull(reading.IsLocked);
        }

        [Fact]
        public void Modern_standby_asks_unless_set_to_never()
        {
            Assert.True(ModernStandby.NeedsNever(null));
            Assert.True(ModernStandby.NeedsNever(0));
            Assert.False(ModernStandby.NeedsNever(-1));
            // A PC without it never needs the setting.
            if (!ModernStandby.IsPresent()) Assert.False(ModernStandby.AsksOnItsOwn());
        }

        [Fact]
        public void The_plans_own_values_survive_in_the_registry()
        {
            string path = @"Software\PcLockTools-Tests-" + Guid.NewGuid().ToString("N");
            try
            {
                var originals = new RegistryOriginalValues(Registry.CurrentUser, path);
                Assert.Null(originals.Load());
                originals.Clear(); // nothing there yet

                originals.Save(new Dictionary<Guid, WakeValue> { [FakeWakeSetting.Saver] = new(0, 1) });
                Assert.Equal(new WakeValue(0, 1), originals.Load()![FakeWakeSetting.Saver]);

                originals.Clear();
                Assert.Null(originals.Load());
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }
    }

    public sealed class SimulatorTests : IDisposable
    {
        private readonly TempDataScope _data = new();
        private readonly string _file;
        private readonly Simulator _simulator;

        public SimulatorTests()
        {
            _file = Path.Combine(_data.Dir, "pc.json");
            File.WriteAllText(_file, "{}");
            _simulator = new Simulator(_file);
        }

        public void Dispose() => _data.Dispose();

        [Fact]
        public void It_reads_the_session_from_the_file()
        {
            File.WriteAllText(_file, "{\"ClockMinutes\": 65, \"IdleSeconds\": 3, \"Locked\": true}");
            SessionReading reading = _simulator.Read();

            Assert.InRange((reading.NowUtc - DateTime.UtcNow).TotalMinutes, 64.9, 65.1);
            Assert.Equal(TimeSpan.FromSeconds(3), reading.Idle);
            Assert.True(reading.IsLocked);
        }

        [Fact]
        public void A_lock_is_a_line_in_a_file_and_lasts_until_the_next_change()
        {
            Assert.False(_simulator.Read().IsLocked);
            Assert.True(_simulator.Lock());
            Assert.Equal("lock\n", File.ReadAllText(_simulator.LocksFile));
            Assert.True(_simulator.Read().IsLocked);

            File.WriteAllText(_file, "{\"IdleSeconds\": 1}");
            Assert.False(_simulator.Read().IsLocked);
        }
    }
}
