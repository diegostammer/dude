using DotNet.Testcontainers.Containers;

namespace Dude.Testing;

/// <summary>Starts test database containers.</summary>
public static class Containers
{
    /// <summary>How long one container may take to accept a login (the wait strategies' timeout).</summary>
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromMinutes(4);

    /// <summary>
    /// Builds and starts a container; one that is not ready in time is replaced by a new one, once. A container has
    /// started on this machine (Docker Desktop under WSL) without its published port ever taking connections, while the
    /// same image started again at once. The first container's log is kept in the error when both fail.
    /// </summary>
    public static async Task<T> StartAsync<T>(Func<T> build, CancellationToken cancellationToken = default)
        where T : IContainer
    {
        ArgumentNullException.ThrowIfNull(build);
        string? firstLog = null;
        for (var attempt = 1; ; attempt++)
        {
            var container = build();
            try
            {
                await container.StartAsync(cancellationToken).ConfigureAwait(false);
                return container;
            }
            catch (TimeoutException e)
            {
                // Everything about the container is read before it is disposed: a disposed container has no name.
                var log = await DescribeAsync(container).ConfigureAwait(false);
                await container.DisposeAsync().ConfigureAwait(false);
                if (attempt == 2)
                {
                    throw new TimeoutException($"Two containers were not ready in time.\nFirst: {firstLog}\nSecond: {log}", e);
                }

                firstLog = log;
                Console.Error.WriteLine($"[containers] not ready in {ReadyTimeout.TotalMinutes} minutes, starting another: {log}");
            }
        }
    }

    private static async Task<string> DescribeAsync(IContainer container)
    {
        var name = $"{container.Name} ({container.Image.FullName})";
        try
        {
            var (stdout, stderr) = await container.GetLogsAsync(ct: CancellationToken.None).ConfigureAwait(false);
            return $"{name}:\n{Tail(stdout)}\n{Tail(stderr)}";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return $"{name}: its log could not be read ({e.Message})";
        }
    }

    private static string Tail(string text)
    {
        var lines = text.Split('\n');
        return string.Join('\n', lines.Skip(Math.Max(0, lines.Length - 30)));
    }
}
