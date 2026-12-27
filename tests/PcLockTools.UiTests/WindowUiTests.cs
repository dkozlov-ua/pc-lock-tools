using PcLockTools.UiTests.Support;

namespace PcLockTools.UiTests;

/// <summary>The flyouts' controls, end to end: what each one shows and saves.</summary>
public sealed class WindowUiTests : IDisposable
{
    private readonly AppUnderTest _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void The_gear_opens_the_settings_beside_the_flyout_and_they_hide_together()
    {
        var window = _app.Start()!;
        Assert.False(window.Shows("CustomMinutes"));

        var settings = AppUnderTest.OpenSettings(window);
        System.Windows.Rect main = window.Current.BoundingRectangle, beside = settings.Current.BoundingRectangle;
        Assert.True(beside.Right <= main.Left + 2 || beside.Left >= main.Right - 2, $"the settings ({beside}) cover the flyout ({main})");

        // An explanation waits behind its (i).
        Assert.False(settings.Shows("WakeHelp"));
        settings.ById("WakeInfo").SetChecked(true);
        Assert.StartsWith("By itself, Windows asks", settings.ById("WakeHelp").Text(), StringComparison.Ordinal);

        // Their own close hides only them; the flyout's hides both.
        settings.ById("CloseSettings").Invoke();
        Ui.Until(() => AppUnderTest.TryWindow("Settings", window) == null, "the settings to hide");
        Assert.NotNull(_app.TryWindow());
        AppUnderTest.OpenSettings(window);
        window.ById("Close").Invoke();
        Ui.Until(() => _app.TryWindow() == null && AppUnderTest.TryWindow("Settings") == null, "both flyouts to hide");
    }

    [Fact]
    public void Off_and_on_hand_the_lock_at_a_wake_over_and_back()
    {
        var window = _app.Start()!;
        var settings = AppUnderTest.OpenSettings(window);
        _app.UntilWindowsAsks(false);
        settings.HasText("WakeStatus", "PC lock tools decides");

        window.ById("Away_Off").Select();
        _app.UntilWindowsAsks(true);
        settings.HasText("WakeStatus", "Windows asks every time");
        window.HasText("Status", "PC lock tools doesn't lock this PC. Windows asks for your password at every wake.");

        window.ById("Away_120").Select();
        _app.UntilWindowsAsks(false);
        window.HasText("Status", "Locks 2 hours after you last touch the keyboard or mouse. Time asleep counts.");
        Assert.False(window.ById("Away_Off").IsSelected());
    }

    [Fact]
    public void A_custom_time_is_typed_in_the_settings_and_chosen_in_the_flyout()
    {
        var window = _app.Start()!;
        var settings = AppUnderTest.OpenSettings(window);

        settings.ById("CustomMinutes").SetText("90");
        Ui.Until(() => _app.Settings()["CustomMinutes"]?.GetValue<int>() == 90, "90 minutes to be saved");
        Assert.True(window.ById("Away_60").IsSelected());

        window.ById("Away_Custom").Select();
        window.HasText("Status", "Locks 1 h 30 min after you last touch the keyboard or mouse. Time asleep counts.");
        Ui.Until(() => _app.Settings()["UseCustom"]?.GetValue<bool>() == true, "Custom to be saved");
    }

    [Fact]
    public void A_custom_time_that_is_none_is_explained_and_not_saved()
    {
        var window = _app.Start()!;
        var settings = AppUnderTest.OpenSettings(window);
        settings.ById("CustomMinutes").SetText("90");
        Ui.Until(() => _app.Settings()["CustomMinutes"]?.GetValue<int>() == 90, "90 minutes to be saved");

        settings.ById("CustomMinutes").SetText("0");
        Assert.StartsWith("A whole number of minutes", settings.ById("CustomProblem").Text(), StringComparison.Ordinal);
        Assert.Equal(90, _app.Settings()["CustomMinutes"]?.GetValue<int>());

        // Closing drops it.
        settings.ById("CloseSettings").Invoke();
        Ui.Until(() => AppUnderTest.TryWindow("Settings", window) == null, "the settings to hide");
        settings = AppUnderTest.OpenSettings(window);
        Ui.Until(() => settings.ById("CustomMinutes").Value() == "90", "the saved time to be back");
        Assert.False(settings.Shows("CustomProblem"));
    }

    [Fact]
    public void Locking_an_idle_pc_can_be_turned_off()
    {
        var window = _app.Start()!;
        var settings = AppUnderTest.OpenSettings(window);
        Assert.True(settings.ById("LockWhileAwake").IsChecked());

        settings.ById("LockWhileAwake").SetChecked(false);

        Ui.Until(() => _app.Settings()["LockWhileAwake"]?.GetValue<bool>() == false, "it to be saved");
        Ui.Until(() => window.ById("Status").Text().StartsWith("Locks at a wake when", StringComparison.Ordinal), "the status");
    }

    [Fact]
    public void Start_with_windows_writes_and_removes_the_run_value()
    {
        var settings = AppUnderTest.OpenSettings(_app.Start()!);
        Assert.False(settings.ById("StartWithWindows").IsChecked());

        settings.ById("StartWithWindows").SetChecked(true);
        Ui.Until(() => _app.RunValue() == $"\"{AppUnderTest.Exe}\" --background", "the Run value");

        settings.ById("StartWithWindows").SetChecked(false);
        Ui.Until(() => _app.RunValue() == null, "the Run value to go");
    }

    [Fact]
    public void The_data_folder_button_opens_the_apps_folder()
    {
        var settings = AppUnderTest.OpenSettings(_app.Start()!);

        settings.ById("OpenDataFolder").Invoke();

        Ui.Until(() => _app.AppLog().Contains($"Simulator: would open {_app.DataFolder}.", StringComparison.OrdinalIgnoreCase), "the folder");
    }
}
