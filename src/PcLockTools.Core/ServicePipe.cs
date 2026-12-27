using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PcLockTools.Core
{
    /// <summary>
    /// How the tray app talks to PcLockTools.Service: a named pipe with one line of JSON per
    /// message. The app sends <see cref="GuardMessage"/>: whether it locks the PC now; the
    /// service answers, and says so again whenever it changes, with a <see cref="HandoverState"/>.
    /// The connection itself is the message that matters most: once it ends, the service gives
    /// Windows its own lock back (<see cref="GuardRegistry"/>).
    /// </summary>
    public static class ServicePipe
    {
        /// <summary>The installed service's name with the Service Control Manager.</summary>
        public const string ServiceName = "PcLockTools";

        /// <summary>Held by the service process for its whole life: the setup waits on it before it replaces the files.</summary>
        public const string ProcessMutexName = @"Global\PcLockTools-Service";

        /// <summary>The pipe of the service, or of a console-mode service for the named <see cref="AppInstance"/>.</summary>
        public static string PipeName(string instanceSuffix) => "PcLockTools" + instanceSuffix + "-Service";

        /// <summary>Far more than any message here takes: a client that sends more is cut off.</summary>
        internal const int MaxLineBytes = 4096;

        internal static byte[] Serialize<T>(T message) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");

        internal static T? Deserialize<T>(string line) where T : class => JsonSerializer.Deserialize<T>(line);
    }

    /// <param name="Guarding">PC lock tools is on and locks this session itself.</param>
    public sealed record GuardMessage(bool Guarding);

    /// <summary>Reads lines of at most <see cref="ServicePipe.MaxLineBytes"/> from a stream.</summary>
    internal sealed class LineReader(Stream stream)
    {
        private readonly byte[] _buffer = new byte[ServicePipe.MaxLineBytes];
        private int _end;

        /// <summary>The next line, without its line end; null at the end of the stream.</summary>
        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                int newline = Array.IndexOf(_buffer, (byte)'\n', 0, _end);
                if (newline >= 0)
                {
                    string line = Encoding.UTF8.GetString(_buffer, 0, newline);
                    _end -= newline + 1;
                    Buffer.BlockCopy(_buffer, newline + 1, _buffer, 0, _end);
                    return line;
                }
                if (_end == _buffer.Length) throw new InvalidDataException("A message is too long.");
                int read = await stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
                if (read == 0) return null;
                _end += read;
            }
        }
    }
}
