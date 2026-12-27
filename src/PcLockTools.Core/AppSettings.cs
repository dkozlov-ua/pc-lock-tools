using System;
using System.Collections.Immutable;

namespace PcLockTools.Core
{
    /// <summary>What the user chose; settings.json. <see cref="SettingsStore"/> keeps every value in range.</summary>
    public sealed record AppSettings
    {
        public const int CurrentSchemaVersion = 1;

        /// <summary>
        /// The shortest limit. Not politeness: 0 would make every check a lock, and lock the screen
        /// again and again with no moment left to change it back.
        /// </summary>
        public const int MinMinutes = 1;

        /// <summary>A week.</summary>
        public const int MaxMinutes = 10080;

        public const int DefaultMinutes = 60;

        /// <summary>The times on the window's buttons.</summary>
        public static readonly ImmutableArray<int> Presets = [15, 30, 60, 120];

        public int SchemaVersion { get; init; } = CurrentSchemaVersion;

        /// <summary>
        /// PC lock tools decides when to lock. Off, it never locks, and Windows' own setting for
        /// asking at a wake is back as it was.
        /// </summary>
        public bool Enabled { get; init; } = true;

        /// <summary>The limit chosen with one of the window's buttons, one of <see cref="Presets"/>.</summary>
        public int PresetMinutes { get; init; } = DefaultMinutes;

        /// <summary>The Custom button is chosen: <see cref="CustomMinutes"/> counts rather than <see cref="PresetMinutes"/>.</summary>
        public bool UseCustom { get; init; }

        /// <summary>The time behind the window's Custom button.</summary>
        public int CustomMinutes { get; init; } = 240;

        /// <summary>
        /// Locks an idle PC that is awake too. Off, only an absence with a sleep in it counts, so a
        /// long film without a touch of the mouse does not lock.
        /// </summary>
        public bool LockWhileAwake { get; init; } = true;

        /// <summary>How long after the last input the PC locks, time asleep included.</summary>
        public int AwayMinutes => UseCustom ? CustomMinutes : PresetMinutes;

        public TimeSpan AwayLimit => TimeSpan.FromMinutes(AwayMinutes);

        internal AppSettings Normalized()
        {
            // A time typed into the file by hand where the buttons' goes is a custom one.
            bool isPreset = Presets.Contains(PresetMinutes);
            int custom = isPreset || UseCustom ? CustomMinutes : PresetMinutes;
            return this with
            {
                SchemaVersion = Math.Max(SchemaVersion, CurrentSchemaVersion),
                PresetMinutes = isPreset ? PresetMinutes : DefaultMinutes,
                UseCustom = UseCustom || !isPreset,
                CustomMinutes = Math.Clamp(custom, MinMinutes, MaxMinutes),
            };
        }
    }
}
