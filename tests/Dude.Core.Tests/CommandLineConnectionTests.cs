using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

public class CommandLineConnectionTests
{
    private sealed class UrlDriver : IDriver
    {
        public DriverInfo Info { get; } = new() { Id = "postgresql", Name = "PostgreSQL", UrlSchemes = ["postgresql"] };

        public SqlDialect Dialect { get; } = new() { Name = "pg" };

        public ConnectionSettings ParseUrl(string url) => new()
        {
            DriverId = "postgresql",
            Host = "url-host",
            Port = 6000,
            Database = "urldb",
            User = "urluser",
            Password = "urlpw",
            Tls = new TlsSettings { Mode = TlsMode.Require },
            Properties = new Dictionary<string, string> { ["application_name"] = "x" },
        };

        public string BuildUrl(ConnectionSettings settings) => "postgresql://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static readonly DriverRegistry Drivers = new DriverRegistry().Register(new UrlDriver());

    private static CommandLineOptions Parse(params string[] args)
    {
        var result = CommandLineParser.Parse(args);
        result.Errors.ShouldBeEmpty();
        return result.Options;
    }

    [Fact]
    [Feature("PLAT-0025", "PLAT-0040")]
    public void Switches_control_a_running_instance_and_override_connections()
    {
        var options = Parse("--connect", "host=h", "--data-source", "Shop", "--host", "db", "--port", "5433", "--user", "ann", "--password", "pw", "--database", "sales",
            "--socket", "/run/pg", "--ssl", "require", "--ssh", "me@bastion:2222", "--ssh-key", "~/.ssh/id", "--console", "--close-tabs", "--disconnect-all", "--quit",
            "--focus", "dude://focus", "file:///tmp/a%20b.sql", "plain.sql");
        (options.Connect, options.DataSource, options.Host, options.Port, options.User, options.Password, options.Database).ShouldBe(("host=h", "Shop", "db", 5433, "ann", "pw", "sales"));
        (options.Socket, options.Ssl, options.Ssh, options.SshKey).ShouldBe(("/run/pg", "require", "me@bastion:2222", "~/.ssh/id"));
        (options.OpenConsole, options.CloseTabs, options.DisconnectAll, options.Quit, options.Focus).ShouldBe((true, true, true, true, true));
        options.Urls.ShouldBe(["dude://focus"]);
        options.Files.ShouldBe(["/tmp/a b.sql", "plain.sql"]);
        options.HasActions.ShouldBeTrue();
        new CommandLineOptions().HasActions.ShouldBeFalse();
        Parse("--close-tabs").HasActions.ShouldBeTrue();
        Parse("--disconnect-all").HasActions.ShouldBeTrue();
        Parse("--quit").HasActions.ShouldBeTrue();
        Parse("--focus").HasActions.ShouldBeTrue();
        Parse("--host", "h").HasActions.ShouldBeTrue();
        Parse("--data-source", "x").HasActions.ShouldBeTrue();
        Parse("dude://x").HasActions.ShouldBeTrue();
        Parse("a.sql").HasActions.ShouldBeTrue();
        CommandLineParser.Parse(["--port", "99999"]).Errors.ShouldBe(["Invalid port '99999'."]);
        CommandLineParser.Parse(["--port"]).Errors.ShouldHaveSingleItem();
        CommandLineOptions.HelpText.ShouldContain("--disconnect-all");
    }

