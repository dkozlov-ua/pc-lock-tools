using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace PcLockTools.Core
{
    /// <summary>
    /// The service's end of the pipe (<see cref="ServicePipe"/>). Any user signed in at this PC may
    /// connect. All a client can say is whether its own session is guarded, and which session that
    /// is comes from Windows, not from the client.
    ///
    /// Only this process may create instances of the pipe, and the first one is created with
    /// FILE_FLAG_FIRST_PIPE_INSTANCE whenever none of its own is open, so no other process can
    /// sit on the name and pose as the service.
    /// </summary>
    public sealed partial class ServiceServer : IDisposable
    {
        /// <summary>More than there are sessions on any PC: the rest are turned away.</summary>
        internal const int MaxConnections = 32;

        private readonly GuardRegistry _registry;
        private readonly string _pipeName;
        private readonly CancellationTokenSource _stop = new();
        private readonly List<Connection> _connections = [];
        private int _openInstances;

        public ServiceServer(GuardRegistry registry, string pipeName)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _pipeName = pipeName;
            _registry.Changed += Broadcast;
        }

        public void Start() => _ = ListenAsync();

        private static PipeSecurity Security()
        {
            var security = new PipeSecurity();
            using WindowsIdentity self = WindowsIdentity.GetCurrent();
            security.AddAccessRule(new PipeAccessRule(self.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
            // Only this PC's own sign-ins: never another machine's over the network.
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            return security;
        }

        private async Task ListenAsync()
        {
            PipeSecurity security = Security();
            while (!_stop.IsCancellationRequested)
            {
                NamedPipeServerStream? pipe = null;
                try
                {
                    PipeOptions options = PipeOptions.Asynchronous;
                    if (Volatile.Read(ref _openInstances) == 0) options |= PipeOptions.FirstPipeInstance;
                    pipe = NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, options, 0, 0, security);
                    Interlocked.Increment(ref _openInstances);
                    try
                    {
                        await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        Interlocked.Decrement(ref _openInstances);
                        throw;
                    }
                    _ = ServeAsync(pipe);
                    pipe = null;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Error($"ServiceServer: cannot listen on {_pipeName}: {ex.Message}" +
                              (Volatile.Read(ref _openInstances) == 0 ? " (another process may hold the name)" : string.Empty));
                    try { await Task.Delay(1000, _stop.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
                finally
                {
                    pipe?.Dispose();
                }
            }
        }

        private async Task ServeAsync(NamedPipeServerStream pipe)
        {
            var connection = new Connection(pipe);
            try
            {
                lock (_connections)
                {
                    if (_connections.Count >= MaxConnections)
                    {
                        Log.Error($"ServiceServer: {MaxConnections} clients are connected already; one more is turned away.");
                        return;
                    }
                    _connections.Add(connection);
                }
                if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session))
                {
                    Log.Error($"ServiceServer: a client's session is unknown ({Marshal.GetLastPInvokeError()}); it is turned away.");
                    return;
                }

                var reader = new LineReader(pipe);
                while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
                {
                    if (ServicePipe.Deserialize<GuardMessage>(line) is not { } message) break;
                    _registry.Set(connection, session, message.Guarding);
                    await connection.SendAsync(() => _registry.State).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or JsonException
                                           or ObjectDisposedException)
            {
                Log.Info($"ServiceServer: a client left: {ex.Message}");
            }
            catch (Exception ex)
            {
                Log.Error($"ServiceServer: serving a client failed: {ex}");
            }
            finally
            {
                // First of all: nobody guards that session any more.
                _registry.Set(connection, 0, guarding: false);
                lock (_connections) _connections.Remove(connection);
                connection.Dispose();
                Interlocked.Decrement(ref _openInstances);
            }
        }

        private void Broadcast()
        {
            List<Connection> connections;
            lock (_connections) connections = [.. _connections];
            foreach (Connection connection in connections) _ = TellAsync(connection);
        }

        private async Task TellAsync(Connection connection)
        {
            try
            {
                await connection.SendAsync(() => _registry.State).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The client is leaving; its reader cleans up.
            }
        }

        public void Dispose()
        {
            _registry.Changed -= Broadcast;
            _stop.Cancel();
            lock (_connections)
            {
                foreach (Connection connection in _connections) connection.Dispose();
                _connections.Clear();
            }
            _stop.Dispose();
        }

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);

        private sealed class Connection(NamedPipeServerStream pipe) : IDisposable
        {
            private readonly SemaphoreSlim _write = new(1, 1);

            /// <summary>Sends what <paramref name="state"/> says once the line is free, so the last message is always the latest state.</summary>
            public async Task SendAsync(Func<HandoverState> state)
            {
                await _write.WaitAsync().ConfigureAwait(false);
                try
                {
                    await pipe.WriteAsync(ServicePipe.Serialize(state())).ConfigureAwait(false);
                    await pipe.FlushAsync().ConfigureAwait(false);
                }
                finally
                {
                    _write.Release();
                }
            }

            public void Dispose()
            {
                pipe.Dispose();
                _write.Dispose();
            }
        }
    }
}
