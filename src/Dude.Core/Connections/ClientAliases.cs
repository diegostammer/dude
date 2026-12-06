using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Dude.Core.Connections;

/// <summary>Reads the SQL Server client aliases a machine has configured: each alias's name and its value.</summary>
public interface IClientAliasReader
{
    IReadOnlyList<KeyValuePair<string, string>> Read();
}

/// <summary>
/// SQL Server client aliases of Windows (written by the client network utility or SQL Server Configuration Manager in
/// HKLM\SOFTWARE\Microsoft\MSSQLServer\Client\ConnectTo, for 64-bit and 32-bit programs): read through a reader, as
/// DUDE server aliases for SQL Server, and merged with DUDE's own (which win when both name one).
/// </summary>
public static class ClientAliases
{
    /// <summary>The registry key of the client aliases, under HKEY_LOCAL_MACHINE.</summary>
    public const string Key = @"SOFTWARE\Microsoft\MSSQLServer\Client\ConnectTo";

    /// <summary>The origin of aliases read from the registry.</summary>
    public const string Registry = "registry";

    /// <summary>An alias that reaches its server through a named pipe (its host is the pipe's path).</summary>
    public const string NamedPipes = "np";

    /// <summary>An alias that reaches its server by shared memory.</summary>
    public const string SharedMemory = "lpc";

    /// <summary>The SQL Server driver's property that turns shared memory on.</summary>
    public const string SharedMemoryProperty = "shared_memory";

    private const string SqlServer = "sqlserver";

    /// <summary>
    /// An alias from its registry value: "DBMSSOCN,server[,port]" (TCP), "DBNMPNTW,\\server\pipe\sql\query" (named
    /// pipes) or "DBMSLPCN,server" (shared memory); null for other libraries or a value that cannot be read.
    /// </summary>
    public static ServerAlias? Parse(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (name.Trim().Length == 0 || parts.Length < 2 || parts[1].Length == 0)
        {
            return null;
        }

        var alias = new ServerAlias { Name = name.Trim(), Host = parts[1], DriverId = SqlServer, Origin = Registry };
        switch (parts[0].ToUpperInvariant())
        {
            case "DBMSSOCN" when parts.Length == 2:
                return alias;
            case "DBMSSOCN" when parts.Length == 3 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535:
                alias.Port = port;
                return alias;
            case "DBNMPNTW" when parts.Length == 2:
                alias.Protocol = NamedPipes;
                return alias;
            case "DBMSLPCN" when parts.Length == 2:
                alias.Protocol = SharedMemory;
                return alias;
            default:
                return null;
        }
    }

    /// <summary>The aliases a reader finds, once per name (the first view's wins); none without a reader.</summary>
    public static IReadOnlyList<ServerAlias> Read(IClientAliasReader? reader)
    {
        if (reader is null)
        {
            return [];
        }

        return [.. reader.Read().Select(v => Parse(v.Key, v.Value)).OfType<ServerAlias>().DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>DUDE's own aliases, then the client's whose names DUDE's do not use for SQL Server.</summary>
    public static IReadOnlyList<ServerAlias> Merge(IEnumerable<ServerAlias> own, IEnumerable<ServerAlias> client)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(client);
        var mine = own.ToList();
        return [.. mine, .. client.Where(c => !mine.Any(m => m.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase) && (m.DriverId is null || m.DriverId == SqlServer)))];
    }

    /// <summary>The reader of this machine's registry on Windows; none elsewhere.</summary>
    [ExcludeFromCodeCoverage(Justification = "The registry exists only on Windows; the live Windows tests (DUDE_TEST_MSSQL_WINDOWS) read it.")]
    public static IClientAliasReader? ForThisMachine() => OperatingSystem.IsWindows() ? new RegistryClientAliasReader() : null;
}

/// <summary>The client aliases of the Windows registry, the 64-bit view first, then the 32-bit one.</summary>
[SupportedOSPlatform("windows")]
[ExcludeFromCodeCoverage(Justification = "The registry exists only on Windows; the live Windows tests (DUDE_TEST_MSSQL_WINDOWS) read it.")]
public sealed class RegistryClientAliasReader : IClientAliasReader
{
    public IReadOnlyList<KeyValuePair<string, string>> Read()
    {
        var found = new List<KeyValuePair<string, string>>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(ClientAliases.Key);
            if (key is null)
            {
                continue;
            }

            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is string value)
                {
                    found.Add(new(name, value));
                }
            }
        }

        return found;
    }
}
