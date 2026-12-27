using System;
using System.Linq;

namespace PcLockTools.Core
{
    /// <summary>
    /// A named copy of the app with its own data folder, single-instance names, service pipe and
    /// Start with Windows value, chosen by the <c>PCLOCKTOOLS_INSTANCE</c> environment variable.
    /// The UI tests run each app they start as its own instance, so they never meet the user's
    /// running app, settings or registration. Without the variable this is the normal app and
    /// every name is unchanged.
    /// </summary>
    public static class AppInstance
    {
        public const string EnvironmentVariable = "PCLOCKTOOLS_INSTANCE";

        private static string? _suffix;

        /// <summary>"" for the normal app, otherwise "-" and the instance name.</summary>
        public static string Suffix => _suffix ??= FromName(Environment.GetEnvironmentVariable(EnvironmentVariable));

        internal static string FromName(string? name)
        {
            // Only characters that are safe in a folder, mutex, pipe and registry value name.
            string clean = new((name ?? string.Empty)
                .Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
                .Take(40)
                .ToArray());
            return clean.Length == 0 ? string.Empty : "-" + clean;
        }
    }
}
