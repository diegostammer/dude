using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Dude.Sdk.Connections;
using Shouldly;

namespace Dude.Testing;

/// <summary>
/// MySQL Enterprise Server (a local image built from a licensed bundle, never published: DUDE_TEST_MYSQL_ENTERPRISE_IMAGE,
/// by default dude-test-mysql-enterprise:26.10) with its LDAP and Kerberos authentication plugins, a keyring and the
/// binary log, on a Docker network with the test KDC (tests/Dude.Testing/Docker/kdc) and an OpenLDAP server
/// (tests/Dude.Testing/Docker/ldap). Without the image the fixture starts nothing and <see cref="Missing"/> says why.
/// </summary>
public sealed class EnterpriseServers : IAsyncLifetime
{
    public const string ImageVariable = "DUDE_TEST_MYSQL_ENTERPRISE_IMAGE";
    public const string RootPassword = "dude-test";
    public const string LdapUser = "dudeldap";
    public const string LdapPassword = "ldap-secret";
    public const string SaslUser = "dudesasl";
    public const string SaslPassword = "sasl-secret";
    /// <summary>The account of the native Kerberos sign-in: the principal's name, whose realm is the account's authentication string.</summary>
    public const string KerberosUser = "dude";
    public const string GssUser = "dudegss@DUDE.TEST";
    public const string KerberosPassword = "dude-kerberos";
    public const string ServicePrincipal = "mysql/localhost@DUDE.TEST";
    public const string LdapPrincipal = "ldap/ldap.dude.test";
    /// <summary>An application account the firewall tests put in profiles.</summary>
    public const string AppUser = "fwapp";
    public const string AppPassword = "fwapp-secret";

    public static string Image => Environment.GetEnvironmentVariable(ImageVariable) is { Length: > 0 } image ? image : "dude-test-mysql-enterprise:26.10";

    private INetwork? _network;
    private IContainer? _kdc;
    private IContainer? _ldap;
    private IContainer? _server;
    private IContainer? _plugins;

    /// <summary>Why the Enterprise tests cannot run (the image is not on this computer), or null when they can.</summary>
    public string? Missing { get; private set; }

