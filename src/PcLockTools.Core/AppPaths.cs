using System;
using System.IO;

namespace PcLockTools.Core
{
    /// <summary>
    /// The folders the app owns. Every on-disk path the app owns goes through here, so tests (which
    /// redirect it per process) never touch the user's real settings or log.
    /// </summary>
    public static class AppPaths
    {
        private static string? _dataDirOverride;

        /// <summary>The data folder's name (the brand without spaces).</summary>
        public const string DataFolderName = "PcLockTools";

        /// <summary>
        /// %LocalAppData%\PcLockTools: the settings, the app's log and downloaded updates; a named
        /// <see cref="AppInstance"/> gets its own folder beside it, which its console-mode service
        /// shares. The installed service keeps no files at all. The installation is in Program
        /// Files, so an update or an uninstall never touches this folder.
        /// </summary>
        public static string DataDir => _dataDirOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DataFolderName + AppInstance.Suffix);

        public static string SettingsFile => Path.Combine(DataDir, "settings.json");

        /// <summary>The app's log: every decision, with its reason.</summary>
        public static string LogFile => Path.Combine(DataDir, "app.log");

        /// <summary>The console-mode service's log. The installed one writes to the Windows event log.</summary>
        public static string ServiceLogFile => Path.Combine(DataDir, "service.log");

        /// <summary>
        /// Overrides the data folder for this process only: the launch smoke test and the test
        /// processes, so validation never touches a user's real settings or log.
        /// </summary>
        public static void UseDataDirectoryForCurrentProcess(string? dataDir)
        {
            _dataDirOverride = string.IsNullOrWhiteSpace(dataDir) ? null : Path.GetFullPath(dataDir);
        }
    }
}
