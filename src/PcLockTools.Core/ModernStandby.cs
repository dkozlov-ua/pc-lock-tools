using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PcLockTools.Core
{
    /// <summary>
    /// PCs with Modern Standby (S0) have a second lock-at-wake of their own, per user: Settings >
    /// Accounts > Sign-in options > "If you've been away, when should Windows require you to sign
    /// in again?", kept in HKCU as DelayLockInterval. Only the user should change that one, so
    /// the window asks for it.
    /// </summary>
    public static partial class ModernStandby
    {
        private const string DesktopKey = @"Control Panel\Desktop";
        private const string DelayLockInterval = "DelayLockInterval";
        private const int Never = -1;
        private const int SystemPowerCapabilities = 4;

        // SYSTEM_POWER_CAPABILITIES, 76 bytes; AoAc ("always on, always connected") is Modern Standby.
        private const int CapabilitiesSize = 76;
        private const int AoAcOffset = 20;

        /// <summary>This PC has Modern Standby and Windows is not set to Never there, so it asks at a wake whatever PC lock tools does.</summary>
        public static bool AsksOnItsOwn()
        {
            try
            {
                if (!IsPresent()) return false;
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(DesktopKey);
                return NeedsNever(key?.GetValue(DelayLockInterval));
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Log.Info($"ModernStandby: {ex.Message}");
                return false;
            }
        }

        internal static bool NeedsNever(object? value) => value is not Never;

        internal static bool IsPresent()
        {
            var capabilities = new byte[CapabilitiesSize];
            return CallNtPowerInformation(SystemPowerCapabilities, IntPtr.Zero, 0, capabilities, capabilities.Length) == 0 &&
                   capabilities[AoAcOffset] != 0;
        }

        [LibraryImport("powrprof.dll")]
        private static partial int CallNtPowerInformation(int level, IntPtr input, int inputSize, [Out] byte[] output, int outputSize);
    }
}
