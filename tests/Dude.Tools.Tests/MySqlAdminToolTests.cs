using Dude.Tools.Admin;
using Shouldly;

namespace Dude.Tools.Tests;

public sealed class MySqlOptionsFileTests
{
    private const string Sample = "# options\n[client]\nport = 3306\n\n[mysqld]\ndatadir = /var/lib/mysql\nlog-bin\nmax_connections = 151 # default\nname = \"a # b\"\nquoted = 'x'\n; old\n!includedir /etc/mysql/conf.d/\n\n[mysqld]\nlog_bin = again\n";

    [Fact]
    public void Reads_groups_options_flags_comments_and_quotes()
    {
        var file = MySqlOptionsFile.Parse(Sample);
        file.Groups.ShouldBe(["client", "mysqld"]);
        file.Options.Count.ShouldBe(7);
        file.Get("client", "port").ShouldBe("3306");
        file.Get("MYSQLD", "max-connections").ShouldBe("151");
        file.Get("mysqld", "name").ShouldBe("a # b");
        file.Get("mysqld", "quoted").ShouldBe("x");
        file.Get("mysqld", "log-bin").ShouldBe("again"); // the last one wins
        file.Get("mysqld", "missing").ShouldBeNull();
        MySqlOptionsFile.Parse("[mysqld]\nskip-name-resolve").Get("mysqld", "skip_name_resolve").ShouldBe(string.Empty);
        MySqlOptionsFile.Parse(string.Empty).Groups.ShouldBeEmpty();
        MySqlOptionsFile.Parse("orphan = 1\n[]\n[mysqld]").Options.ShouldBeEmpty();
        MySqlOptionsFile.Parse("a\r\nb").ToString().ShouldBe("a\nb\n");
    }

    [Fact]
    public void Sets_in_place_adds_to_groups_and_removes()
    {
        var file = MySqlOptionsFile.Parse(Sample);
        file.Set("mysqld", "max_connections", "300");
        file.Set("mysqld", "log_bin", null); // both log-bin lines become one bare flag
        file.Set("client", "user", "dude");
        file.Set("mysqldump", "quick", null);
        file.Set("mysqld", "note", " padded ");
        file.Set("mysqld", "hash", "a#b");
        file.Set("mysqld", "already", "\"q;\"");
        file.Set("mysqld", "empty", string.Empty);
        var text = file.ToString();
        text.ShouldContain("max_connections = 300\n");
        text.ShouldContain("port = 3306\nuser = dude\n\n[mysqld]");
        text.ShouldContain("\n[mysqldump]\nquick\n");
        text.ShouldContain("note = \" padded \"");
        text.ShouldContain("hash = \"a#b\"");
        text.ShouldContain("already = \"q;\"");
        text.ShouldContain("empty = \n");
        text.Split('\n').Count(l => l.StartsWith("log", StringComparison.Ordinal)).ShouldBe(1);
        file.Get("mysqld", "log_bin").ShouldBe(string.Empty);
        file.Remove("mysqld", "datadir").ShouldBeTrue();
        file.Remove("mysqld", "datadir").ShouldBeFalse();
        file.Remove("absent", "x").ShouldBeFalse();
        file.ToString().ShouldStartWith("# options\n");

        var empty = MySqlOptionsFile.Parse(string.Empty);
        empty.Set("mysqld", "port", "3307");
        empty.ToString().ShouldBe("[mysqld]\nport = 3307\n");
        var tail = MySqlOptionsFile.Parse("[client]\n\n");
        tail.Set("client", "port", "1");
        tail.ToString().ShouldBe("[client]\nport = 1\n\n");
        var quoted = MySqlOptionsFile.Parse("[a]\nv = \"x \\\"y\\\" \\\\z\"");
        quoted.Get("a", "v").ShouldBe("x \"y\" \\z");
        Should.Throw<ArgumentNullException>(() => MySqlOptionsFile.Parse(null!));
        Should.Throw<ArgumentNullException>(() => MySqlOptionsFile.Normalize(null!));
        Should.Throw<ArgumentNullException>(() => file.Set(null!, "a", null));
        Should.Throw<ArgumentNullException>(() => file.Set("a", null!, null));
    }

    [Fact]
    public void The_catalogue_sorts_options_into_categories()
    {
        MySqlOptionsCatalog.CategoryOf("innodb-buffer-pool-size").ShouldBe(OptionCategory.InnoDb);
        MySqlOptionsCatalog.CategoryOf("custom").ShouldBe(OptionCategory.Other);
        MySqlOptionsCatalog.Options.Select(o => o.Category).Distinct().Count().ShouldBe(7);
        MySqlOptionsCatalog.Options.ShouldAllBe(o => o.Name == MySqlOptionsFile.Normalize(o.Name) && o.Description.Length > 0);
    }
}

