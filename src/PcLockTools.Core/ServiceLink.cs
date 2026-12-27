using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PcLockTools.Core
{
    /// <summary>The app's view of the service, for the window.</summary>
    public interface IServiceLink
    {
        event Action? Changed;

        /// <summary>What the service last said; null while there is none to ask.</summary>
        HandoverState? State { get; }

        /// <summary>The service did not answer the last time it was tried. False at first, while the answer is on its way.</summary>
        bool IsMissing { get; }
    }

    /// <summary>
    /// The app's end of the pipe: connects to the service, again and again for as long as it must,
    /// and tells it whether PC lock tools is on. While this connection stands and says so,
    /// Windows does not ask at a wake.
    /// </summary>
    public sealed class ServiceLink : IServiceLink, IDisposable
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

        private readonly string _pipeName;
        private readonly SettingsStore _settings;
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim _settingsChanged = new(0);
        private HandoverState? _state;
        private volatile bool _missing;
        private Task? _run;

        public ServiceLink(string pipeName, SettingsStore settings)
        {
            _pipeName = pipeName;
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public event Action? Changed;

        public HandoverState? State => Volatile.Read(ref _state);

        public bool IsMissing => _missing;

        public void Start()
        {
            _settings.Changed += OnSettingsChanged;
            _run = RunAsync(_stop.Token);
        }

        private void OnSettingsChanged() => _settingsChanged.Release();

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
                        TokenImpersonationLevel.Anonymous);
                    await pipe.ConnectAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                    Log.Info("ServiceLink: connected.");
                    await TalkAsync(pipe, cancellationToken).ConfigureAwait(false);
                    Log.Info("ServiceLink: the service has gone.");
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    if (!_missing) Log.Info($"ServiceLink: no service: {ex.Message}");
                    Set(null, missing: true);
                }
                Set(null, _missing);
                try { await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>Until the connection ends: says what the settings say, and hears the service.</summary>
        private async Task TalkAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task writing = WriteAsync(pipe, ended.Token);
            try
            {
                var reader = new LineReader(pipe);
                while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                {
                    if (ServicePipe.Deserialize<HandoverState>(line) is { } state) Set(state, missing: false);
                }
            }
            finally
            {
                await ended.CancelAsync().ConfigureAwait(false);
                try { await writing.ConfigureAwait(false); }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            }
        }

        private async Task WriteAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
        {
            while (true)
            {
                await pipe.WriteAsync(ServicePipe.Serialize(new GuardMessage(_settings.Current.Enabled)), cancellationToken).ConfigureAwait(false);
                await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
                await _settingsChanged.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private void Set(HandoverState? state, bool missing)
        {
            if (Volatile.Read(ref _state) == state && _missing == missing) return;
            _missing = missing;
            Volatile.Write(ref _state, state);
            Changed?.Invoke();
        }

        public void Dispose()
        {
            _settings.Changed -= OnSettingsChanged;
            _stop.Cancel();
            try { _run?.Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException) { }
            _stop.Dispose();
            _settingsChanged.Dispose();
        }
    }
}
