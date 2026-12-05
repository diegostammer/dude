using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server data sources made in the editor as a user makes them: a pasted JDBC URL or ADO.NET connection string, the
/// driver's own properties (application name, workstation, language, packet size, lock timeout, a statement after
/// connecting), the encryption modes, the connection test and its diagnosis, and a server reached through an SSH bastion.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDataSourceUiTests(SqlServerUi ms)
{
    private static async Task Test(User u, DataSourceEditorViewModel editor)
    {
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test");
    }

    private static async Task<object?> ReadAsync(User u, Harness h, string name, string sql)
    {
        u.Click(u.TreeRow(name));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.Write(h, console, sql);
        u.Click(u.Find<Button>(T("Console.RunScript")));
        await Until(() => !console.IsRunning && (console.Results.Count > 0 || console.Question is not null || console.Log.Any(l => l.Status != Dude.Core.History.RunStatus.Succeeded)), "the query: " + string.Join(" / ", console.Output));
        console.Question.ShouldBeNull(string.Join("\n", console.Output));
        return console.Results.Single().Rows.Single()[^1];
    }

    [AvaloniaFact]
    [Feature("CONN-0046", "CONN-0199", "CONN-0002", "CONN-0003", "CONN-0004")]
    public async Task A_pasted_url_the_driver_properties_and_encryption_reach_the_session()
    {
        var db = await ms.NewDatabaseAsync("src");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var editor = u.NewDataSource(h);
            u.Pick(T("DataSource.Driver"), "SQL Server");
            u.FillField(T("DataSource.Name"), "Pasted");

            // A JDBC URL fills the fields: encrypt with the certificate trusted is "require", the login timeout in seconds.
            u.FillField(T("DataSource.Url"), $"jdbc:sqlserver://{ms.Host}:{ms.Port};databaseName={db};user=sa;encrypt=true;trustServerCertificate=true;" +
                "loginTimeout=7;applicationName=nightly-report;workstationID=report-box;packetSize=4096;sendStringParametersAsUnicode=false");
            editor.Status.ShouldBe(T("DataSource.UrlRead"));
            u.TextOf(T("DataSource.Host")).ShouldBe(ms.Host);
            u.TextOf(T("DataSource.Port")).ShouldBe(ms.Port.ToString(CultureInfo.InvariantCulture));
            u.TextOf(T("DataSource.Database")).ShouldBe(db);
            u.TextOf(T("DataSource.User")).ShouldBe("sa");
            u.Tab("DataSource.TabTls");
            u.Find<ComboBox>(T("DataSource.Ssl")).SelectedItem.ShouldBe(TlsMode.Require);
            u.Tab("DataSource.TabOptions");
            u.TextOf(T("DataSource.ConnectTimeout")).ShouldBe("7");
            u.Tab("DataSource.TabGeneral");
            u.FillField(T("DataSource.Password"), SqlServerUi.SaPassword);

            // The driver's own properties: what the URL gave, and a language, lock timeout and a statement after connecting.
            u.Tab("DataSource.TabAdvanced");
            u.TextOf("application_name").ShouldBe("nightly-report");
            u.TextOf("workstation_id").ShouldBe("report-box");
            u.TextOf("packet_size").ShouldBe("4096");
            u.FillField("language", "British");
            u.FillField("lock_timeout", "2500");
            u.FillField("init_command", "SET DATEFIRST 3");
            h.Screenshot("mssql-data-source-properties");

            // The connection test names the server.
            await Test(u, editor);
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            editor.Diagnostics.ShouldNotBeNull().ShouldContain("SQL Server");
            u.Click(T("DataSource.Save"));

            // The session has them all, over TLS (the packet size the server reports counts the TLS overhead too).
            await u.ExpandSource(h, "Pasted");
            (await ReadAsync(u, h, "Pasted", """
                SELECT CONCAT(APP_NAME(), '|', HOST_NAME(), '|', @@LANGUAGE, '|', @@LOCK_TIMEOUT, '|', @@DATEFIRST, '|', DB_NAME(), '|',
                  (SELECT CONCAT(encrypt_option, '|', IIF(net_packet_size < 8000, 'small', 'default')) FROM sys.dm_exec_connections WHERE session_id = @@SPID))
                """)).ShouldBe($"nightly-report|report-box|British|2500|3|{db}|TRUE|small");
            await h.Services.Connections.DisconnectAllAsync();

            // An ADO.NET connection string fills the fields too; encryption off is "prefer".
            h.ViewModel.OpenDataSourceEditor(h.Services.DataSources.All.Single());
            editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
            u.Tab("DataSource.TabGeneral");
            u.FillField(T("DataSource.Url"), $"Server=tcp:{ms.Host},{ms.Port};Initial Catalog=shop;User ID=sa;Encrypt=False;Application Name=etl");
            editor.Status.ShouldBe(T("DataSource.UrlRead"));
            u.TextOf(T("DataSource.Database")).ShouldBe("shop");
            u.Tab("DataSource.TabTls");
            u.Find<ComboBox>(T("DataSource.Ssl")).SelectedItem.ShouldBe(TlsMode.Prefer);

            // A wrong password: the test says why.
            u.Tab("DataSource.TabGeneral");
            u.FillField(T("DataSource.Password"), "wrong");
            await Test(u, editor);
            editor.StatusIsError.ShouldBeTrue();
            editor.Status!.ShouldContain("Login failed");

            // Encryption strict (TDS 8.0) checks the certificate before anything else: the server's own is not trusted.
            u.FillField(T("DataSource.Password"), SqlServerUi.SaPassword);
            u.Tab("DataSource.TabAdvanced");
            u.Pick("encrypt", "strict");
            await Test(u, editor);
            editor.StatusIsError.ShouldBeTrue();
            editor.Status!.ShouldNotContain("Login failed");
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0027", "CONN-0068")]
    public async Task A_sql_server_behind_an_ssh_bastion_is_reached_through_the_tunnel()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Integration.Tests", "sshd"))
            .WithName("dude-test-sshd:2")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync(TestContext.Current.CancellationToken);
        await using var bastion = new ContainerBuilder(image)
            .WithName($"dude-test-ms-ssh-{Guid.NewGuid():N}"[..25])
            .WithPortBinding(22, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening"))
            .Build();
        await bastion.StartAsync(TestContext.Current.CancellationToken);

        using var h = new Harness();
        h.Services.TrustHostKey = (_, _) => true;
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "SQL Server");
        u.FillField(T("DataSource.Name"), "Behind");
        u.FillField(T("DataSource.Host"), ms.IpAddress);
        u.FillField(T("DataSource.Port"), "1433");
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "sa");
        u.FillField(T("DataSource.Password"), SqlServerUi.SaPassword);
        u.Tab("DataSource.TabSsh");
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), bastion.Hostname);
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.FillField(T("DataSource.SshPort"), bastion.GetMappedPublicPort(22).ToString(CultureInfo.InvariantCulture));
        u.FillField(T("Ssh.User"), "tunnel");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.Password));
        u.FillField(T("DataSource.SshSecret"), SshUi.SshPassword);
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        u.Click(T("DataSource.Save"));

        await u.ExpandSource(h, "Behind");
        Convert.ToInt32(await ReadAsync(u, h, "Behind", "SELECT 40 + 2"), CultureInfo.InvariantCulture).ShouldBe(42);
        var tunnel = h.Services.Connections.SshTunnels.ShouldHaveSingleItem();
        tunnel.Target.ShouldBe($"{ms.IpAddress}:1433");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
