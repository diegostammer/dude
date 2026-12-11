using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.App.ViewModels;

/// <summary>
/// What the SQL Server tools (projects, publishing, comparison, data-tier tasks) share: the SQL Server data sources,
/// their connection strings, and DacFx, which DUDE downloads on first use once the user accepts Microsoft's licence.
/// </summary>
public static class SqlServerTools
{
    /// <summary>The driver id of SQL Server data sources.</summary>
    public const string DriverId = "sqlserver";

    /// <summary>
    /// Turns the resolved settings of a data source (password and tunnel applied) into a SqlClient connection string.
    /// The SQL Server driver can take this over with its own builder.
    /// </summary>
    public static Func<ConnectionSettings, string> ConnectionString { get; set; } = Build;

    /// <summary>The DacFx installation (set by tests; by default under DUDE's data folder).</summary>
    public static DacFxLibrary? Library { get; set; }

    /// <summary>The SQL Server data sources.</summary>
    public static IReadOnlyList<DataSource> Sources(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return [.. services.DataSources.All.Where(s => s.DriverId == DriverId).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Runs work with a connection string to a database of a data source; tunnels stay open while it runs.
    /// </summary>
    public static async Task<T> WithConnectionAsync<T>(AppServices services, DataSource source, string? database, Func<string, Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var (endpoint, connection) = await OpenAsync(services, source, database).ConfigureAwait(true);
        await using (endpoint.ConfigureAwait(true))
        {
            return await work(connection).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Opens a data source's endpoint for a library that connects later by itself (a schema comparison): the connection
    /// string to a database of it, and the endpoint, whose tunnels must stay open until the library is done with it.
    /// </summary>
    public static async Task<(ClientEndpoint Endpoint, string ConnectionString)> OpenAsync(AppServices services, DataSource source, string? database)
    {
        ArgumentNullException.ThrowIfNull(services);
        var endpoint = await services.Connections.OpenEndpointAsync(source, services.DataSources).ConfigureAwait(true);
        var settings = database is { Length: > 0 } ? endpoint.Settings with { Database = database } : endpoint.Settings;
        return (endpoint, ConnectionString(settings));
    }

    /// <summary>
    /// Makes DacFx usable: installed already, or downloaded after the user accepts Microsoft's licence. False when
    /// the user declines.
    /// </summary>
    public static async Task<bool> ReadyAsync(AppServices services, IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var library = Library ??= new DacFxLibrary(Path.Combine(services.Paths.Data, "vendor"));
        if (!library.IsInstalled)
        {
            var ask = services.ConfirmAction ?? ((_, _) => Task.FromResult(false));
            if (!await ask(Loc.Instance["SqlTools.LicenseTitle"], Loc.Instance.Format("SqlTools.License", DacFxLibrary.LicenseUrl)).ConfigureAwait(true))
            {
                return false;
            }

            await library.InstallAsync(progress).ConfigureAwait(true);
        }

        library.Activate();
        return true;
    }

    /// <summary>
    /// Whether a failure of a SQL Server tool is reported in its status line: everything a server, DacFx, a file or a
    /// download can throw; not the runtime's own failures.
    /// </summary>
    public static bool Recoverable(Exception e) => e is not (OutOfMemoryException or StackOverflowException or AccessViolationException or InvalidProgramException);

    /// <summary>A server as SQL Server writes it: the host, with the port after a comma when there is one.</summary>
    internal static string ServerOf(string host, int? port) => port is > 0 ? $"{host},{port}" : host;

    internal static string Build(ConnectionSettings settings)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = ServerOf(settings.Host, settings.Port),
            InitialCatalog = settings.Database ?? string.Empty,
            ApplicationName = settings.ApplicationName ?? "DUDE",
            ConnectTimeout = Math.Max(1, settings.ConnectTimeoutSeconds),
            Encrypt = settings.Tls.Mode switch
            {
                TlsMode.Disable or TlsMode.Allow or TlsMode.Prefer => SqlConnectionEncryptOption.Optional,
                _ => SqlConnectionEncryptOption.Mandatory,
            },
            TrustServerCertificate = settings.Tls.Mode < TlsMode.VerifyCa,
        };
        if (settings.User is { Length: > 0 } user)
        {
            builder.UserID = user;
            builder.Password = settings.Password ?? string.Empty;
        }
        else
        {
            builder.IntegratedSecurity = true;
        }

        return builder.ConnectionString;
    }
}
