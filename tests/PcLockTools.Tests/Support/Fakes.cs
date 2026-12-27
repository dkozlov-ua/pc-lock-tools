using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PcLockTools.Core;
using PcLockTools.Services;

namespace PcLockTools.Tests
{
    /// <summary>A data folder of a test's own.</summary>
    internal sealed class TempDataScope : IDisposable
    {
        private readonly string _before = AppPaths.DataDir;

        public TempDataScope()
        {
            Dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PcLockToolsTests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Dir);
            AppPaths.UseDataDirectoryForCurrentProcess(Dir);
        }

        public string Dir { get; }

        public void Dispose()
        {
            AppPaths.UseDataDirectoryForCurrentProcess(_before);
            try { System.IO.Directory.Delete(Dir, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    /// <summary>
    /// A session on a clock of its own: time passes with <see cref="Wait"/>, a sleep with
    /// <see cref="Sleep"/>, and an input is <see cref="Touch"/>. It counts the locks.
    /// </summary>
    internal sealed class FakeSession : ISession
    {
        private DateTime _now = new(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc);
        private DateTime _lastInput = new(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc);

        public DateTime Now => _now;
        public bool KnowsIdle { get; set; } = true;
        public bool KnowsLocked { get; set; } = true;
        public bool IsLocked { get; set; }
        public bool RefusesToLock { get; set; }
        /// <summary>Takes the request, and then does not lock.</summary>
        public bool IgnoresLock { get; set; }
        public int Locks { get; private set; }

        /// <summary>Called for every step of <see cref="Wait"/>: the guard's poll.</summary>
        public Action? Poll { get; set; }

        public SessionReading Read() => new(_now, KnowsIdle ? _now - _lastInput : null, KnowsLocked ? IsLocked : null);

        public bool Lock()
        {
            Locks++;
            if (RefusesToLock) return false;
            if (!IgnoresLock) IsLocked = true;
            return true;
        }

        public void Touch() => _lastInput = _now;

        /// <summary>Awake for this long, polled every 2 seconds.</summary>
        public void Wait(TimeSpan time)
        {
            for (DateTime end = _now + time; _now < end;)
            {
                _now += TimeSpan.FromSeconds(Math.Min(2, (end - _now).TotalSeconds));
                Poll?.Invoke();
            }
        }

        /// <summary>Asleep: nothing polls. Waking by a key is an input of its own, a second before the next poll.</summary>
        public void Sleep(TimeSpan time, bool wokenByKey = true)
        {
            _now += time;
            if (wokenByKey) Touch();
            _now += TimeSpan.FromSeconds(1);
            Poll?.Invoke();
        }

        public void SetClock(TimeSpan by, bool inputToo = true)
        {
            _now += by;
            // Windows counts idle time in ticks, which a change of the clock does not touch.
            if (inputToo) _lastInput += by;
        }
    }

    internal sealed class FakeWakeSetting : IWakeSetting
    {
        public static readonly Guid Balanced = new("11111111-1111-1111-1111-111111111111");
        public static readonly Guid Saver = new("22222222-2222-2222-2222-222222222222");
        public static readonly Guid Vendor = new("33333333-3333-3333-3333-333333333333");

        public Dictionary<Guid, WakeValue> Values { get; } = new()
        {
            [Balanced] = WakeValue.Asks,
            [Saver] = new WakeValue(0, 1),
        };

        public Guid Active { get; set; } = Balanced;
        public HashSet<Guid> Refusing { get; } = [];
        public int Applied { get; private set; }
        public bool IsSetByPolicy { get; set; }
        /// <summary>Runs before each write; may throw, like a crash halfway.</summary>
        public Action<Guid>? BeforeWrite { get; set; }

        public IReadOnlyList<Guid> Plans() => [.. Values.Keys];
        public Guid ActivePlan() => Active;
        public WakeValue? Read(Guid plan) => Values.GetValueOrDefault(plan);

        public bool Write(Guid plan, WakeValue value)
        {
            BeforeWrite?.Invoke(plan);
            if (Refusing.Contains(plan)) return false;
            Values[plan] = value;
            return true;
        }

        public void Apply() => Applied++;
    }

    internal sealed class FakeOriginalValues : IOriginalValues
    {
        public Dictionary<Guid, WakeValue>? Saved { get; set; }

        public IReadOnlyDictionary<Guid, WakeValue>? Load() => Saved;
        public void Save(IReadOnlyDictionary<Guid, WakeValue> values) => Saved = values.ToDictionary();
        public void Clear() => Saved = null;
    }

    internal sealed class FakeGuard : IAwayGuard
    {
        public event Action? Changed;
        public IReadOnlyList<GuardEvent> Events { get; private set; } = [];
        public string? Problem { get; private set; }

        public void Set(string? problem = null, params GuardEvent[] events)
        {
            Problem = problem;
            Events = events;
            Changed?.Invoke();
        }
    }

    internal sealed class FakeServiceLink : IServiceLink
    {
        public event Action? Changed;
        public HandoverState? State { get; private set; } = new(WindowsAsks: false, Problem: null);
        public bool IsMissing { get; private set; }

        public void Set(HandoverState? state, bool missing = false)
        {
            State = state;
            IsMissing = missing;
            Changed?.Invoke();
        }
    }

    internal sealed class FakeStartupRegistration : IStartupRegistration
    {
        public bool IsEnabled { get; set; }
        public bool Refuses { get; set; }

        public bool TrySetEnabled(bool enabled)
        {
            if (!Refuses) IsEnabled = enabled;
            return !Refuses;
        }
    }

    internal sealed class FakeUpdater : IUpdater
    {
        public Version? CurrentVersion { get; set; } = new(1, 0, 0);
        public bool IsInstallation { get; set; } = true;
        public UpdateCheckResult Result { get; set; } = new(UpdateCheckStatus.UpToDate, null, "v1.0.0");
        public Exception? CheckFailure { get; set; }
        public Exception? DownloadFailure { get; set; }
        public Exception? InstallFailure { get; set; }
        public List<(string Path, string Sha256)> Started { get; } = [];

        public static UpdateCheckResult Newer(string notes = "What is new") =>
            new(UpdateCheckStatus.Available, new UpdateRelease(new Version(1, 1, 0), "v1.1.0", notes, "https://example.invalid/setup.exe", "abc", 10), null);

        public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            CheckFailure == null ? Task.FromResult(Result) : Task.FromException<UpdateCheckResult>(CheckFailure);

        public Task<string> DownloadAsync(UpdateRelease release, CancellationToken cancellationToken = default) =>
            DownloadFailure == null ? Task.FromResult("setup.exe") : Task.FromException<string>(DownloadFailure);

        public void StartInstaller(string setupPath, string sha256)
        {
            if (InstallFailure != null) throw InstallFailure;
            Started.Add((setupPath, sha256));
        }
    }
}
