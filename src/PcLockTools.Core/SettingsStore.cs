using System;
using System.IO;
using System.Text.Json;

namespace PcLockTools.Core
{
    /// <summary>
    /// settings.json. <see cref="Current"/> is an immutable snapshot; <see cref="TryUpdate"/>
    /// writes the changed one atomically and only then publishes it, so a reader on any thread
    /// always sees a whole, valid, saved state. <see cref="Changed"/> follows every saved change,
    /// on the thread that made it.
    ///
    /// A file that cannot be read is copied aside (settings.json.bak-...) and the defaults are
    /// used, which lock after an hour: a damaged file never means "do not lock". A file from a
    /// newer version is never overwritten.
    /// </summary>
    public sealed class SettingsStore
    {
        private const long MaxFileBytes = 64 * 1024;

        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            IgnoreReadOnlyProperties = true,
        };

        private readonly object _sync = new();
        private readonly string _path;
        private AppSettings _current;

        public SettingsStore(string? path = null)
        {
            _path = path ?? AppPaths.SettingsFile;
            _current = Load();
        }

        public event Action? Changed;

        public AppSettings Current
        {
            get { lock (_sync) return _current; }
        }

        /// <summary>Why the settings are not what the file says, or why they cannot be saved; null when all is well.</summary>
        public string? Problem { get; private set; }

        /// <summary>True when the file is from a newer version: nothing is saved over it.</summary>
        public bool IsReadOnly { get; private set; }

        /// <summary>Saves and publishes <paramref name="change"/>'s result. False, changing nothing, when it cannot be saved.</summary>
        public bool TryUpdate(Func<AppSettings, AppSettings> change)
        {
            ArgumentNullException.ThrowIfNull(change);
            lock (_sync)
            {
                if (IsReadOnly)
                {
                    Log.Error("SettingsStore: not saved: settings.json is from a newer version.");
                    return false;
                }

                AppSettings next = change(_current).Normalized();
                if (next == _current) return true;
                try
                {
                    TextFileStore.WriteAtomic(_path, JsonSerializer.Serialize(next, Json), MaxFileBytes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Log.Error($"SettingsStore: could not save {_path}: {ex.Message}");
                    Problem = $"Settings could not be saved: {ex.Message}";
                    return false;
                }
                Problem = null;
                _current = next;
            }
            Changed?.Invoke();
            return true;
        }

        private AppSettings Load()
        {
            if (!File.Exists(_path)) return new AppSettings();
            try
            {
                string text = TextFileStore.ReadBounded(_path, MaxFileBytes, (int)MaxFileBytes);
                AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(text, Json)
                    ?? throw new JsonException("Settings must be a JSON object.");
                if (loaded.SchemaVersion > AppSettings.CurrentSchemaVersion)
                {
                    IsReadOnly = true;
                    Problem = "Settings are from a newer version of PC lock tools; changes here are not saved.";
                    Log.Error($"SettingsStore: {_path} has schema {loaded.SchemaVersion}, newer than {AppSettings.CurrentSchemaVersion}; read-only.");
                }
                return loaded.Normalized();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                string? backup = TryBackup();
                Log.Error($"SettingsStore: could not read {_path} ({ex.Message}); starting from the defaults" +
                          (backup != null ? $", the file is kept as {backup}." : "."));
                Problem = "settings.json could not be read, so the defaults are used." +
                          (backup != null ? $" The old file is {Path.GetFileName(backup)}." : string.Empty);
                return new AppSettings();
            }
        }

        private string? TryBackup()
        {
            try
            {
                string backup = _path + $".bak-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Copy(_path, backup, overwrite: true);
                return backup;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"SettingsStore: could not back up {_path}: {ex.Message}");
                return null;
            }
        }
    }
}
