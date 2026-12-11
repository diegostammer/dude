using System.Diagnostics.CodeAnalysis;
using Avalonia.Media.Imaging;
using Dude.Core.Settings;

namespace Dude.App.Services;

/// <summary>
/// Map tiles from the user's tile servers: fetched a few at a time, the pictures kept in a small cache (the least
/// recently used go first). A tile that failed is not asked for again; the map shows the vector map where it is.
/// </summary>
public sealed class TileCache : IDisposable
{
    private readonly HttpClient _http;
    private readonly Func<string, string?> _secret;
    private readonly int _capacity;
    private readonly SemaphoreSlim _slots = new(4);
    private readonly object _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Url, Bitmap Image)>> _cached = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Url, Bitmap Image)> _recent = new();
    private readonly Dictionary<string, List<Action>> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);

    /// <param name="handler">Sends the requests (the system's proxy settings apply by default).</param>
    /// <param name="secret">Reads a layer's API key from the secret store.</param>
    /// <param name="capacity">How many pictures are kept.</param>
    public TileCache(HttpMessageHandler handler, Func<string, string?> secret, int capacity = 256)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        _secret = secret;
        _capacity = capacity;
    }

    /// <summary>How many pictures are kept now.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _cached.Count;
            }
        }
    }

    /// <summary>The picture of a tile, if it has arrived.</summary>
    public Bitmap? Get(TileLayer layer, int z, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(layer);
        lock (_lock)
        {
            if (!_cached.TryGetValue(layer.Url(z, x, y), out var node))
            {
                return null;
            }

            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Image;
        }
    }

    /// <summary>Whether fetching a tile failed.</summary>
    public bool HasFailed(TileLayer layer, int z, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(layer);
        lock (_lock)
        {
            return _failed.Contains(layer.Url(z, x, y));
        }
    }

    /// <summary>Fetches a tile unless it is here, on its way or failed; <paramref name="done"/> is called (on any thread) when it arrives or fails.</summary>
    public void Request(TileLayer layer, int z, int x, int y, Action done)
    {
        ArgumentNullException.ThrowIfNull(layer);
        var url = layer.Url(z, x, y);
        lock (_lock)
        {
            if (_cached.ContainsKey(url) || _failed.Contains(url))
            {
                return;
            }

            if (_pending.TryGetValue(url, out var waiting))
            {
                waiting.Add(done);
                return;
            }

            _pending[url] = [done];
        }

        _ = FetchAsync(url, layer.ApiKeyHeader, _secret(layer.SecretKey));
    }

    [SuppressMessage("Design", "CA1031", Justification = "Whatever goes wrong with a tile (the server, the network, the picture), the map shows the vector map there.")]
    private async Task FetchAsync(string url, string? header, string? key)
    {
        Bitmap? image = null;
        await _slots.WaitAsync().ConfigureAwait(false);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(header) && key is not null)
            {
                request.Headers.TryAddWithoutValidation(header, key);
            }

            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var stream = new MemoryStream(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            image = new Bitmap(stream);
        }
        catch (Exception)
        {
            // The tile is remembered as failed below.
        }
        finally
        {
            _slots.Release();
        }

        List<Action> waiting;
        lock (_lock)
        {
            waiting = _pending[url];
            _pending.Remove(url);
            if (image is null)
            {
                _failed.Add(url);
            }
            else
            {
                _cached[url] = _recent.AddFirst((url, image));
                while (_cached.Count > _capacity)
                {
                    _cached.Remove(_recent.Last!.Value.Url);
                    _recent.RemoveLast();
                }
            }
        }

        foreach (var done in waiting)
        {
            done();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _slots.Dispose();
    }
}
