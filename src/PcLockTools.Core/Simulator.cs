using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PcLockTools.Core
{
    /// <summary>
    /// A simulated PC for the UI tests and for trying the app, chosen by
    /// <c>PCLOCKTOOLS_SIMULATOR=&lt;pc.json&gt;</c>. NOTHING IS EVER LOCKED UNDER IT, and Windows' own
    /// setting is never touched. The file says how the session is:
    /// <c>{"ClockMinutes": 0, "IdleSeconds": 0, "Locked": false}</c>. The clock runs that many
    /// minutes ahead, so a jump of it is a sleep. Beside it, <c>pc.json.locks</c> gets a line per
    /// lock and <c>pc.json.plans</c> holds the simulated power plans. The installed service
    /// never reads it.
    /// </summary>
    public sealed class Simulator : ISession
    {
        public const string EnvironmentVariable = "PCLOCKTOOLS_SIMULATOR";

        private readonly string _file;
        private string? _lockedWith;

        internal Simulator(string file) => _file = Path.GetFullPath(file);

        public static bool IsRequested => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable));

        public static Simulator? FromEnvironment() =>
            IsRequested ? new Simulator(Environment.GetEnvironmentVariable(EnvironmentVariable)!) : null;

        public string LocksFile => _file + ".locks";

        public string PlansFile => _file + ".plans";

        public SessionReading Read()
        {
            string text = ReadText(_file);
            JsonNode? pc = JsonNode.Parse(text);
            // Locked from the lock until the test writes the file again: unlocking, say.
            if (_lockedWith != null && _lockedWith != text) _lockedWith = null;
            return new SessionReading(
                DateTime.UtcNow.AddMinutes(pc?["ClockMinutes"]?.GetValue<double>() ?? 0),
                TimeSpan.FromSeconds(pc?["IdleSeconds"]?.GetValue<double>() ?? 0),
                _lockedWith != null || pc?["Locked"]?.GetValue<bool>() == true);
        }

        public bool Lock()
        {
            _lockedWith = ReadText(_file);
            File.AppendAllText(LocksFile, "lock\n");
            Log.Info("Simulator: locked.");
            return true;
        }

        internal static string ReadText(string file)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    string text = reader.ReadToEnd();
                    if (text.Length > 0 || attempt >= 20) return text;
                }
                catch (IOException) when (attempt < 20)
                {
                    // being written
                }
                System.Threading.Thread.Sleep(25);
            }
        }
    }

    /// <summary>The simulated power plans: a file of plan ids, each with its Ac and Dc.</summary>
    public sealed class SimulatedWakeSetting : IWakeSetting
    {
        private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
        private readonly string _file;

        public SimulatedWakeSetting(string file)
        {
            _file = file;
            if (!File.Exists(file)) Save(new Dictionary<Guid, WakeValue> { [Balanced] = WakeValue.Asks });
        }

        public bool IsSetByPolicy => false;

        public IReadOnlyList<Guid> Plans() => [.. Load().Keys];

        public Guid ActivePlan() => Load().Keys.First();

        public WakeValue? Read(Guid plan) => Load().GetValueOrDefault(plan);

        public bool Write(Guid plan, WakeValue value)
        {
            var plans = Load();
            plans[plan] = value;
            Save(plans);
            return true;
        }

        public void Apply() { }

        private Dictionary<Guid, WakeValue> Load() =>
            JsonSerializer.Deserialize<Dictionary<Guid, WakeValue>>(Simulator.ReadText(_file)) ?? [];

        private void Save(Dictionary<Guid, WakeValue> plans) => TextFileStore.WriteAtomic(_file, JsonSerializer.Serialize(plans), 64 * 1024);
    }
}
