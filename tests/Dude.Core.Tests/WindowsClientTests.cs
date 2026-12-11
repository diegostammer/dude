using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Sdk.Connections;

namespace Dude.Core.Tests;

/// <summary>
/// What DUDE reads from a Windows client: SQL Server's client aliases in the registry (merged with DUDE's own), the
/// Windows service of an instance (for WMI), and share paths of a server's folders.
/// </summary>
public sealed class WindowsClientTests
{
    private sealed class Registry(params (string Name, string Value)[] values) : IClientAliasReader
    {
        public IReadOnlyList<KeyValuePair<string, string>> Read() => [.. values.Select(v => new KeyValuePair<string, string>(v.Name, v.Value))];
    }

    [Fact]
    [Feature("CONN-0012")]
    public void Registry_values_become_sql_server_aliases_over_tcp_pipes_or_shared_memory()
    {
        var tcp = ClientAliases.Parse(" orders ", "DBMSSOCN, db1\\SALES , 1500").ShouldNotBeNull();
        (tcp.Name, tcp.Host, tcp.Port, tcp.DriverId, tcp.Protocol, tcp.Origin).ShouldBe(("orders", "db1\\SALES", (int?)1500, (string?)"sqlserver", (string?)null, (string?)ClientAliases.Registry));
        ClientAliases.Parse("dyn", "dbmssocn,db2").ShouldNotBeNull().Port.ShouldBeNull("no port: SQL Browser finds it");
        var pipe = ClientAliases.Parse("piped", @"DBNMPNTW,\\db3\pipe\sql\query").ShouldNotBeNull();
        (pipe.Host, pipe.Protocol).ShouldBe((@"\\db3\pipe\sql\query", (string?)ClientAliases.NamedPipes));
        ClientAliases.Parse("local", "DBMSLPCN,localhost").ShouldNotBeNull().Protocol.ShouldBe(ClientAliases.SharedMemory);
        foreach (var (name, value) in new[] { ("", "DBMSSOCN,h"), ("x", "DBMSSOCN"), ("x", "DBMSSOCN,"), ("x", "DBMSSOCN,h,port"), ("x", "DBMSSOCN,h,0"), ("x", "DBMSSOCN,h,70000"), ("x", "DBMSSOCN,h,1,2"), ("x", "DBNMPNTW,p,1"), ("x", "DBMSLPCN,h,1"), ("x", "DBMSRPCN,h") })
        {
            ClientAliases.Parse(name, value).ShouldBeNull($"{name} = {value}");
        }

        Should.Throw<ArgumentNullException>(() => ClientAliases.Parse(null!, "v"));
        Should.Throw<ArgumentNullException>(() => ClientAliases.Parse("n", null!));
    }

    [Fact]
    [Feature("CONN-0012")]
    public void The_registry_aliases_come_once_after_dudes_own_and_point_data_sources_at_their_server()
    {
        ClientAliases.Read(null).ShouldBeEmpty();
        var read = ClientAliases.Read(new Registry(("Orders", "DBMSSOCN,db1,1500"), ("bad", "nothing"), ("ORDERS", "DBMSSOCN,wow64,1"), ("pipe", @"DBNMPNTW,\\db3\pipe\sql\query"), ("mem", "DBMSLPCN,localhost"), ("pg", "DBMSSOCN,db4")));
        read.Select(a => a.Name).ShouldBe(["Orders", "pipe", "mem", "pg"]);
        read[0].Host.ShouldBe("db1", "the 64-bit view, read first, wins");

        var own = ServerAliases.Parse("sqlserver:pipe = mine,1\npostgresql:pg = pg-host").Aliases;
        var merged = ClientAliases.Merge(own, read);
        merged.Select(a => (a.Name, a.Origin)).ShouldBe([("pipe", (string?)null), ("pg", null), ("Orders", ClientAliases.Registry), ("mem", ClientAliases.Registry), ("pg", ClientAliases.Registry)]);
        ClientAliases.Merge([new ServerAlias { Name = "mem", Host = "any" }], read).Count(a => a.Name == "mem").ShouldBe(1, "an alias for every engine covers SQL Server too");
        Should.Throw<ArgumentNullException>(() => ClientAliases.Merge(null!, read));
        Should.Throw<ArgumentNullException>(() => ClientAliases.Merge(own, null!));

        var source = new DataSource { Name = "s", DriverId = "sqlserver", Host = "pipe", Port = 1433, Properties = { ["x"] = "1" } };
        ServerAliases.Apply(source, read).ShouldSatisfyAllConditions(
            s => s.Transport.ShouldBe(Transport.Socket),
            s => s.SocketPath.ShouldBe(@"\\db3\pipe\sql\query"));
        var shared = ServerAliases.Apply(source with { Host = "MEM" }, read);
        (shared.Host, shared.Port, shared.Properties[ClientAliases.SharedMemoryProperty], shared.Properties["x"]).ShouldBe(("localhost", (int?)1433, "true", "1"));
        source.Properties.ContainsKey(ClientAliases.SharedMemoryProperty).ShouldBeFalse("the data source itself stays as it is");
        ServerAliases.Apply(source with { Host = "orders" }, read).ShouldBe(source with { Host = "db1", Port = 1500 });
    }