    /// <summary>A folder shared with the KDC container at the same path (its kinit writes ticket caches here).</summary>
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "dude-myent", Guid.NewGuid().ToString("N"));

    public string Krb5Conf => Path.Combine(Folder, "krb5.conf");

    public string Kinit => Path.Combine(Folder, "kinit");

    public string Host => _server!.Hostname;

    public int Port => _server!.GetMappedPublicPort(3306);

    /// <summary>The server container's name (docker exec runs MySQL Enterprise Backup and the mysql client there).</summary>
    public string Container => _server!.Name.TrimStart('/');

    public ConnectionSettings Settings(string user, string? password, TlsMode tls = TlsMode.Disable) => new()
    {
        DriverId = "mysql",
        Host = Host,
        Port = Port,
        User = user,
        Password = password,
        Tls = new TlsSettings { Mode = tls },
    };

    public async ValueTask InitializeAsync()
    {
        if (!ImageExists(Image))
        {
            Missing = $"The MySQL Enterprise image {Image} is not on this computer: build it locally from a licensed MySQL Enterprise bundle " +
                $"(it is never published) and name it in {ImageVariable}.";
            return;
        }

        Directory.CreateDirectory(Folder);
        var docker = Path.Combine(RepoRoot, "tests", "Dude.Testing", "Docker");
        var kdcImage = new ImageFromDockerfileBuilder().WithDockerfileDirectory(Path.Combine(docker, "kdc")).WithName("dude-test-kdc:2").WithCleanUp(false).Build();
        var ldapImage = new ImageFromDockerfileBuilder().WithDockerfileDirectory(Path.Combine(docker, "ldap")).WithName("dude-test-ldap:1").WithCleanUp(false).Build();
        var baseId = Run("docker", "image", "inspect", "--format", "{{.Id}}", Image).Replace("sha256:", string.Empty, StringComparison.Ordinal)[..12];
        var serverImage = new ImageFromDockerfileBuilder().WithDockerfileDirectory(Path.Combine(docker, "myent")).WithBuildArgument("BASE", Image)
            .WithName($"dude-test-myent-sasl:{baseId}").WithCleanUp(false).Build();
        await kdcImage.CreateAsync();
        await ldapImage.CreateAsync();
        await serverImage.CreateAsync();

        var id = Guid.NewGuid().ToString("N")[..10];
        _network = new NetworkBuilder().WithName($"dude-test-net-{id}").Build();
        await _network.CreateAsync();
        _kdc = new ContainerBuilder(kdcImage)
            .WithName($"dude-test-kdc-{id}")
            .WithNetwork(_network)
            .WithNetworkAliases("kdc.dude.test")
            .WithPortBinding(88, true)
            .WithBindMount(Folder, Folder)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("commencing operation"))
            .Build();
        await _kdc.StartAsync();
        var mysqlKeytab = await _kdc.ReadFileAsync("/keytab/mysql.keytab");
        var ldapKeytab = await _kdc.ReadFileAsync("/keytab/ldap.keytab");

        _ldap = new ContainerBuilder(ldapImage)
            .WithName($"dude-test-ldap-{id}")
            .WithNetwork(_network)
            .WithNetworkAliases("ldap.dude.test")
            .WithResourceMapping(ldapKeytab, FilePath.Of("/keytab/ldap.keytab"))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("slapd starting"))
            .Build();
        await _ldap.StartAsync();

        await File.WriteAllTextAsync(Krb5Conf, $$"""
            [libdefaults]
              default_realm = DUDE.TEST
              dns_lookup_kdc = false
              dns_lookup_realm = false
              dns_canonicalize_hostname = false
              rdns = false
              udp_preference_limit = 1
            [realms]
              DUDE.TEST = {
                kdc = 127.0.0.1:{{_kdc.GetMappedPublicPort(88).ToString(CultureInfo.InvariantCulture)}}
              }
            """);
        await File.WriteAllTextAsync(Kinit, $"#!/bin/sh\nexec docker exec -i -e KRB5CCNAME -u {Run("id", "-u")}:{Run("id", "-g")} {_kdc.Name.TrimStart('/')} kinit \"$@\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Kinit, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _server = new ContainerBuilder(serverImage)
            .WithName($"dude-test-myent-{id}")
            .WithNetwork(_network)
            .WithEnvironment("MYSQL_ROOT_PASSWORD", RootPassword)
            .WithEnvironment("MYSQL_DATABASE", "shop")
            .WithPortBinding(3306, true)
            .WithResourceMapping(mysqlKeytab, FilePath.Of("/keytab/mysql.keytab"))
            .WithResourceMapping(Encoding.UTF8.GetBytes("[libdefaults]\n  default_realm = DUDE.TEST\n[realms]\n  DUDE.TEST = {\n    kdc = kdc.dude.test:88\n  }\n"), FilePath.Of("/etc/krb5.conf"))
            .WithResourceMapping(Encoding.UTF8.GetBytes("{\"components\": \"file://component_keyring_file\"}"), FilePath.Of("/usr/sbin/mysqld.my"))
            .WithResourceMapping(Encoding.UTF8.GetBytes("{\"path\": \"/var/run/mysqld/component_keyring_file\", \"read_only\": false}"),
                FilePath.Of("/usr/lib64/mysql/plugin/component_keyring_file.cnf"))
            .WithCommand("mysqld", "--skip-name-resolve", "--server-id=1", "--log-bin=binlog",
                "--plugin-load-add=authentication_ldap_simple.so", "--plugin-load-add=authentication_ldap_sasl.so", "--plugin-load-add=authentication_kerberos.so",
                "--authentication-ldap-simple-server-host=ldap.dude.test", "--authentication-ldap-sasl-server-host=ldap.dude.test",
                "--authentication-ldap-simple-bind-base-dn=ou=people,dc=dude,dc=test", "--authentication-ldap-sasl-bind-base-dn=ou=people,dc=dude,dc=test",
                "--authentication-ldap-simple-group-search-attr=", "--authentication-ldap-sasl-group-search-attr=",
                "--authentication-ldap-sasl-auth-method-name=SCRAM-SHA-256",
                "--authentication-kerberos-service-principal=" + ServicePrincipal, "--authentication-kerberos-service-key-tab=/keytab/mysql.keytab")
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(5))))
            .Build();
        await _server.StartAsync();

        // The image's set-up starts the server as root first, which leaves the keyring file to root: give it to mysql.
        await ExecAsync("chown", "mysql:mysql", "/var/run/mysqld/component_keyring_file");
        await SqlAsync("ALTER INSTANCE RELOAD KEYRING");
        await SqlAsync($"""
            CREATE USER {LdapUser}@'%' IDENTIFIED WITH authentication_ldap_simple BY 'uid={LdapUser},ou=people,dc=dude,dc=test';
            CREATE USER {SaslUser}@'%' IDENTIFIED WITH authentication_ldap_sasl BY 'uid={SaslUser},ou=people,dc=dude,dc=test';
            CREATE USER '{KerberosUser}'@'%' IDENTIFIED WITH authentication_kerberos BY 'DUDE.TEST';
            CREATE USER '{GssUser}'@'%' IDENTIFIED WITH authentication_ldap_sasl;
            GRANT SELECT ON *.* TO {LdapUser}@'%', {SaslUser}@'%', '{KerberosUser}'@'%', '{GssUser}'@'%';
            CREATE USER {AppUser}@'%' IDENTIFIED BY '{AppPassword}';
            GRANT SELECT ON shop.* TO {AppUser}@'%';
            CREATE TABLE shop.customers (id int PRIMARY KEY AUTO_INCREMENT, name varchar(40) NOT NULL);
            CREATE TABLE shop.orders (id int PRIMARY KEY AUTO_INCREMENT, customer_id int, total decimal(10,2) NOT NULL);
            INSERT INTO shop.customers (name) VALUES ('Ada'), ('Grace'), ('Linus');
            INSERT INTO shop.orders (customer_id, total) VALUES (1, 50), (2, 150), (3, 250);
            CREATE TABLE shop.notes (id int PRIMARY KEY, body text);
            CREATE TABLE shop.secrets (id int PRIMARY KEY, secret varchar(40)) ENCRYPTION = 'Y';
            INSERT INTO shop.secrets VALUES (1, 'kept in an encrypted tablespace');
            """);
    }

    /// <summary>
    /// A second, plain Enterprise server (started on first use) for the older plugins (audit log, firewall), which cannot
    /// be loaded next to the components of the main server; root with <see cref="RootPassword"/>, and <see cref="AppUser"/>.
    /// </summary>
    public async Task<(string Host, int Port)> PluginServerAsync()
    {
        if (_plugins is null)
        {
            _plugins = new ContainerBuilder(Image)
                .WithName($"dude-test-myent-plugins-{Guid.NewGuid().ToString("N")[..10]}")
                .WithEnvironment("MYSQL_ROOT_PASSWORD", RootPassword)
                .WithEnvironment("MYSQL_DATABASE", "shop")
                .WithPortBinding(3306, true)
                .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(5))))
                .Build();
            await _plugins.StartAsync();
            await using var connection = new MySqlConnector.MySqlConnection(
                $"Server={_plugins.Hostname};Port={_plugins.GetMappedPublicPort(3306)};User ID=root;Password={RootPassword};Pooling=false;SSL Mode=None;Allow Public Key Retrieval=true");
            await connection.OpenAsync();
            await using var command = new MySqlConnector.MySqlCommand(
                $"CREATE USER {AppUser}@'%' IDENTIFIED BY '{AppPassword}'; GRANT SELECT ON shop.* TO {AppUser}@'%'; CREATE TABLE shop.items (id int PRIMARY KEY)", connection);
            await command.ExecuteNonQueryAsync();
        }

        return (_plugins.Hostname, _plugins.GetMappedPublicPort(3306));
    }

    private static bool ImageExists(string image) => Run("docker", "image", "inspect", "--format", "{{.Id}}", image).Length > 0;

    private static string Run(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var text = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 ? text : string.Empty;
    }

    /// <summary>Gets a ticket for <paramref name="principal"/> into <paramref name="cache"/> with the KDC's kinit.</summary>
    public async Task TicketAsync(string principal, string cache)
    {
        var result = await _kdc!.ExecAsync(["sh", "-c", $"echo {KerberosPassword} | kinit -c FILE:{cache} {principal} && chmod 644 {cache}"]);
        result.ExitCode.ShouldBe(0, result.Stderr);
    }

    /// <summary>The root login on <paramref name="database"/>.</summary>
    public string ConnectionString(string database = "shop") =>
        $"Server={Host};Port={Port};User ID=root;Password={RootPassword};Database={database};Pooling=false;SSL Mode=None;Allow Public Key Retrieval=true;Allow User Variables=true";

    /// <summary>Runs statements as root.</summary>
    public async Task SqlAsync(string sql, string database = "shop")
    {
        await using var connection = new MySqlConnector.MySqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new MySqlConnector.MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>One value, read as root.</summary>
    public async Task<object?> ScalarAsync(string sql, string database = "shop")
    {
        await using var connection = new MySqlConnector.MySqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new MySqlConnector.MySqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    /// <summary>Runs a command in the server's container (as root) and returns its output; a failure throws with its errors.</summary>
    public async Task<string> ExecAsync(params string[] command)
    {
        var result = await _server!.ExecAsync(command);
        result.ExitCode.ShouldBe(0, $"{string.Join(' ', command)}: {result.Stderr}");
        return result.Stdout;
    }

    /// <summary>Runs a shell command in the server's container; its output, or nothing when it fails.</summary>
    public async Task<string> TryExecAsync(string command)
    {
        var result = await _server!.ExecAsync(["sh", "-c", command + " 2>/dev/null"]);
        return result.ExitCode == 0 ? result.Stdout : string.Empty;
    }

    /// <summary>Ready when root can log in over TCP (after the entrypoint set the password).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            try
            {
                await using var db = new MySqlConnector.MySqlConnection($"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;" +
                    $"Password={RootPassword};Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true");
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is MySqlConnector.MySqlException or SocketException or TimeoutException or InvalidOperationException or IOException)
            {
                await Task.Delay(500);
                return false;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var container in new[] { _plugins, _server, _ldap, _kdc })
        {
            if (container is not null)
            {
                await container.DisposeAsync();
            }
        }

        if (_network is not null)
        {
            await _network.DisposeAsync();
        }

        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }
    }

    private static string RepoRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Dude.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("Dude.slnx not found above the test binaries.");
        }
    }
}
