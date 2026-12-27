using System;
using System.IO;
using System.Linq;
using PcLockTools.Core;
using Xunit;

namespace PcLockTools.Tests
{
    public sealed class SettingsStoreTests : IDisposable
    {
        private readonly TempDataScope _data = new();

        public void Dispose() => _data.Dispose();

        private static SettingsStore Load(string json)
        {
            File.WriteAllText(AppPaths.SettingsFile, json);
            return new SettingsStore();
        }

        [Fact]
        public void A_first_start_locks_after_an_hour()
        {
            var store = new SettingsStore();

            Assert.True(store.Current.Enabled);
            Assert.Equal(60, store.Current.AwayMinutes);
            Assert.True(store.Current.LockWhileAwake);
            Assert.Null(store.Problem);
            Assert.False(File.Exists(AppPaths.SettingsFile));
        }

        [Fact]
        public void A_change_is_saved_then_published()
        {
            var store = new SettingsStore();
            int changed = 0;
            store.Changed += () => changed++;

            Assert.True(store.TryUpdate(s => s with { Enabled = false, UseCustom = true, CustomMinutes = 90, LockWhileAwake = false }));
            Assert.True(store.TryUpdate(s => s)); // nothing changed, nothing said

            Assert.Equal(1, changed);
            var again = new SettingsStore();
            Assert.Equal(store.Current, again.Current);
            Assert.Equal(90, again.Current.AwayMinutes);
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(-5, 1)]
        [InlineData(99999, 10080)]
        public void A_custom_time_out_of_range_is_brought_into_it(int written, int read)
        {
            // Never 0: every check would be a lock, with no moment left to change it back.
            var store = Load($"{{\"UseCustom\": true, \"CustomMinutes\": {written}}}");

            Assert.Equal(read, store.Current.AwayMinutes);
        }

        [Fact]
        public void A_time_that_has_no_button_becomes_the_custom_one()
        {
            var store = Load("{\"PresetMinutes\": 45}");

            Assert.True(store.Current.UseCustom);
            Assert.Equal(45, store.Current.AwayMinutes);
            Assert.Contains(store.Current.PresetMinutes, AppSettings.Presets);
        }

        [Fact]
        public void A_damaged_file_is_kept_aside_and_locks_after_an_hour()
        {
            var store = Load("{\"Enabled\": fal");

            Assert.True(store.Current.Enabled);
            Assert.Equal(60, store.Current.AwayMinutes);
            Assert.NotNull(store.Problem);
            string backup = Assert.Single(Directory.GetFiles(_data.Dir, "settings.json.bak-*"));
            Assert.Equal("{\"Enabled\": fal", File.ReadAllText(backup));
        }

        [Fact]
        public void A_file_from_a_newer_version_is_used_and_never_written()
        {
            const string json = "{\"SchemaVersion\": 99, \"PresetMinutes\": 30}";
            var store = Load(json);

            Assert.Equal(30, store.Current.AwayMinutes);
            Assert.True(store.IsReadOnly);
            Assert.False(store.TryUpdate(s => s with { PresetMinutes = 15 }));
            Assert.Equal(30, store.Current.AwayMinutes);
            Assert.Equal(json, File.ReadAllText(AppPaths.SettingsFile));
        }

        [Fact]
        public void A_change_that_cannot_be_saved_changes_nothing()
        {
            Directory.CreateDirectory(AppPaths.SettingsFile); // a folder where the file goes
            var store = new SettingsStore();

            Assert.False(store.TryUpdate(s => s with { PresetMinutes = 15 }));
            Assert.Equal(60, store.Current.AwayMinutes);
            Assert.NotNull(store.Problem);
        }
    }

    public sealed class DurationsTests
    {
        [Theory]
        [InlineData(0.5, "less than a minute")]
        [InlineData(1, "1 min")]
        [InlineData(59.9, "59 min")]
        [InlineData(60, "1 h")]
        [InlineData(65, "1 h 5 min")]
        [InlineData(1440, "1 d")]
        [InlineData(3000, "2 d 2 h")]
        public void Brief(double minutes, string text) => Assert.Equal(text, Durations.Brief(TimeSpan.FromMinutes(minutes)));

        [Theory]
        [InlineData(1, "1 minute")]
        [InlineData(45, "45 minutes")]
        [InlineData(60, "1 hour")]
        [InlineData(90, "1 h 30 min")]
        [InlineData(120, "2 hours")]
        [InlineData(1440, "1 d")]
        [InlineData(10080, "7 d")]
        public void InWords(int minutes, string text) => Assert.Equal(text, Durations.InWords(minutes));
    }
}
