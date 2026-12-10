using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using Dude.App.ViewModels;
using Dude.Core.Cli;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Reaching a MySQL or MariaDB server, as a user does it: tiles on the welcome page, the data sources manager with a test
/// before saving, keep-alive with reconnect and idle disconnect, the command line, an SSH tunnel with its host key, and
/// a master password that guards the saved password.
/// </summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlConnectivityUiTests(MySqlUi my)
{
    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private static async Task<QueryConsoleViewModel> Run(Harness h, User u, QueryConsoleViewModel console, string sql)
    {
        var before = console.Output.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Output.Count > before, "the statement to run");
        return console;
    }

    [AvaloniaFact]
    [Feature("CONN-0222", "CONN-0223")]
    public async Task The_welcome_page_shows_data_sources_as_tiles_grouped_by_folder_or_name_prefix_and_opens_one()
    {
        using var h = new Harness();
        var u = new User(h);
        var shop = my.Add(h, "Shop team/My shop");
        h.Services.DataSources.Save(new DataSource { Name = "Reporting", DriverId = "mysql", Host = "reports.internal", Port = 3306, User = "reader", Folder = "Analytics" });
        h.Services.DataSources.Save(new DataSource { Name = "Scratch", DriverId = "mysql", Host = "localhost", User = "me" });
        u.RunCommand("Cmd.ShowWelcome");
        var welcome = h.ViewModel.Factory.Welcome;
        welcome.ConnectionGroups.Select(g => g.Title).ShouldBe([string.Empty, "Analytics", "Shop team"]);
        u.Find<TextBlock>("Analytics").ShouldNotBeNull();
        u.Find<Button>("Analytics/Reporting").ShouldNotBeNull();
        u.Find<TextBlock>("reader@reports.internal:3306").ShouldNotBeNull();
        welcome.ConnectionGroups[2].Tiles.Single().Title.ShouldBe("My shop", "the group prefix is not repeated on the tile");
        h.Screenshot("mysql-welcome-tiles");

        // A filter by address, then by group; the tile opens a console on its data source.
        u.TypeInto(u.Find<TextBox>(T("Welcome.FilterConnections")), "reader");
        welcome.ConnectionGroups.ShouldHaveSingleItem().Title.ShouldBe("Analytics");
        u.TryFind<Button>("Shop team/My shop").ShouldBeNull();
        u.Fill(T("Welcome.FilterConnections"), "shop team");
        u.Click(u.Find<Button>("Shop team/My shop"));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Source.Id.ShouldBe(shop.Id);
        await Run(h, u, console, "SELECT DATABASE()");
        Text(console.Results.Single().Rows.Single()[0]).ShouldBe("shop");

        // A new data source shows as soon as it is saved.
        h.Services.DataSources.Save(new DataSource { Name = "Shop team/Staging", DriverId = "mysql", Host = "staging" });
        welcome.ConnectionGroups.Single(g => g.Title == "Shop team").Tiles.Select(t => t.Title).ShouldBe(["My shop", "Staging"]);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0120", "CONN-0224")]
    public async Task A_connection_is_tested_before_it_is_saved_in_the_data_sources_manager()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = my.Add(h);
        u.RunCommand("Cmd.DataSourcesManager");
        var manager = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourcesManagerViewModel>();
        u.ClickRow(u.Find<ListBox>(T("Manager.DataSources")), "My shop");
        var editor = manager.Detail.ShouldBeOfType<DataSourceEditorViewModel>();

        async Task Test()
        {
            u.Click(T("DataSource.Test"));
            await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test");
        }

        // A wrong password fails the test and is not saved; the right one passes and shows the server.
        u.FillField(T("DataSource.Password"), "not-the-password");
        await Test();
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldContain("denied", Case.Insensitive);
        u.FillField(T("DataSource.Password"), MySqlUi.Password);
        await Test();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Diagnostics.ShouldNotBeNull().ShouldContain(my.IsMariaDb ? "MariaDB" : "MySQL");
        h.Screenshot("mysql-test-connection");

        // Saved under a new name, the manager lists it so.
        u.FillField(T("DataSource.Name"), "My shop (tested)");
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.Find(source.Id)!.Name.ShouldBe("My shop (tested)");
        u.ClickRow(u.Find<ListBox>(T("Manager.DataSources")), "My shop (tested)");
        manager.Detail.ShouldBeOfType<DataSourceEditorViewModel>().DataSourceId.ShouldBe(source.Id);
    }

    [AvaloniaFact]
    [Feature("CONN-0059", "CONN-0206")]
    public async Task A_dropped_session_is_found_by_the_keep_alive_reconnected_on_use_and_an_idle_one_disconnected()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = my.Add(h);
        u.RunCommand("Cmd.DataSourcesManager");
        u.ClickRow(u.Find<ListBox>(T("Manager.DataSources")), "My shop");
        u.Tab("DataSource.TabOptions");
        u.FillField(T("DataSource.KeepAlive"), "1");
        u.FillField(T("DataSource.IdleDisconnect"), "15");
        u.Click(T("DataSource.Save"));
        (h.Services.DataSources.Find(source.Id)!.KeepAliveSeconds, h.Services.DataSources.Find(source.Id)!.IdleDisconnectMinutes).ShouldBe((1, 15));

        var console = h.ViewModel.OpenConsole(h.Services.DataSources.Find(source.Id)!);
        await Run(h, u, console, "SELECT CONNECTION_ID()");
        var first = Text(console.Results.Single().Rows.Single()[0]);

        // The server drops the session: the keep-alive notices and says so.
        await my.ExecuteAsync($"KILL {first}");
        var start = DateTimeOffset.UtcNow;
        var offset = TimeSpan.FromMinutes(1);
        var monitor = h.Services.Monitor;
        monitor.Clock = () => start + offset;
        monitor.Interval = TimeSpan.FromMilliseconds(100);
        monitor.Start();
        try
        {
            bool Toast(string key) => h.ViewModel.Toasts.Any(t => t.Title == "My shop" && t.Message == T(key));
            await Until(() => Toast("Monitor.Lost"), "the lost connection to be reported");

            // The next statement connects again by itself.
            await Run(h, u, console, "SELECT CONNECTION_ID()");
            var second = Text(console.Results.Single().Rows.Single()[0]);
            second.ShouldNotBe(first);

            // Idle longer than the data source allows: disconnected.
            offset = TimeSpan.FromMinutes(16);
            await Until(() => Toast("Monitor.IdleDisconnect"), "the idle disconnect");
            h.Services.Connections.Open.ShouldNotContain(c => c.Source.Id == source.Id);
        }
        finally
        {
            monitor.Stop();
            await h.Services.Connections.DisconnectAllAsync();
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0243")]
    public async Task The_command_line_opens_a_console_on_a_mysql_server()
    {
        using var h = new Harness();
        var u = new User(h);
        var spec = $"driver=mysql|host={my.Host}|port={my.Port}|database=shop|user=root|password={MySqlUi.Password}|ssl=disable|prop.allow_public_key_retrieval=true|name=CLI shop|console=true";
        h.ViewModel.AttachCommandLine(CommandLineParser.Parse(["--connect", spec]).Options, null);
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel, "the console");
        var console = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
        console.Source.Name.ShouldBe("CLI shop");
        console.Source.DriverId.ShouldBe("mysql");
        console.Source.PasswordStorage.ShouldBe(PasswordStorage.UntilRestart, "a command-line password is not saved");
        await Run(h, u, console, "SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = 'shop'");
        Text(console.Results.Single().Rows.Single()[0]).ShouldBe("1");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0226", "CONN-0227", "CONN-0228")]
    public async Task A_mysql_server_behind_a_bastion_is_reached_through_an_ssh_tunnel_after_its_host_key_is_trusted()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Integration.Tests", "sshd"))
            .WithName("dude-test-sshd:2")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync(TestContext.Current.CancellationToken);
        await using var bastion = new ContainerBuilder(image)
            .WithName($"dude-test-myssh-{Guid.NewGuid():N}"[..24])
            .WithPortBinding(22, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening"))
            .Build();
        await bastion.StartAsync(TestContext.Current.CancellationToken);

        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "MySQL");
        u.FillField(T("DataSource.Name"), "Behind the bastion");
        u.FillField(T("DataSource.Host"), my.IpAddress); // only the bastion reaches this address
        u.FillField(T("DataSource.Port"), "3306");
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "root");
        u.FillField(T("DataSource.Password"), MySqlUi.Password);
        u.Tab("DataSource.TabSsh");
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), bastion.Hostname);
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.FillField(T("DataSource.SshPort"), bastion.GetMappedPublicPort(22).ToString(CultureInfo.InvariantCulture));
        u.FillField(T("Ssh.User"), "tunnel");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.Password));
        u.FillField(T("DataSource.SshSecret"), SshUi.SshPassword);

        // The tunnel's own preferences: keep-alive and connect timeout.
        u.FillField(T("Ssh.KeepAlive"), "10");
        u.FillField(T("Ssh.Timeout"), "20");
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.All.Single();
        (saved.Ssh.KeepAliveSeconds, saved.Ssh.TimeoutSeconds).ShouldBe((10, 20));

        async Task Test(bool trust)
        {
            u.Click(T("DataSource.Test"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the host key question");
            h.ViewModel.Confirm.Message.ShouldContain("SHA256:");
            u.Click(trust ? "ConfirmYes" : "ConfirmNo");
            await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test", 120);
        }

        // A key that is not trusted stops the connection; a trusted one is kept and the server answers through the tunnel.
        await Test(trust: false);
        editor.StatusIsError.ShouldBeTrue();
        await Test(trust: true);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Diagnostics.ShouldNotBeNull().ShouldContain(my.IsMariaDb ? "MariaDB" : "MySQL");
        h.Services.DataSources.All.Single().Ssh.Hops.Single().HostKeyFingerprint.ShouldNotBeNull().ShouldStartWith("SHA256:");
        h.Screenshot("mysql-ssh-tunnel");

        var node = await u.ExpandSource(h, "Behind the bastion");
        node.Server!.Product.ShouldBe(my.IsMariaDb ? "MariaDB" : "MySQL");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0189")]
    public async Task A_master_password_guards_the_saved_mysql_password_across_restarts()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        void NoKeychain(Services.AppServices s) => s.Vault.Protectors = TestKeychain.Protectors(s.Paths, keychain: false);
        try
        {
            using (var h = new Harness(NoKeychain, root: root))
            {
                var u = new User(h);
                u.NewDataSource(h);
                u.Pick(T("DataSource.Driver"), "MySQL");
                u.FillField(T("DataSource.Name"), "Guarded shop");
                u.FillField(T("DataSource.Host"), my.Host);
                u.FillField(T("DataSource.Port"), my.Port.ToString(CultureInfo.InvariantCulture));
                u.FillField(T("DataSource.Database"), "shop");
                u.FillField(T("DataSource.User"), "root");
                u.FillField(T("DataSource.Password"), MySqlUi.Password);
                u.Click(T("DataSource.Save"));
                h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Choose"));
                u.AnswerPrompt("master-my");
                u.AnswerPrompt("master-my");
                h.Services.Vault.State.ShouldBe(Services.VaultState.Open);
            }

            using (var h = new Harness(NoKeychain, root: root))
            {
                var u = new User(h);
                Harness.Pump();
                h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Enter"));
                u.AnswerPrompt("master-my");
                var node = await u.ExpandSource(h, "Guarded shop");
                node.Server!.Product.ShouldBe(my.IsMariaDb ? "MariaDB" : "MySQL");
                await h.Services.Connections.DisconnectAllAsync();

                // Locked, the password is not there to connect with.
                u.RunCommand("Cmd.LockVault");
                h.Services.Secrets.Get(h.Services.DataSources.All.Single().SecretKey).ShouldBeNull();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
