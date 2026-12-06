using System.Diagnostics.CodeAnalysis;
using System.Management;
using System.Runtime.Versioning;

namespace Dude.Core.Connections;

/// <summary>A Windows service as WMI's Win32_Service reports it: its name, state (Running, Stopped, …) and start mode.</summary>
public sealed record ServiceStatus(string Name, string State, string StartMode);

/// <summary>Reads the state of a Windows service on a computer; null when the computer has no such service.</summary>
public interface IServiceStatusReader
{
    Task<ServiceStatus?> ReadAsync(string computer, string service, CancellationToken cancellationToken = default);
}

/// <summary>
/// The Windows services of SQL Server instances: an instance's service name, the WMI query of its state, and the
/// reader of this machine (WMI through System.Management on Windows; none elsewhere, where DUDE checks a server by
/// connecting to it).
/// </summary>
public static class SqlServerServices
{
    /// <summary>The service of the default instance.</summary>
    public const string DefaultInstance = "MSSQLSERVER";

    /// <summary>The service of an instance: MSSQLSERVER for the default one, MSSQL$NAME for a named one.</summary>
    public static string ServiceName(string? instance) =>
        string.IsNullOrWhiteSpace(instance) || instance.Trim().Equals(DefaultInstance, StringComparison.OrdinalIgnoreCase) ? DefaultInstance : "MSSQL$" + instance.Trim();

    /// <summary>The computer a host names for WMI: the local one for ".", "(local)" and localhost.</summary>
    public static string Computer(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var name = host.Split('\\')[0].Trim();
        return name is "." or "(local)" or "" || name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "." : name;
    }

    /// <summary>
    /// The computer and instance a named pipe reaches: \\computer\pipe\sql\query is the default instance,
    /// \\computer\pipe\MSSQL$NAME\sql\query a named one.
    /// </summary>
    public static (string Computer, string? Instance) FromPipe(string pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        var parts = pipe.TrimStart('\\').Split('\\');
        var instance = parts.Length > 2 && parts[2].StartsWith("MSSQL$", StringComparison.OrdinalIgnoreCase) ? parts[2][6..] : null;
        return (Computer(parts[0]), instance);
    }

    /// <summary>The computer and instance a TCP host names: "computer\NAME" or the instance property.</summary>
    public static (string Computer, string? Instance) FromHost(string host, string? instance)
    {
        ArgumentNullException.ThrowIfNull(host);
        return (Computer(host), instance ?? (host.Split('\\') is [_, var named] ? named : null));
    }

    /// <summary>The WQL query of a service's state.</summary>
    public static string Query(string service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return $"SELECT Name, State, StartMode FROM Win32_Service WHERE Name = '{service.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}'";
    }

    /// <summary>The WMI namespace of a computer's services.</summary>
    public static string Scope(string computer) => $@"\\{computer}\root\cimv2";

    /// <summary>The reader of this machine: WMI on Windows, none elsewhere.</summary>
    [ExcludeFromCodeCoverage(Justification = "WMI exists only on Windows; the live Windows tests (DUDE_TEST_MSSQL_WINDOWS) use it.")]
    public static IServiceStatusReader? ForThisMachine() => OperatingSystem.IsWindows() ? new WmiServiceStatusReader() : null;
}

/// <summary>Service states read through WMI (Win32_Service) on the computer named, with this user's Windows credentials.</summary>
[SupportedOSPlatform("windows")]
[ExcludeFromCodeCoverage(Justification = "WMI exists only on Windows; the live Windows tests (DUDE_TEST_MSSQL_WINDOWS) use it.")]
public sealed class WmiServiceStatusReader : IServiceStatusReader
{
    public Task<ServiceStatus?> ReadAsync(string computer, string service, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var scope = new ManagementScope(SqlServerServices.Scope(computer));
        scope.Connect();
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(SqlServerServices.Query(service)));
        using var found = searcher.Get();
        foreach (var item in found.Cast<ManagementObject>())
        {
            using (item)
            {
                return new ServiceStatus((string)item["Name"], (string)item["State"], (string)item["StartMode"]);
            }
        }

        return (ServiceStatus?)null;
    }, cancellationToken);
}