    [Fact]
    [Feature("PLAT-0026")]
    public void Ad_hoc_connections_come_from_a_pipe_separated_definition()
    {
        var connection = CommandLineConnections.Resolve(
            Parse("--connect", "host=db.local|port=5433|database=shop|user=dude|password=secret|name=Shop CLI|folder=Work|save=true|console=yes|ssl=disable|prop.search_path=app, public"),
            [], Drivers).ShouldNotBeNull();
        var source = connection.Source;
        (source.Name, source.Host, source.Port, source.Database, source.User, source.Folder).ShouldBe(("Shop CLI", "db.local", 5433, "shop", "dude", "Work"));
        source.Tls.Mode.ShouldBe(TlsMode.Disable);
        source.Properties["search_path"].ShouldBe("app, public");
        (connection.Password, connection.IsNew, connection.Save, connection.OpenConsole).ShouldBe(("secret", true, true, true));

        var url = CommandLineConnections.Resolve(Parse("--connect", "url=postgresql://u@h/db|db=other|socket=/run/pg", "--password", "cli"), [], Drivers).ShouldNotBeNull();
        (url.Source.Host, url.Source.Port, url.Source.Database, url.Source.User, url.Source.Name).ShouldBe(("url-host", 6000, "other", "urluser", "/run/pg/other"));
        (url.Source.Transport, url.Source.SocketPath, url.Source.Tls.Mode, url.Password, url.Save, url.OpenConsole).ShouldBe((Transport.Socket, "/run/pg", TlsMode.Require, "cli", false, false));
        url.Source.Properties["application_name"].ShouldBe("x");
        CommandLineConnections.Resolve(Parse("--connect", "url=postgresql://h"), [], Drivers)!.Password.ShouldBe("urlpw");
        CommandLineConnections.Resolve(Parse("--connect", "url=mystery://h|driver=postgresql"), [], Drivers)!.Source.Host.ShouldBe("url-host");
        CommandLineConnections.Resolve(Parse("--connect", "host=h|database=d"), [], Drivers)!.Source.Name.ShouldBe("h/d");

        Should.Throw<FormatException>(() => CommandLineConnections.ParseSpec("host"));
        Should.Throw<ArgumentException>(() => CommandLineConnections.Resolve(Parse("--connect", "port=0"), [], Drivers));
        Should.Throw<ArgumentException>(() => CommandLineConnections.Resolve(Parse("--connect", "ssl=sometimes"), [], Drivers));
        CommandLineConnections.ParseSpec(" a = b=c | | x=1").ShouldBe(new Dictionary<string, string> { ["a"] = "b=c", ["x"] = "1" });
    }

    [Fact]
    [Feature("PLAT-0040")]
    public void Saved_data_sources_are_chosen_by_name_and_switches_override_them()
    {
        var shop = new DataSource { Name = "Shop", Host = "db", Port = 5432, Database = "shop", User = "dude" };
        CommandLineConnections.Resolve(Parse("--data-source", "shop", "--console"), [shop], Drivers).ShouldBe(new CommandLineConnection(shop, null, false, false, true));
        CommandLineConnections.Resolve(Parse("--data-source", shop.Id.ToString("N")), [shop], Drivers)!.Source.ShouldBe(shop);
        CommandLineConnections.Resolve(Parse("--data-source", shop.Id.ToString()), [shop], Drivers)!.Source.ShouldBe(shop);

        var changed = CommandLineConnections.Resolve(Parse("--data-source", "Shop", "--host", "replica", "--port", "6543", "--user", "ro", "--database", "archive",
            "--ssl", "verify-full", "--ssh", "jump", "--password", "pw"), [shop], Drivers).ShouldNotBeNull();
        changed.IsNew.ShouldBeTrue();
        changed.Source.Id.ShouldNotBe(shop.Id);
        (changed.Source.Name, changed.Source.Host, changed.Source.Port, changed.Source.User, changed.Source.Database).ShouldBe(("Shop (command line)", "replica", 6543, "ro", "archive"));
        changed.Source.Tls.Mode.ShouldBe(TlsMode.VerifyFull);
        var hop = changed.Source.Ssh.Hops.ShouldHaveSingleItem();
        (changed.Source.Ssh.Enabled, hop.Host, hop.Port, hop.User, hop.Auth).ShouldBe((true, "jump", 22, (string?)null, SshAuth.Agent));
        changed.Password.ShouldBe("pw");

        var keyed = CommandLineConnections.Resolve(Parse("--host", "h", "--ssh", "me@bastion:2200", "--ssh-key", "/k"), [], Drivers)!;
        (keyed.Source.Ssh.Hops[0].User, keyed.Source.Ssh.Hops[0].Host, keyed.Source.Ssh.Hops[0].Port, keyed.Source.Ssh.Hops[0].KeyFile, keyed.Source.Ssh.Hops[0].Auth)
            .ShouldBe(("me", "bastion", 2200, "/k", SshAuth.KeyFile));
        keyed.Source.Name.ShouldBe("h/");
        var socket = CommandLineConnections.Resolve(Parse("--socket", "/run/pg", "--database", "d"), [], Drivers)!;
        (socket.Source.Transport, socket.Source.Name).ShouldBe((Transport.Socket, "/run/pg/d"));

        CommandLineConnections.Resolve(new CommandLineOptions(), [shop], Drivers).ShouldBeNull();
        Should.Throw<ArgumentException>(() => CommandLineConnections.Resolve(Parse("--data-source", "Nope"), [shop], Drivers)).Message.ShouldContain("Nope");
        Should.Throw<ArgumentNullException>(() => CommandLineConnections.Resolve(null!, [], Drivers));
        Should.Throw<ArgumentNullException>(() => CommandLineConnections.Resolve(new CommandLineOptions(), null!, Drivers));
        Should.Throw<ArgumentNullException>(() => CommandLineConnections.Resolve(new CommandLineOptions(), [], null!));
        Should.Throw<ArgumentNullException>(() => CommandLineConnections.ParseSpec(null!));
        Should.Throw<ArgumentNullException>(() => CommandLineConnections.ParseTls(null!));
        CommandLineConnections.ParseTls(" Allow ").ShouldBe(TlsMode.Allow);
        CommandLineConnections.ParseTls("prefer").ShouldBe(TlsMode.Prefer);
        CommandLineConnections.ParseTls("verify-ca").ShouldBe(TlsMode.VerifyCa);
        CommandLineConnections.ParseTls("require").ShouldBe(TlsMode.Require);
        CommandLineParser.Parse(["--port", "0"]).Errors.ShouldBe(["Invalid port '0'."]);
        CommandLineParser.Parse(["--port", "abc"]).Errors.ShouldBe(["Invalid port 'abc'."]);
        var flags = CommandLineConnections.Resolve(Parse("--connect", "host=h|save=1|console=no", "--console"), [], Drivers)!;
        (flags.Save, flags.OpenConsole).ShouldBe((true, true));
        CommandLineConnections.Resolve(Parse("--connect", "host=h|save=no"), [], Drivers)!.Save.ShouldBeFalse();
    }

