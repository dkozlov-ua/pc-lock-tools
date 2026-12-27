using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PcLockTools.Core
{
    /// <summary>"Require a password on wakeup" of one power plan, plugged in and on battery: 1 asks, 0 does not.</summary>
    public sealed record WakeValue(uint Ac, uint Dc)
    {
        public static readonly WakeValue Asks = new(1, 1);
        public static readonly WakeValue DoesNotAsk = new(0, 0);
    }

    /// <summary>Windows' own setting for asking for the password at every wake, kept per power plan.</summary>
    public interface IWakeSetting
    {
        /// <summary>Every power plan there is.</summary>
        IReadOnlyList<Guid> Plans();

        Guid ActivePlan();

        /// <summary>The value in force for a plan, its default when it has none of its own; null when it cannot be read.</summary>
        WakeValue? Read(Guid plan);

        /// <summary>False when Windows does not take the value.</summary>
        bool Write(Guid plan, WakeValue value);

        /// <summary>Makes Windows act on what was written.</summary>
        void Apply();

        /// <summary>A group policy decides this setting, whatever the plans say.</summary>
        bool IsSetByPolicy { get; }
    }

    /// <summary>
    /// The real setting, CONSOLELOCK, through the power API. Writing needs administrator rights
    /// (the service has them). The API rather than powercfg.exe: that one prints in the system
    /// language and fails halfway through a list of plans; and rather than the registry, which
    /// the power service has a copy of in memory and writes back over.
    /// </summary>
    public sealed partial class WindowsWakeSetting : IWakeSetting
    {
        private static readonly Guid ConsoleLock = new("0e796bdb-100d-47d6-a2d5-f7d2daa51f51");
        private static readonly Guid NoSubgroup = new("fea3413e-7e05-4911-9a71-700331f1c294");

        private const uint AccessScheme = 16;
        private const uint AccessAcPowerSettingIndex = 0;
        private const uint AccessDcPowerSettingIndex = 1;
        private const uint ErrorSuccess = 0;
        private const uint ErrorAccessDisabledByPolicy = 1260;

        public IReadOnlyList<Guid> Plans()
        {
            var plans = new List<Guid>();
            // Bounded: whatever goes wrong must not become an endless loop in a service.
            for (uint index = 0; index < 1000; index++)
            {
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, out Guid plan, ref size) != ErrorSuccess) break;
                plans.Add(plan);
            }
            return plans;
        }

        public Guid ActivePlan()
        {
            uint error = PowerGetActiveScheme(IntPtr.Zero, out IntPtr plan);
            if (error != ErrorSuccess) throw new Win32Exception((int)error);
            try
            {
                return Marshal.PtrToStructure<Guid>(plan);
            }
            finally
            {
                LocalFree(plan);
            }
        }

        public WakeValue? Read(Guid plan) =>
            PowerReadACValueIndex(IntPtr.Zero, plan, NoSubgroup, ConsoleLock, out uint ac) == ErrorSuccess &&
            PowerReadDCValueIndex(IntPtr.Zero, plan, NoSubgroup, ConsoleLock, out uint dc) == ErrorSuccess
                ? new WakeValue(ac, dc)
                : null;

        public bool Write(Guid plan, WakeValue value)
        {
            ArgumentNullException.ThrowIfNull(value);
            // Both, whatever the first says.
            bool ac = PowerWriteACValueIndex(IntPtr.Zero, plan, NoSubgroup, ConsoleLock, value.Ac) == ErrorSuccess;
            bool dc = PowerWriteDCValueIndex(IntPtr.Zero, plan, NoSubgroup, ConsoleLock, value.Dc) == ErrorSuccess;
            return ac && dc;
        }

        public void Apply()
        {
            uint error = PowerSetActiveScheme(IntPtr.Zero, ActivePlan());
            if (error != ErrorSuccess) throw new Win32Exception((int)error);
        }

        public bool IsSetByPolicy =>
            PowerSettingAccessCheck(AccessAcPowerSettingIndex, ConsoleLock) == ErrorAccessDisabledByPolicy ||
            PowerSettingAccessCheck(AccessDcPowerSettingIndex, ConsoleLock) == ErrorAccessDisabledByPolicy;

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subgroup, uint access, uint index, out Guid buffer, ref uint size);

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerSetActiveScheme(IntPtr root, in Guid scheme);

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerReadACValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerReadDCValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerWriteACValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, uint value);

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerWriteDCValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, uint value);

        [LibraryImport("powrprof.dll")]
        private static partial uint PowerSettingAccessCheck(uint access, in Guid setting);

        [LibraryImport("kernel32.dll")]
        private static partial IntPtr LocalFree(IntPtr memory);
    }
}
