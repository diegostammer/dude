using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Testcontainers.PostgreSql;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>A PostgreSQL server (its port not published) reachable through an SSH bastion published on the host.</summary>
public sealed class SshUi : IAsyncLifetime
{
    public const string SshPassword = "tunnel-pass";

    private readonly string _id = Guid.NewGuid().ToString("N")[..8];
    private PostgreSqlContainer _db = null!;
    private IContainer _bastion = null!;

    public string BastionHost => _bastion.Hostname;

    /// <summary>The database's address on Docker's default bridge, as the bastion reaches it.</summary>
    public string DbAddress => _db.IpAddress;

    public int BastionPort => _bastion.GetMappedPublicPort(22);

    public async ValueTask InitializeAsync()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Integration.Tests", "sshd"))
            .WithName("dude-test-sshd:2")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync();
        _db = new PostgreSqlBuilder("postgres:18-alpine")
            .WithName($"dude-test-uidb-{_id}")
            .WithDatabase("shop").WithUsername("dude").WithPassword(PostgresUi.Password)
            .Build();
        _bastion = new ContainerBuilder(image)
            .WithName($"dude-test-uissh-{_id}")
            .WithPortBinding(22, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening"))
            .Build();
        await Task.WhenAll(_db.StartAsync(), _bastion.StartAsync());
    }

    /// <summary>Lets the tunnel user sign in with a public key (an OpenSSH "authorized_keys" line).</summary>
    public async Task AuthorizeKeyAsync(string publicKey)
    {
        var result = await _bastion.ExecAsync(["sh", "-c", $"echo '{publicKey.Trim()}' >> /etc/ssh/authorized_keys"]);
        result.ExitCode.ShouldBe(0, result.Stderr);
    }

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(_db.DisposeAsync().AsTask(), _bastion.DisposeAsync().AsTask());
    }
}

[CollectionDefinition(Name)]
public sealed class SshUiCollection : ICollectionFixture<SshUi>
{
    public const string Name = "ssh-ui";
}

/// <summary>Connecting through a real SSH tunnel from the editor: the host key is asked for once and remembered.</summary>
[Collection(SshUiCollection.Name)]
public class SshHostKeyUiTests(SshUi ssh)
{
    [AvaloniaFact]
    [Feature("ADMN-0038", "CONN-0068", "CONN-0162", "CONN-0179", "CONN-0136")]
    public async Task An_accepted_host_key_is_remembered_and_can_be_forgotten()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "tunnelled");
        u.FillField(T("DataSource.Host"), ssh.DbAddress);
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "dude");
        u.FillField(T("DataSource.Password"), PostgresUi.Password);
        u.Tab("DataSource.TabSsh");
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), ssh.BastionHost);
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.FillField(T("DataSource.SshPort"), ssh.BastionPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.FillField(T("Ssh.User"), "tunnel");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.Password));
        u.FillField(T("DataSource.SshSecret"), SshUi.SshPassword);
        u.Click(T("DataSource.Save"));

        async Task Test(bool expectQuestion, bool trust)
        {
            u.Click(T("DataSource.Test"));
            if (expectQuestion)
            {
                await Until(() => h.ViewModel.Confirm.IsOpen, "the host key question");
                h.ViewModel.Confirm.Message.ShouldContain("SHA256:");
                h.Screenshot("70-ssh-host-key");
                u.Click(trust ? "ConfirmYes" : "ConfirmNo");
            }

            await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test", 120);
        }

        // First use: the key is shown, trusted, and saved on the data source.
        await Test(expectQuestion: true, trust: true);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        var fingerprint = h.Services.DataSources.All.Single().Ssh.Hops.Single().HostKeyFingerprint;
        fingerprint.ShouldNotBeNull().ShouldStartWith("SHA256:");
        u.Find<SelectableTextBlock>(fingerprint).ShouldNotBeNull("the editor shows the remembered key");

        // Next time nobody is asked.
        await Test(expectQuestion: false, trust: false);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        h.ViewModel.Confirm.IsOpen.ShouldBeFalse();

        // Forgotten, the key is asked for again; refused, the connection fails.
        u.Click(T("Ssh.ForgetKey"));
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().Ssh.Hops.Single().HostKeyFingerprint.ShouldBeNull();
        await Test(expectQuestion: true, trust: false);
        editor.StatusIsError.ShouldBeTrue();
        h.Services.DataSources.All.Single().Ssh.Hops.Single().HostKeyFingerprint.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("CONN-0137", "CONN-0203")]
    public async Task A_pinned_local_port_lets_other_tools_use_the_tunnel()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var localPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        using var h = new Harness();
        var u = new User(h);
        h.Services.TrustHostKey = (_, _) => true;
        u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "pinned");
        u.FillField(T("DataSource.Host"), ssh.DbAddress);
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "dude");
        u.FillField(T("DataSource.Password"), PostgresUi.Password);
        u.Tab("DataSource.TabSsh");
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), ssh.BastionHost);
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.FillField(T("DataSource.SshPort"), ssh.BastionPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.FillField(T("Ssh.User"), "tunnel");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.Password));
        u.FillField(T("DataSource.SshSecret"), SshUi.SshPassword);
        u.FillField(T("Ssh.LocalPort"), localPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.Click(T("DataSource.Save"));

        u.Click(u.TreeRow("pinned"));
        u.Click(u.Find<Avalonia.Controls.Button>(T("Explorer.Console")));
        (await u.RunInConsole(h, "SELECT 1;")).Results.Single().Rows.Single()[0].ShouldBe(1);
        h.Services.Connections.Open.Single(c => c.Source.Name == "pinned").Tunnels.Single().Port.ShouldBe(localPort);

        // While DUDE holds the tunnel, another client reaches the database on the pinned port.
        await using (var other = new Npgsql.NpgsqlConnection($"Host=127.0.0.1;Port={localPort};Database=shop;Username=dude;Password={PostgresUi.Password};Pooling=false;SSL Mode=Disable"))
        {
            await other.OpenAsync(TestContext.Current.CancellationToken);
        }

        await h.Services.Connections.DisconnectAllAsync();
    }
}
