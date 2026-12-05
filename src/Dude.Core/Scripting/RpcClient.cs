using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dude.Core.Scripting;

/// <summary>A language server or debug adapter refused a request, failed, or went away.</summary>
public sealed class ScriptServiceException : Exception
{
    public ScriptServiceException()
    {
    }

    public ScriptServiceException(string message)
        : base(message)
    {
    }

    public ScriptServiceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Messages framed as the Language Server and Debug Adapter protocols frame them over a pair of streams: a
/// "Content-Length: n" header, an empty line, then n bytes of UTF-8 JSON.
/// </summary>
public sealed class MessageChannel(Stream input, Stream output)
{
    /// <summary>JSON as is: non-ASCII text is sent as UTF-8, not escaped.</summary>
    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly byte[] _one = new byte[1];

    /// <summary>Writes one message (writers take turns, so messages never interleave).</summary>
    public async Task WriteAsync(JsonNode message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var body = Encoding.UTF8.GetBytes(message.ToJsonString(Plain));
        var header = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n\r\n"));
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>
    /// Reads the next message; null when the stream ends. Headers other than Content-Length are skipped; a message
    /// that is not a JSON object, or a missing length, is a <see cref="JsonException"/> or <see cref="InvalidDataException"/>.
    /// </summary>
    public async Task<JsonObject?> ReadAsync(CancellationToken cancellationToken = default)
    {
        int? length = null;
        while (await ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                var body = new byte[length ?? throw new InvalidDataException("A message without a Content-Length header.")];
                await input.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
                return JsonNode.Parse(body) as JsonObject ?? throw new JsonException("A message that is not a JSON object.");
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                length = int.Parse(line[(colon + 1)..].Trim(), CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    /// <summary>One header line without its CR LF; null at the end of the stream.</summary>
    private async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        while (await input.ReadAsync(_one, cancellationToken).ConfigureAwait(false) == 1)
        {
            var c = (char)_one[0];
            if (c == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            line.Append(c);
        }

        return null;
    }
}

/// <summary>
/// The client side of a JSON message protocol over streams (a language server's or a debug adapter's standard input
/// and output): requests wait for their responses, everything else goes to <see cref="HandleAsync"/>. When the other
/// side ends (or sends what cannot be read), waiting requests fail and <see cref="Closed"/> is raised.
/// </summary>
public abstract class RpcClient : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pending = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private int _disposed;
    private readonly IDisposable? _owner;
    private Task? _reader;
    private int _nextId;

    /// <param name="fromServer">What the server writes (its standard output).</param>
    /// <param name="toServer">What the server reads (its standard input).</param>
    /// <param name="owner">Disposed with the client: the server's process.</param>
    protected RpcClient(Stream fromServer, Stream toServer, IDisposable? owner)
    {
        Channel = new MessageChannel(fromServer, toServer);
        _owner = owner;
    }

    protected MessageChannel Channel { get; }

    /// <summary>The other side ended; requests fail from now on.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Raised once, on a background thread, when the other side ends.</summary>
    public event EventHandler? Closed;

    /// <summary>Starts reading messages (called by the constructor of each protocol).</summary>
    protected void StartReading() => _reader = Task.Run(ReadAsync);

    private async Task ReadAsync()
    {
        try
        {
            while (await Channel.ReadAsync(_stop.Token).ConfigureAwait(false) is { } message)
            {
                await HandleAsync(message).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException or NullReferenceException or FormatException or OverflowException or ObjectDisposedException or OperationCanceledException)
        {
            // The other side went away or broke the protocol: the session is over either way.
        }

        IsClosed = true;
        foreach (var waiting in _pending.Values)
        {
            waiting.TrySetException(new ScriptServiceException("The connection was closed."));
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A message that is not the response to a waiting request.</summary>
    protected abstract Task HandleAsync(JsonObject message);

    /// <summary>The next request number.</summary>
    protected int NextId() => Interlocked.Increment(ref _nextId);

    /// <summary>Sends <paramref name="message"/> (a request numbered <paramref name="id"/>) and waits for its response.</summary>
    protected async Task<JsonNode?> RequestAsync(int id, JsonObject message, CancellationToken cancellationToken)
    {
        var key = id.ToString(CultureInfo.InvariantCulture);
        var response = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[key] = response;
        if (IsClosed)
        {
            _pending.TryRemove(key, out _);
            throw new ScriptServiceException("The connection was closed.");
        }

        await SendAsync(message, cancellationToken).ConfigureAwait(false);
        using (cancellationToken.Register(() => response.TrySetCanceled(cancellationToken)))
        {
            try
            {
                return await response.Task.ConfigureAwait(false);
            }
            finally
            {
                _pending.TryRemove(key, out _);
            }
        }
    }

    /// <summary>Completes the request numbered <paramref name="key"/> with a result, or fails it with <paramref name="error"/>.</summary>
    protected void Complete(string key, JsonNode? result, string? error)
    {
        if (_pending.TryRemove(key, out var waiting))
        {
            if (error is null)
            {
                waiting.TrySetResult(result?.DeepClone());
            }
            else
            {
                waiting.TrySetException(new ScriptServiceException(error));
            }
        }
    }

    /// <summary>Sends a message without waiting for anything; a server that went away is a <see cref="ScriptServiceException"/>.</summary>
    protected async Task SendAsync(JsonObject message, CancellationToken cancellationToken = default)
    {
        try
        {
            await Channel.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            throw new ScriptServiceException(e.Message, e);
        }
    }

    /// <summary>Stops reading and ends the server's process.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return; // disposed already (a session's end and the application's end can both get here)
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        _owner?.Dispose();
        try
        {
            // A stream that ignores the cancellation (a pipe whose writer is still there) is not waited for long.
            await _reader!.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        _stop.Dispose();
        GC.SuppressFinalize(this);
    }
}
