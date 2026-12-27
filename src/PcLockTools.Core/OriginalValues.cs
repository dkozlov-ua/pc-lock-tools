using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace PcLockTools.Core
{
    /// <summary>
    /// The plans' own values, in HKLM\SOFTWARE\PcLockTools. The registry rather than a file in
    /// %ProgramData%: only administrators can write under HKLM\SOFTWARE, with nothing to protect,
    /// while any user can put a folder or a link into %ProgramData% before a service writes there.
    /// </summary>
    public sealed class RegistryOriginalValues : IOriginalValues
    {
        // installer\PcLockTools.iss deletes this key on uninstall: InstallerScriptTests pins the two.
        internal const string KeyPath = @"SOFTWARE\PcLockTools";
        private const string ValueName = "OriginalWakeSettings";

        private readonly RegistryKey _root;
        private readonly string _path;

        public RegistryOriginalValues() : this(Registry.LocalMachine, KeyPath)
        {
        }

        internal RegistryOriginalValues(RegistryKey root, string path)
        {
            _root = root;
            _path = path;
        }

        public IReadOnlyDictionary<Guid, WakeValue>? Load()
        {
            using RegistryKey? key = _root.OpenSubKey(_path);
            return key?.GetValue(ValueName) is string text ? OriginalValuesText.Parse(text) : null;
        }

        public void Save(IReadOnlyDictionary<Guid, WakeValue> values)
        {
            using RegistryKey key = _root.CreateSubKey(_path);
            key.SetValue(ValueName, JsonSerializer.Serialize(values), RegistryValueKind.String);
            // On the disk before the first plan changes: a power cut in between must not lose it.
            key.Flush();
        }

        public void Clear()
        {
            using RegistryKey? key = _root.OpenSubKey(_path, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>The same in a file, for the console mode.</summary>
    public sealed class FileOriginalValues(string path) : IOriginalValues
    {
        public IReadOnlyDictionary<Guid, WakeValue>? Load() =>
            File.Exists(path) ? OriginalValuesText.Parse(File.ReadAllText(path)) : null;

        public void Save(IReadOnlyDictionary<Guid, WakeValue> values) =>
            TextFileStore.WriteAtomic(path, JsonSerializer.Serialize(values), 64 * 1024);

        public void Clear() => File.Delete(path);
    }

    internal static class OriginalValuesText
    {
        /// <summary>Damaged text reads as "taken over, from values unknown", and unknown values are given back as asking.</summary>
        public static IReadOnlyDictionary<Guid, WakeValue> Parse(string text)
        {
            try
            {
                var values = JsonSerializer.Deserialize<Dictionary<Guid, WakeValue?>>(text) ?? [];
                var known = new Dictionary<Guid, WakeValue>();
                foreach (var (plan, value) in values)
                {
                    if (value != null) known[plan] = value;
                }
                return known;
            }
            catch (JsonException ex)
            {
                Log.Error($"The power plans' own values are damaged ({ex.Message}); they will ask at every wake.");
                return new Dictionary<Guid, WakeValue>();
            }
        }
    }
}