public sealed class ServerControlTests
{
    [Fact]
    public void Commands_run_in_the_local_shell_or_over_ssh()
    {
        var local = ServerControlSettings.DefaultsFor(windows: false);
        ServerControl.Command(local, "echo hi", windows: false).ShouldBe(new Backup.ProcessPlan("/bin/sh", ["-c", "echo hi"]), new PlanComparer());
        var plan = ServerControl.Command(local, "net start MySQL", windows: true);
        plan.FileName.ShouldBe("cmd.exe");
        plan.Arguments.ShouldBe(["/c", "net start MySQL"]);

        var ssh = local with { Host = ControlHost.Ssh, SshHost = " db ", SshPort = 2222, SshUser = "admin", SshKey = "~/.ssh/key" };
        var remote = ServerControl.Command(ssh, "systemctl start mysql", windows: true);
        remote.FileName.ShouldBe("ssh");
        remote.Arguments.ShouldBe(["-o", "BatchMode=yes", "-p", "2222", "-i", "~/.ssh/key", "-o", "UserKnownHostsFile=~/.ssh/known_hosts", "admin@db", "systemctl start mysql"]);
        ServerControl.Command(ssh with { SshUser = "", SshKey = "", SshKnownHosts = " " }, "x", false).Arguments.ShouldBe(["-o", "BatchMode=yes", "-p", "2222", "db", "x"]);
        ServerControl.ReadRemote(ssh, "/etc/my cnf").Arguments[^1].ShouldBe("cat -- '/etc/my cnf'");
        var write = ServerControl.WriteRemote(ssh, "/it's", "[a]\n");
        write.Arguments[^1].ShouldBe("cat > '/it'\\''s'");
        write.Input.ShouldBe("[a]");
        Should.Throw<InvalidOperationException>(() => ServerControl.Command(ssh with { SshHost = " " }, "x", false));
        Should.Throw<ArgumentNullException>(() => ServerControl.Command(null!, "x", false));
        Should.Throw<ArgumentNullException>(() => ServerControl.Command(local, null!, false));
        Should.Throw<ArgumentNullException>(() => ServerControl.ShellQuote(null!));
        Should.Throw<ArgumentNullException>(() => ServerControl.ReadRemote(null!, "x"));
    }

    [Fact]
    [Feature("CONN-0238")]
    public void Ssh_checks_host_keys_against_the_chosen_known_hosts_file_and_may_accept_new_ones()
    {
        var ssh = ServerControlSettings.DefaultsFor(windows: false) with { Host = ControlHost.Ssh, SshHost = "db" };
        ssh.SshKnownHosts.ShouldBe(ServerControlSettings.DefaultKnownHosts);
        ServerControl.Command(ssh with { SshKnownHosts = "/keys/known hosts", SshAcceptNewHostKeys = true }, "x", false).Arguments.ShouldBe(
            ["-o", "BatchMode=yes", "-p", "22", "-o", "UserKnownHostsFile=\"/keys/known hosts\"", "-o", "StrictHostKeyChecking=accept-new", "db", "x"]);
        ServerControl.Command(ssh with { SshKnownHosts = "/keys/known_hosts" }, "x", false).Arguments.ShouldContain("UserKnownHostsFile=/keys/known_hosts");
    }

    [Fact]
    public void Settings_round_trip_and_fall_back_to_defaults()
    {
        var windows = ServerControlSettings.DefaultsFor(windows: true);
        windows.Start.ShouldContain("net start");
        windows.OptionsFile.ShouldEndWith("my.ini");
        var saved = windows with { Host = ControlHost.Ssh, SshHost = "h", SshPort = 2200, SshUser = "u", SshKey = "k", SshKnownHosts = "/kh", SshAcceptNewHostKeys = true };
        ServerControlSettings.FromDictionary(saved.ToDictionary(), ServerControlSettings.DefaultsFor(false)).ShouldBe(saved);
        windows.ToDictionary()["sshAcceptNew"].ShouldBe("false");
        var fallback = ServerControlSettings.FromDictionary(new Dictionary<string, string> { ["host"] = "Nowhere", ["sshPort"] = "x", ["sshAcceptNew"] = "maybe" }, windows);
        fallback.ShouldBe(windows);
        Should.Throw<ArgumentNullException>(() => ServerControlSettings.FromDictionary(null!, windows));
        Should.Throw<ArgumentNullException>(() => ServerControlSettings.FromDictionary(new Dictionary<string, string>(), null!));
    }

    private sealed class PlanComparer : IEqualityComparer<Backup.ProcessPlan>
    {
        public bool Equals(Backup.ProcessPlan? x, Backup.ProcessPlan? y) => x!.FileName == y!.FileName && x.Arguments.SequenceEqual(y.Arguments);

        public int GetHashCode(Backup.ProcessPlan obj) => obj.FileName.GetHashCode(StringComparison.Ordinal);
    }
}
