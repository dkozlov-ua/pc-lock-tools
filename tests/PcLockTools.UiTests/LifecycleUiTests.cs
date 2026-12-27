using System.Text.Json.Nodes;
using PcLockTools.UiTests.Support;

namespace PcLockTools.UiTests;

/// <summary>Starting, hiding and exiting, and what Windows does meanwhile.</summary>
public sealed class LifecycleUiTests : IDisposable
{
    private readonly AppUnderTest _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void Closing_hides_the_flyout_and_starting_the_app_again_opens_it()
    {
        var window = _app.Start()!;

        window.ById("Close").Invoke();
        Ui.Until(() => _app.TryWindow() == null, "the flyout to hide");
        Assert.False(_app.Process!.HasExited);

        Assert.Equal(0, _app.Run());
        _app.Window();
        Assert.Single(AppUnderTest.RunningPids());
    }

    [Fact]
    public void A_background_start_guards_without_a_window()
    {
        _app.Start("--background");

        _app.UntilWindowsAsks(false);
        Assert.Null(_app.TryWindow());
        // A second one, at logon say, changes nothing.
        Assert.Equal(0, _app.Run("--background"));
        Assert.Null(_app.TryWindow());
    }

    [Fact]
    public void A_first_start_locks_after_an_hour()
    {
        var window = _app.Start()!;

        Assert.True(window.ById("Away_60").IsSelected());
        window.HasText("Status", "Locks 1 hour after you last touch the keyboard or mouse. Time asleep counts.");
        window.ById("NoEvents");
        // A dev build is no installation: it leaves Start with Windows alone.
        Assert.Null(_app.RunValue());
    }

    [Fact]
    public void Exit_ends_the_app_and_windows_asks_again()
    {
        var window = _app.Start()!;
        _app.UntilWindowsAsks(false);

        AppUnderTest.OpenSettings(window).ById("Exit").Invoke();

        Assert.True(_app.Process!.WaitForExit(TimeSpan.FromSeconds(15)));
        _app.UntilWindowsAsks(true);
    }

    [Fact]
    public void An_app_that_dies_leaves_windows_asking()
    {
        _app.Start("--background");
        _app.UntilWindowsAsks(false);

        _app.Process!.Kill();

        _app.UntilWindowsAsks(true);
    }

    [Fact]
    public void Without_the_service_the_app_locks_all_the_same_and_says_who_asks()
    {
        var window = _app.StartWithoutService();
        Ui.Until(() => window.ById("Problem").Text().Contains("service isn't running", StringComparison.Ordinal), "the problem");

        _app.SetPc(clockMinutes: 65);
        Ui.Until(() => _app.Locks() == 1, "the lock");
    }

    [Fact]
    public void The_app_finds_the_service_whenever_it_comes()
    {
        var window = _app.StartWithoutService();
        window.ById("Problem");

        _app.StartService();
        _app.UntilWindowsAsks(false);
        Ui.Until(() => !window.Shows("Problem"), "the problem to go");

        _app.KillService();
        window.ById("Problem");
        // A service that starts after a crash gives Windows its lock back first, then hears of the app.
        _app.StartService();
        _app.UntilWindowsAsks(false);
        Ui.Until(() => !window.Shows("Problem"), "the problem to go again");
    }

    [Fact]
    public void Off_stays_off_after_a_restart()
    {
        _app.Seed(new JsonObject { ["Enabled"] = false });
        var window = _app.Start()!;

        Assert.True(window.ById("Away_Off").IsSelected());
        window.HasText("Status", "PC lock tools doesn't lock this PC. Windows asks for your password at every wake.");
        Assert.True(_app.WindowsAsks());
    }
}