    [Fact]
    [Feature("PLAT-0023")]
    public void Dude_links_connect_open_files_and_focus()
    {
        var errors = new List<string>();
        var options = CommandLineConnections.ApplyUrls(Parse("dude://connect?host=db&database=shop%20two&name=A+B", "dude://open?path=%2Ftmp%2Fa.sql", "dude://focus",
            "dude://open", "dude://launch", "dude:not a link", "dude://connect?flag"), errors);
        options.Urls.ShouldBeEmpty();
        options.Connect.ShouldBe("flag=");
        options.Files.ShouldBe(["/tmp/a.sql"]);
        options.Focus.ShouldBeTrue();
        errors.ShouldBe(["Unknown DUDE link: dude://open", "Unknown DUDE link: dude://launch", "Unknown DUDE link: dude:not a link"]);
        var connect = CommandLineConnections.ApplyUrls(Parse("dude://connect?host=db&database=shop%20two&name=A+B"), errors).Connect.ShouldNotBeNull();
        CommandLineConnections.ParseSpec(connect).ShouldBe(new Dictionary<string, string> { ["host"] = "db", ["database"] = "shop two", ["name"] = "A B" });
        CommandLineConnections.ApplyUrls(new CommandLineOptions { Urls = ["http://example.com"] }, errors).Focus.ShouldBeFalse();
        errors[^1].ShouldBe("Not a DUDE link: http://example.com");
        CommandLineConnections.ApplyUrls(new CommandLineOptions { Urls = ["dude://["] }, errors).Urls.ShouldBeEmpty();
        errors[^1].ShouldBe("Not a DUDE link: dude://[");
        Should.Throw<ArgumentNullException>(() => CommandLineConnections.ApplyUrls(null!, errors));
        Should.Throw<ArgumentNullException>(() => CommandLineConnections.ApplyUrls(new CommandLineOptions(), null!));
    }
}
