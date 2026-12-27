using System;
using System.Globalization;

namespace PcLockTools.Core
{
    /// <summary>Lengths of time in words, the same everywhere in the window, the menu and the log.</summary>
    public static class Durations
    {
        /// <summary>"45 min", "1 h", "1 h 5 min", "2 d 3 h"; whole minutes, rounded down.</summary>
        public static string Brief(TimeSpan time)
        {
            if (time < TimeSpan.FromMinutes(1)) return "less than a minute";
            if (time < TimeSpan.FromHours(1)) return Part(time.Minutes, "min");
            return time < TimeSpan.FromDays(1)
                ? Join(Part((int)time.TotalHours, "h"), time.Minutes, "min")
                : Join(Part((int)time.TotalDays, "d"), time.Hours, "h");
        }

        /// <summary>For a sentence and the buttons: "1 minute", "45 minutes", "1 hour", "2 hours", "1 h 30 min".</summary>
        public static string InWords(int minutes)
        {
            if (minutes == 1) return "1 minute";
            if (minutes < 60) return Part(minutes, "minutes");
            if (minutes == 60) return "1 hour";
            return minutes % 60 == 0 && minutes < 24 * 60
                ? Part(minutes / 60, "hours")
                : Brief(TimeSpan.FromMinutes(minutes));
        }

        private static string Join(string first, int rest, string unit) => rest == 0 ? first : $"{first} {Part(rest, unit)}";

        private static string Part(int number, string unit) => number.ToString(CultureInfo.InvariantCulture) + " " + unit;
    }
}
