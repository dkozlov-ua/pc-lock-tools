using System.Text.Json.Nodes;
using PcLockTools.UiTests.Support;

namespace PcLockTools.UiTests;

/// <summary>
/// The point of it all, in the real app on a simulated PC: which absences lock it. A jump of the
/// simulated clock is a sleep, and the key that wakes the PC leaves it with no idle time at all.
/// </summary>
public sealed class LockingUiTests : IDisposable
{
    // Longer than the app takes to look twice (it does every 2 seconds).
    private static readonly TimeSpan TwoLooks = TimeSpan.FromSeconds(5);

    private readonly AppUnderTest _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void A_nap_does_not_lock_and_a_long_sleep_does()
    {
        var window = _app.Start()!;

        _app.SetPc(clockMinutes: 45);
        Ui.Until(() => window.ById("Event").Text() == "Woke after 45 min away, not locked", "the nap to be listed");
        Assert.Equal(0, _app.Locks());

        _app.SetPc(clockMinutes: 45 + 65);
        Ui.Until(() => _app.Locks() == 1, "the lock");
        Ui.Until(() => window.ById("Event").Text() == "Locked after 1 h 5 min away", "the lock to be listed");

        // Unlocked and used: once is enough.
        _app.SetPc(clockMinutes: 45 + 65);
        Thread.Sleep(TwoLooks);
        Assert.Equal(1, _app.Locks());
    }

    [Fact]
    public void Idle_time_counts_without_a_sleep()
    {
        _app.Start("--background");

        _app.SetPc(clockMinutes: 59, idleSeconds: 59 * 60);
        Thread.Sleep(TwoLooks);
        Assert.Equal(0, _app.Locks());

        _app.SetPc(clockMinutes: 61, idleSeconds: 61 * 60);
        Ui.Until(() => _app.Locks() == 1, "the lock");
    }

    [Fact]
    public void Off_never_locks()
    {
        var window = _app.Start()!;
        window.ById("Away_Off").Select();
        _app.UntilWindowsAsks(true);

        _app.SetPc(clockMinutes: 600);
        Thread.Sleep(TwoLooks);

        Assert.Equal(0, _app.Locks());
    }

    [Fact]
    public void The_chosen_time_is_the_one_that_counts()
    {
        var window = _app.Start()!;
        window.ById("Away_15").Select();
        Ui.Until(() => _app.Settings()["PresetMinutes"]?.GetValue<int>() == 15, "15 minutes to be saved");

        _app.SetPc(clockMinutes: 16);

        Ui.Until(() => _app.Locks() == 1, "the lock");
    }

    [Fact]
    public void A_pc_that_was_locked_all_night_is_left_alone_after_the_unlock()
    {
        _app.Start("--background");
        _app.SetPc(locked: true);
        Thread.Sleep(TwoLooks);

        _app.SetPc(clockMinutes: 600, idleSeconds: 600 * 60, locked: true);
        Thread.Sleep(TwoLooks);
        _app.SetPc(clockMinutes: 600);
        Thread.Sleep(TwoLooks);

        Assert.Equal(0, _app.Locks());
    }

    [Fact]
    public void An_idle_pc_can_be_left_unlocked_while_it_is_awake()
    {
        _app.Seed(new JsonObject { ["LockWhileAwake"] = false, ["PresetMinutes"] = 15 });
        _app.Start("--background");

        // Idle time that grows as the clock does, in steps too small to be a sleep, is what this
        // cannot show in a hurry (AwayClockTests does). This is the other half: a sleep still counts.
        _app.SetPc(clockMinutes: 16);

        Ui.Until(() => _app.Locks() == 1, "the lock");
    }
}
