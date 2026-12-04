using System.Globalization;
using Dude.Sdk.Backup;

namespace Dude.Drivers.PostgreSql;

/// <summary>Commands that start and remove a PostgreSQL server in a Docker container (the official image's settings).</summary>
public static class PostgresDocker
{
    public const string DefaultImage = "postgres:18-alpine";

    /// <summary>
    /// docker run for a detached server named <paramref name="container"/>, published on <paramref name="port"/> of this
    /// computer. The password travels in POSTGRES_PASSWORD from docker's own environment, never on the command line.
    /// </summary>
    public static NativeCommand Run(string container, string image, int port, string user, string password, string database)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        ArgumentNullException.ThrowIfNull(password);
        return new NativeCommand("docker",
        [
            "run", "--detach", "--name", container.Trim(), "--publish", port.ToString(CultureInfo.InvariantCulture) + ":5432",
            "--env", "POSTGRES_USER=" + user, "--env", "POSTGRES_DB=" + database, "--env", "POSTGRES_PASSWORD", image.Trim(),
        ])
        {
            Secrets = new Dictionary<string, string>(StringComparer.Ordinal) { ["POSTGRES_PASSWORD"] = password },
        };
    }

    /// <summary>docker rm --force: stops and removes the container.</summary>
    public static NativeCommand Remove(string container)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        return new NativeCommand("docker", ["rm", "--force", container.Trim()]);
    }
}
