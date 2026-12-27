using System;
using System.IO;
using PcLockTools.Core;
using PcLockTools.Services;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>
    /// installer\PcLockTools.iss names things the app defines - the mutexes it waits on, the
    /// service it registers and runs, the switch the update passes it, the registry entries it
    /// removes - in Inno Setup's Pascal, where nothing checks them against the C#. These pin the
    /// two together, so a rename on one side cannot silently break an update or an uninstall.
    /// </summary>
    public sealed class InstallerScriptTests
    {
        private static readonly string Script =
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "PcLockTools.iss"));

        [Fact]
        public void WaitsOnTheAppsSingleInstanceMutex()
        {
            Assert.Contains($"InstanceMutex = '{Program.SingleInstanceMutexName}';", Script);
        }

        [Fact]
        public void RegistersTheServiceAndWaitsForItsProcess()
        {
            Assert.Contains($"ServiceName = '{ServicePipe.ServiceName}';", Script);
            Assert.Contains($"ServiceMutex = '{ServicePipe.ProcessMutexName}';", Script);
            Assert.Contains("ServiceExe = 'PcLockTools.Service.exe';", Script);
        }

        [Fact]
        public void GivesWindowsItsLockBackBeforeItRemovesTheService()
        {
            Assert.Contains($"GiveBackArgument = '{Service.Program.GiveBackArgument}';", Script);
            string uninstall = Script[Script.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal)..];
            InOrder(uninstall, "StopService;", "RunServiceExe(GiveBackArgument)", "Sc('delete ' + ServiceName)", "RegDeleteKeyIncludingSubkeys(HKLM, ServiceKey)");
        }

        [Fact]
        public void RemovesTheServicesOwnRegistryKeys()
        {
            Assert.Contains($"ServiceKey = '{RegistryOriginalValues.KeyPath}';", Script);
            Assert.Contains($@"EventSourceKey = 'SYSTEM\CurrentControlSet\Services\EventLog\Application\{ServicePipe.ServiceName}';", Script);
        }

        [Fact]
        public void ReplacesSleepLockGuardWithoutAMomentInWhichNobodyLocks()
        {
            Assert.Contains($"AskAlwaysArgument = '{Service.Program.AskAlwaysArgument}';", Script);
            // Windows asks again, then its tasks go, then the service starts and saves "asks" as the value to give back.
            string remove = Script[Script.IndexOf("procedure RemoveOldApp;", StringComparison.Ordinal)..];
            InOrder(remove, "RunServiceExe(AskAlwaysArgument)", "/end /tn", "/delete /f /tn", "procedure InstallService;");
            string install = Script[Script.IndexOf("procedure CurStepChanged", StringComparison.Ordinal)..];
            InOrder(install, "RemoveOldApp;", "InstallService;");
        }

        [Fact]
        public void RunsNothingOfSleepLockGuardsElevated()
        {
            // Its scripts are in the user's folder, where any program of theirs can change them.
            Assert.DoesNotContain("powershell", Script[Script.IndexOf("[Setup]", StringComparison.Ordinal)..], StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void DeletesTheLogOfAnUpdate()
        {
            string log = Path.GetFileName(new UpdateService().SetupLogPath);
            Assert.Contains($@"Type: files; Name: ""{{app}}\{log}""", Script);
        }

        [Fact]
        public void RelaunchesTheAppAsTheUserNotElevated()
        {
            foreach (string line in Script.Split('\n'))
            {
                if (line.StartsWith("Filename: \"{app}\\PcLockTools.exe\"", StringComparison.Ordinal))
                    Assert.Contains("runasoriginaluser", line, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void ReadsTheRelaunchSwitchTheUpdatePasses()
        {
            // "/relaunch=1" is Inno Setup's {param:relaunch}.
            string name = UpdateService.RelaunchSwitch.TrimStart('/').Split('=')[0];
            Assert.Equal("/relaunch=1", UpdateService.RelaunchSwitch);
            Assert.Contains($"{{param:{name}|0}}') = '1'", Script);
        }

        [Fact]
        public void RemovesTheStartWithWindowsValueTheAppWrites()
        {
            Assert.Contains($"RunKey = '{StartupManager.RegistryPath}';", Script);
            Assert.Contains($"RunValue = '{StartupManager.AppName}';", Script);
        }

        [Fact]
        public void InstallsForTheMachineIntoTheFixedFolder()
        {
            // Program Files, where only administrators can change what the service runs. The Run
            // value and the Start menu shortcut point into this folder, and every update must
            // land in the same one.
            Assert.Contains("PrivilegesRequired=admin", Script);
            Assert.Contains(@"DefaultDirName={autopf}\PcLockTools", Script);
            Assert.Contains("DisableDirPage=yes", Script);
        }

        [Fact]
        public void NamesTheSetupTheUpdateLooksFor()
        {
            Assert.Equal("PcLockTools-1.2.3-setup.exe", UpdateService.PackageFileName(new Version(1, 2, 3)));
            Assert.Contains("OutputBaseFilename=PcLockTools-{#Version}-setup", Script);
        }

        private static void InOrder(string text, params string[] parts)
        {
            int at = -1;
            foreach (string part in parts)
            {
                int next = text.IndexOf(part, at + 1, StringComparison.Ordinal);
                Assert.True(next > at, $"'{part}' is missing or comes too early.");
                at = next;
            }
        }

        [Fact]
        public void IsAscii()
        {
            // ISCC reads a BOM-less script in the ANSI codepage.
            Assert.DoesNotContain(Script, c => c > 127);
        }
    }
}
