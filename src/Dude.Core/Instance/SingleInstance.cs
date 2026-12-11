using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Dude.Core.Instance;

/// <summary>
/// Keeps one DUDE window per user (unless multiple instances are allowed). The first instance holds a lock
/// file and listens on a Unix domain socket; later launches send their arguments there and exit.
/// Unix domain sockets work on Windows 10 1803+, macOS and Linux.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly FileStream? _lock;
    private readonly Socket? _listener;
    private readonly CancellationTokenSource _cts = new();

    private SingleInstance(FileStream? lockFile, Socket? listener)
    {
        _lock = lockFile;
        _listener = listener;
    }

    /// <summary>True when this process is the primary instance.</summary>
    public bool IsPrimary => _lock is not null;

    /// <summary>Raised on the primary instance when another launch forwards its arguments.</summary>
    public event EventHandler<IReadOnlyList<string>>? ArgumentsReceived;

    /// <summary>The primary instance's listening for later launches; it ends when the instance is disposed.</summary>
    internal Task Listening { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Tries to become the primary instance in <paramref name="directory"/>. When another instance already
    /// runs, forwards <paramref name="args"/> to it and returns a non-primary result.
    /// </summary>
    public static SingleInstance Acquire(string directory, IReadOnlyList<string> args)
    {
        Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, "instance.lock");
        var socketPath = SocketPathFor(directory);
        FileStream lockFile;
        try
        {
            lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            Forward(socketPath, args);
            return new SingleInstance(null, null);
        }

        if (File.Exists(socketPath))
        {
            File.Delete(socketPath); // stale socket from a crashed instance
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));
        listener.Listen(4);
        var instance = new SingleInstance(lockFile, listener);
        instance.Listening = instance.AcceptLoopAsync();
        return instance;
    }

    /// <summary>Longest socket path every supported OS accepts (Linux allows 108 bytes, macOS 104).</summary>
    internal const int MaxSocketPath = 100;

    /// <summary>
    /// The socket next to the lock file, or, when that path is too long for a Unix domain socket, a
    /// short per-folder name in the temporary folder (a hash of the folder keeps instances apart).
    /// </summary>
    public static string SocketPathFor(string directory)
    {
        var path = Path.Combine(Path.GetFullPath(directory), "instance.sock");
        if (Encoding.UTF8.GetByteCount(path) <= MaxSocketPath)
        {
            return path;
        }

        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(directory))))[..16];
        return Path.Combine(Path.GetTempPath(), $"dude-{hash}.sock");
    }

    /// <summary>Sends arguments to the primary instance. Returns false when no instance is listening.</summary>
    public static bool Forward(string socketPath, IReadOnlyList<string> args)
    {
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(socketPath));
            client.Send(JsonSerializer.SerializeToUtf8Bytes(args));
            client.Shutdown(SocketShutdown.Send);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener?.Dispose();
        _lock?.Dispose();
        _cts.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener!.AcceptAsync(_cts.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[4096];
                int read;
                while ((read = await client.ReceiveAsync(chunk, SocketFlags.None, _cts.Token).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                }

                var args = JsonSerializer.Deserialize<string[]>(Encoding.UTF8.GetString(buffer.ToArray())) ?? [];
                ArgumentsReceived?.Invoke(this, args);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is SocketException or JsonException or ObjectDisposedException)
            {
                // A malformed or aborted message from another launch must not stop the listener.
            }
        }
    }
}