    [Fact]
    [Feature("EXPL-0216")]
    public void An_instance_has_its_windows_service_on_the_computer_its_host_or_pipe_names()
    {
        SqlServerServices.ServiceName(null).ShouldBe("MSSQLSERVER");
        SqlServerServices.ServiceName(" ").ShouldBe("MSSQLSERVER");
        SqlServerServices.ServiceName("mssqlserver").ShouldBe("MSSQLSERVER");
        SqlServerServices.ServiceName(" SALES ").ShouldBe("MSSQL$SALES");
        foreach (var local in new[] { ".", "(local)", "", "LOCALHOST", @"localhost\SALES" })
        {
            SqlServerServices.Computer(local).ShouldBe(".", local);
        }

        SqlServerServices.Computer(@"db1\SALES").ShouldBe("db1");
        SqlServerServices.FromHost(@"db1\SALES", null).ShouldBe(("db1", (string?)"SALES"));
        SqlServerServices.FromHost("db1", "NIGHT").ShouldBe(("db1", (string?)"NIGHT"));
        SqlServerServices.FromHost("db1", null).ShouldBe(("db1", (string?)null));
        SqlServerServices.FromPipe(@"\\.\pipe\sql\query").ShouldBe((".", (string?)null));
        SqlServerServices.FromPipe(@"\\db2\pipe\MSSQL$NIGHT\sql\query").ShouldBe(("db2", (string?)"NIGHT"));
        SqlServerServices.FromPipe(@"\\db2\pipe\custom").ShouldBe(("db2", (string?)null));
        SqlServerServices.Query("MSSQL$O'Brien\\x").ShouldBe(@"SELECT Name, State, StartMode FROM Win32_Service WHERE Name = 'MSSQL$O\'Brien\\x'");
        SqlServerServices.Scope("db1").ShouldBe(@"\\db1\root\cimv2");
        new ServiceStatus("MSSQL$SALES", "Running", "Auto").ShouldBe(new ServiceStatus("MSSQL$SALES", "Running", "Auto"));
        Should.Throw<ArgumentNullException>(() => SqlServerServices.Computer(null!));
        Should.Throw<ArgumentNullException>(() => SqlServerServices.FromPipe(null!));
        Should.Throw<ArgumentNullException>(() => SqlServerServices.FromHost(null!, null));
        Should.Throw<ArgumentNullException>(() => SqlServerServices.Query(null!));
    }

    [Fact]
    [Feature("EXPL-0217")]
    public void A_servers_folder_is_reached_through_its_administrative_share()
    {
        SharePaths.IsUnc(@"\\winbox\logs").ShouldBeTrue();
        SharePaths.IsUnc(@"\\?\C:\logs").ShouldBeFalse();
        SharePaths.IsUnc(@"\\.\pipe\x").ShouldBeFalse();
        SharePaths.IsUnc("/var/opt/mssql/log").ShouldBeFalse();
        SharePaths.IsUnc(null!).ShouldBeFalse();
        SharePaths.FolderOn("winbox", @"C:\Program Files\Microsoft SQL Server\MSSQL16.MSSQLSERVER\MSSQL\Log\ERRORLOG").ShouldBe(@"\\winbox\C$\Program Files\Microsoft SQL Server\MSSQL16.MSSQLSERVER\MSSQL\Log");
        SharePaths.FolderOn("winbox", @"d:\logs\ERRORLOG").ShouldBe(@"\\winbox\D$\logs");
        SharePaths.FolderOn("localhost", @"C:\logs\ERRORLOG").ShouldBe(@"C:\logs", "this computer reads its own drive");
        SharePaths.FolderOn(".", @"C:\logs\ERRORLOG").ShouldBe(@"C:\logs");
        SharePaths.FolderOn("db1", "/var/opt/mssql/log/errorlog").ShouldBe("/var/opt/mssql/log", "a Linux server's own folder");
        SharePaths.FolderOn("db1", "errorlog").ShouldBe("errorlog");
        SharePaths.FolderOn("db1", @"1:\x\y").ShouldBe(@"1:\x");
        Should.Throw<ArgumentNullException>(() => SharePaths.FolderOn(null!, "f"));
        Should.Throw<ArgumentNullException>(() => SharePaths.FolderOn("c", null!));

        var folder = Directory.CreateTempSubdirectory("dude-logs").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "ERRORLOG.1"), "x");
            File.WriteAllText(Path.Combine(folder, "errorlog"), "x");
            File.WriteAllText(Path.Combine(folder, "other"), "x");
            new HostFileSystem().Files(folder, "errorlog*").Select(Path.GetFileName).ShouldBe(["errorlog", "ERRORLOG.1"]);
            new HostFileSystem().Files(Path.Combine(folder, "none"), "*").ShouldBeEmpty();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
