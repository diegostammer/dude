using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Dude.App.Tests;

/// <summary>
/// An in-process tile server for the map tests: every path ending in ".png" gets a 256×256 picture of one colour
/// (<see cref="Colour"/>); paths with "/fail/" answer 500 and paths with "/junk/" answer bytes that are no picture.
/// Each request is recorded with its "X-Key" header.
/// </summary>
public sealed class TileServer : IDisposable
{
    public static readonly Color Colour = Color.FromRgb(200, 30, 30);

    private readonly HttpListener _listener = new();
    private readonly byte[] _tile = Png(Colour);

    public TileServer()
    {
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        Url = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = Task.Run(ServeAsync);
    }

    /// <summary>The server's address, without a slash at the end.</summary>
    public string Url { get; }

    /// <summary>The paths asked for, with the API key sent (if any).</summary>
    public ConcurrentQueue<(string Path, string? Key)> Requests { get; } = new();

    /// <summary>The (z, x, y) of the tiles asked for under <paramref name="layer"/> ("/…/layer/z/x/y.png").</summary>
    public HashSet<(int Z, int X, int Y)> Asked(string layer) =>
    [
        .. Requests.Select(r => r.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length >= 4 && p[^4] == layer)
            .Select(p => (int.Parse(p[^3], System.Globalization.CultureInfo.InvariantCulture), int.Parse(p[^2], System.Globalization.CultureInfo.InvariantCulture), int.Parse(p[^1][..^4], System.Globalization.CultureInfo.InvariantCulture))),
    ];

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            var path = context.Request.Url!.AbsolutePath;
            Requests.Enqueue((path, context.Request.Headers["X-Key"]));
            var response = context.Response;
            var body = path.Contains("/junk/", StringComparison.Ordinal) ? "not a picture"u8.ToArray() : _tile;
            response.StatusCode = path.Contains("/fail/", StringComparison.Ordinal) ? 500 : 200;
            response.ContentType = "image/png";
            try
            {
                await response.OutputStream.WriteAsync(body);
                response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>A PNG of 256×256 pixels of <paramref name="colour"/>.</summary>
    public static byte[] Png(Color colour)
    {
        using var bitmap = new WriteableBitmap(new PixelSize(256, 256), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
        {
            var pixels = new int[256 * 256];
            Array.Fill(pixels, unchecked((int)colour.ToUInt32()));
            Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    /// <summary>The colour <paramref name="control"/> draws at <paramref name="at"/> (rendered on its own).</summary>
    public static Color PixelAt(Visual control, Point at)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)control.Bounds.Width, (int)control.Bounds.Height));
        bitmap.Render(control);
        var bytes = new byte[4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect((int)at.X, (int)at.Y, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        }
        finally
        {
            handle.Free();
        }

        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }

    public void Dispose() => _listener.Close();
}
