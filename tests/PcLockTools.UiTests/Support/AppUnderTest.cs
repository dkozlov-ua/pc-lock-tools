using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Microsoft.Win32;
using PcLockTools.Core;
using PcLockTools.TestSupport;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // one app on the desktop at a time

namespace PcLockTools.UiTests.Support;

/// <summary>
/// PcLockTools.Service.exe in console mode and PcLockTools.exe, started as their own instance
/// (PCLOCKTOOLS_INSTANCE: their own data folder, single-instance names, service pipe and Start with
/// Windows value) on a simulated PC (PCLOCKTOOLS_SIMULATOR: pc.json), so neither the user's app and
/// service nor the real session is involved: NOTHING HERE EVER LOCKS THE PC or changes a power
/// plan. A lock is a line in pc.json.locks; the simulated plans are in pc.json.plans. Everything is
/// removed afterwards.
/// </summary>
internal sealed class AppUnderTest : IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static int _count;

    public static string Exe { get; } = Path.Combine(AppContext.BaseDirectory, "PcLockTools.exe");
    public static string ServiceExe { get; } = Path.Combine(AppContext.BaseDirectory, "PcLockTools.Service.exe");

    public string Instance { get; } = $"e2e-{Environment.ProcessId}-{Interlocked.Increment(ref _count)}";
    public string Work { get; }
    public string PcFile => Path.Combine(Work, "pc.json");
    public string LocksFile => PcFile + ".locks";
    public string PlansFile => PcFile + ".plans";
    public string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcLockTools-" + Instance);
    public string SettingsFile => Path.Combine(DataFolder, "settings.json");
    public string LogFile => Path.Combine(DataFolder, "app.log");
    public string ServiceLogFile => Path.Combine(DataFolder, "service.log");
    public string RunValueName => "PcLockTools-" + Instance;

    public Process? Process { get; private set; }

    /// <summary>The console-mode service, once <see cref="StartService"/> has started it.</summary>
    public Process? Service { get; private set; }

    // Held from setup to teardown: see DesktopLock.
    private readonly DesktopLock _desktop = DesktopLock.Take();

    public AppUnderTest()
    {
        Work = Path.Combine(Path.GetTempPath(), "PcLockTools.UiTests", Instance);
        Directory.CreateDirectory(Work);
        SetPc();
    }

    /// <summary>Writes settings.json before the app starts.</summary>
    public void Seed(JsonObject settings)
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(SettingsFile, settings.ToJsonString());
    }

    /// <summary>
    /// How the simulated PC is now: its clock this many minutes ahead (a jump is a sleep), nobody
    /// at the keyboard for <paramref name="idleSeconds"/>. Writing it also unlocks it.
    /// </summary>
    public void SetPc(double clockMinutes = 0, double idleSeconds = 0, bool locked = false) => File.WriteAllText(PcFile,
        new JsonObject { ["ClockMinutes"] = clockMinutes, ["IdleSeconds"] = idleSeconds, ["Locked"] = locked }.ToJsonString());

    /// <summary>How many times the app locked the simulated PC.</summary>
    public int Locks() => File.Exists(LocksFile) ? ReadShared(LocksFile).Count(c => c == '\n') : 0;

    /// <summary>Whether the simulated Windows asks for the password at a wake, on every plan.</summary>
    public bool WindowsAsks() => JsonNode.Parse(ReadShared(PlansFile))!.AsObject()
        .All(plan => plan.Value!["Ac"]!.GetValue<int>() == 1 && plan.Value["Dc"]!.GetValue<int>() == 1);

    public void UntilWindowsAsks(bool asks) => Ui.Until(() =>
    {
        try { return WindowsAsks() == asks; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return false; } // being replaced
    }, $"Windows {(asks ? "to ask" : "not to ask")} at a wake");

    public ProcessStartInfo StartInfo(params string[] args) => StartInfoFor(Exe, args);

    private ProcessStartInfo StartInfoFor(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        psi.Environment[AppInstance.EnvironmentVariable] = Instance;
        psi.Environment[Simulator.EnvironmentVariable] = PcFile;
        return psi;
    }

    /// <summary>Starts the service in console mode, on the simulated power plans, and waits until it listens.</summary>
    public void StartService()
    {
        var psi = StartInfoFor(ServiceExe, "--console");
        psi.RedirectStandardOutput = true; // its console line goes nowhere visible
        psi.CreateNoWindow = true;
        int starts = ServiceStarts();
        Service?.Dispose();
        Service = Process.Start(psi)!;
        Service.BeginOutputReadLine();
        Ui.Until(() => ServiceStarts() > starts, "the service to start");
    }

    private int ServiceStarts() => ServiceLog().Split("ServiceRuntime: started").Length - 1;

    /// <summary>Ends the service without a word, as a crash would.</summary>
    public void KillService()
    {
        Service!.Kill();
        Service.WaitForExit(5000);
    }

    /// <summary>Starts the service (if a test has not) and the app, and waits for its window (unless it starts in the background).</summary>
    public AutomationElement? Start(params string[] args)
    {
        if (Service == null) StartService();
        Process = Process.Start(StartInfo(args))!;
        Ui.Until(() => AppLog().Contains("App.OnStartup: started.", StringComparison.Ordinal), "the app to start");
        Ui.Until(() => AppLog().Contains("ServiceLink: connected", StringComparison.Ordinal), "the app to reach the service");
        return args.Contains("--background") ? null : Window();
    }

    /// <summary>Starts the app with no service running, and waits for its window.</summary>
    public AutomationElement StartWithoutService()
    {
        Process = Process.Start(StartInfo())!;
        Ui.Until(() => AppLog().Contains("App.OnStartup: started.", StringComparison.Ordinal), "the app to start");
        return Window();
    }

    /// <summary>Runs PcLockTools.exe with these arguments to the end, as a second launch; returns its exit code.</summary>
    public int Run(params string[] args)
    {
        using var process = Process.Start(StartInfo(args))!;
        if (!process.WaitForExit(TimeSpan.FromSeconds(60))) throw new TimeoutException($"PcLockTools.exe {string.Join(' ', args)} didn't end");
        return process.ExitCode;
    }

    /// <summary>The flyout of this instance's running app, whichever process started it.</summary>
    public AutomationElement Window(TimeSpan? timeout = null) =>
        Ui.WaitFor(TryWindow, "the PC lock tools window", timeout);

    public AutomationElement? TryWindow()
    {
        foreach (int pid in RunningPids())
        {
            var window = AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, pid),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "Flyout")));
            if (window != null && !window.Current.IsOffscreen) return window;
        }
        return null;
    }

    /// <summary>Opens the settings flyout with the main flyout's gear and returns it.</summary>
    public static AutomationElement OpenSettings(AutomationElement window)
    {
        window.ById("OpenSettings").Invoke();
        return Ui.WaitFor(() => TryWindow("Settings", window), "the settings flyout");
    }

    /// <summary>
    /// A window of this instance's running app by its automation id: a top-level one, or one owned
    /// by <paramref name="owner"/> (UI Automation shows an owned window under its owner).
    /// </summary>
    public static AutomationElement? TryWindow(string automationId, AutomationElement? owner = null)
    {
        var id = new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
        foreach (int pid in RunningPids())
        {
            var window = AutomationElement.RootElement.FindFirst(TreeScope.Children,
                new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, pid), id));
            if (window != null && !window.Current.IsOffscreen) return window;
        }
        var owned = owner?.FindFirst(TreeScope.Children, id);
        return owned != null && !owned.Current.IsOffscreen ? owned : null;
    }

    /// <summary>
    /// The apps running from this test build's folder (a tray a --profile-set launch started
    /// included). UI tests run one at a time, so they are this test's.
    /// </summary>
    public static IReadOnlyList<int> RunningPids()
    {
        var pids = new List<int>();
        foreach (var process in Process.GetProcessesByName("PcLockTools"))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, Exe, StringComparison.OrdinalIgnoreCase))
                        pids.Add(process.Id);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // exited, or not ours to inspect
                }
            }
        }
        return pids;
    }

    public JsonNode Settings() => Ui.WaitFor(() =>
    {
        try { return JsonNode.Parse(ReadShared(SettingsFile)); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return null; } // being replaced
    }, "settings.json");

    public string AppLog() => File.Exists(LogFile) ? ReadShared(LogFile) : "";

    public string ServiceLog() => File.Exists(ServiceLogFile) ? ReadShared(ServiceLogFile) : "";

    public string? RunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValueName) as string;
    }

    private static string ReadShared(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return new StreamReader(stream).ReadToEnd();
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(50); // being written
            }
        }
    }

    public void Dispose()
    {
        foreach (int pid in RunningPids())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.Kill();
                process.WaitForExit(5000);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // already gone
            }
        }
        Process?.Dispose();
        if (Service is { } service)
        {
            try
            {
                service.Kill();
                service.WaitForExit(5000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            service.Dispose();
        }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
        foreach (string dir in new[] { DataFolder, Work })
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _desktop.Dispose();
    }
}
