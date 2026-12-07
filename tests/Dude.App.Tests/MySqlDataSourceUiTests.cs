using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Images;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Connections.Cloud;
using Dude.Sdk.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlDataSourceUiTests(MySqlServerUi my) : MySqlDataSourceUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbDataSourceUiTests(MySqlServerUi my) : MySqlDataSourceUiTestsBase(my, mariaDb: true);

/// <summary>
/// MySQL and MariaDB data sources made in the editor as a user makes them: a pasted URL, the driver's own properties
/// (SQL mode, time zone, compression, a statement after connecting), TLS, the connection test and its diagnosis, an RDS
/// IAM token as the password, and a connection through an SSH bastion.
/// </summary>
public abstract class MySqlDataSourceUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private static readonly DateTimeOffset Moment = new(2026, 11, 20, 10, 30, 0, TimeSpan.Zero);

    private static async Task Test(User u, DataSourceEditorViewModel editor)
    {
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test");
    }

    private async Task<object?> ReadAsync(User u, Harness h, string name, string sql)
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
    [Feature("CONN-0020", "CONN-0046", "CONN-0199", "CONN-0215")]
    public async Task A_pasted_url_driver_properties_and_tls_reach_the_session()
    {
        var db = await My.NewDatabaseAsync("src");
        var tls = await My.HasTlsAsync();
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var editor = u.NewDataSource(h);
            u.Pick(T("DataSource.Driver"), "MySQL");
            u.FillField(T("DataSource.Name"), "Pasted");

            // A JDBC URL fills the fields (its timeout in milliseconds); a mariadb:// one too.
            var scheme = MariaDb ? "jdbc:mariadb" : "jdbc:mysql";
            u.FillField(T("DataSource.Url"), $"{scheme}://{My.Host}:{My.Port}/{db}?user=root&sslMode={(tls ? "REQUIRED" : "PREFERRED")}&connectTimeout=7000&useCompression=true");
            editor.Status.ShouldBe(T("DataSource.UrlRead"));
            u.TextOf(T("DataSource.Host")).ShouldBe(My.Host);
            u.TextOf(T("DataSource.Port")).ShouldBe(My.Port.ToString(CultureInfo.InvariantCulture));
            u.TextOf(T("DataSource.Database")).ShouldBe(db);
            u.TextOf(T("DataSource.User")).ShouldBe("root");
            u.Tab("DataSource.TabTls");
            u.Find<ComboBox>(T("DataSource.Ssl")).SelectedItem.ShouldBe(tls ? TlsMode.Require : TlsMode.Prefer);
            u.Tab("DataSource.TabOptions");
            u.TextOf(T("DataSource.ConnectTimeout")).ShouldBe("7");
            u.Tab("DataSource.TabGeneral");
            u.FillField(T("DataSource.Password"), MySqlServerUi.Password);

            // The driver's own properties: SQL mode, time zone, a statement after connecting.
            u.Tab("DataSource.TabAdvanced");
            u.Find<CheckBox>("compression").IsChecked.ShouldBe(true);
            u.FillField("sql_mode", "ANSI_QUOTES");
            u.FillField("time_zone", "+02:00");
            u.FillField("init_command", "SET @dude_init = 7");

            // One managed client library for MySQL and MariaDB: every protocol option of it is a field here.
            foreach (var option in Dude.Drivers.MySql.MySqlDriver.Instance.Info.Properties)
            {
                u.Find<Control>(option.Name).ShouldNotBeNull(option.Name);
            }

            u.FillField("keepalive", "30");
            u.Check("interactive");
            h.Screenshot(MariaDb ? "mariadb-data-source-properties" : "mysql-data-source-properties");

            // The connection test names the server.
            await Test(u, editor);
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            editor.Diagnostics.ShouldNotBeNull().ShouldContain(MariaDb ? "MariaDB" : "MySQL");
            u.Click(T("DataSource.Save"));
            var saved = h.Services.DataSources.All.Single().Properties;
            saved["keepalive"].ShouldBe("30");
            saved["interactive"].ShouldBe("true");

            // The session has them all, and runs over TLS and compression.
            await u.ExpandSource(h, "Pasted");
            (await ReadAsync(u, h, "Pasted", "SELECT CONCAT(@@session.sql_mode, '|', @@session.time_zone, '|', @dude_init)")).ShouldBe("ANSI_QUOTES|+02:00|7");
            (await ReadAsync(u, h, "Pasted", "SHOW SESSION STATUS LIKE 'Compression'")).ShouldBe("ON");
            var cipher = await ReadAsync(u, h, "Pasted", "SHOW SESSION STATUS LIKE 'Ssl_cipher'");
            (cipher is string { Length: > 0 }).ShouldBe(tls, "TLS is required where the server has it");
            await h.Services.Connections.DisconnectAllAsync();

            // A wrong password: the test says why.
            h.ViewModel.OpenDataSourceEditor(h.Services.DataSources.All.Single());
            editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
            u.Tab("DataSource.TabGeneral");
            u.FillField(T("DataSource.Password"), "wrong");
            await Test(u, editor);
            editor.StatusIsError.ShouldBeTrue();
            editor.Status!.ShouldContain("Access denied");
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0319", "CONN-0085")]
    public async Task An_rds_iam_token_signs_in_to_mysql()
    {
        Assert.SkipWhen(!MariaDb && My.Version.Major >= 8,
            "MySQL 8's caching_sha2_password holds passwords of at most 256 characters, shorter than an IAM token (MariaDB and MySQL 5.7 hold one)");
        var keys = new AwsCredentials("AKIADUDETEST", "dude/secret+key");
        var user = "iam_" + Guid.NewGuid().ToString("N")[..8];
        var token = AwsSigner.RdsToken(keys, "eu-west-1", My.Host, My.Port, user, Moment);
        await My.SqlAsync($"CREATE USER '{user}'@'%' IDENTIFIED BY '{token}'", null);
        try
        {
            using var h = new Harness(s => s.Cloud.Clock = new FixedClock(Moment));
            var u = new User(h);
            var editor = u.NewDataSource(h);
            u.Pick(T("DataSource.Driver"), "MySQL");
            u.FillField(T("DataSource.Name"), "Aurora");
            u.FillField(T("DataSource.Host"), My.Host);
            u.FillField(T("DataSource.Port"), My.Port.ToString(CultureInfo.InvariantCulture));
            u.FillField(T("DataSource.Database"), string.Empty);
            u.FillField(T("DataSource.User"), user);
            u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.AwsIam"));
            u.Pick(T("Aws.Credentials"), T("Aws.Credentials.Keys"));
            u.FillField(T("Aws.AccessKeyId"), keys.AccessKeyId);
            u.FillField(T("Aws.SecretKey"), keys.SecretAccessKey);
            u.FillField(T("Aws.Region"), "eu-west-1");
            await Test(u, editor);
            editor.StatusIsError.ShouldBeFalse(editor.Status);

            // Another region signs another token: the server refuses it.
            u.FillField(T("Aws.Region"), "us-east-1");
            await Test(u, editor);
            editor.StatusIsError.ShouldBeTrue();
        }
        finally
        {
            await My.SqlAsync($"DROP USER '{user}'@'%'", null);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0027", "CONN-0138")]
    public async Task A_mysql_server_behind_an_ssh_bastion_is_reached_through_the_tunnel()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Integration.Tests", "sshd"))
            .WithName("dude-test-sshd:2")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync(TestContext.Current.CancellationToken);
        await using var bastion = new ContainerBuilder(image)
            .WithName($"dude-test-my-ssh-{Guid.NewGuid():N}"[..25])
            .WithPortBinding(22, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening"))
            .Build();
        await bastion.StartAsync(TestContext.Current.CancellationToken);

        using var h = new Harness();
        h.Services.TrustHostKey = (_, _) => true;
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "MySQL");
        u.FillField(T("DataSource.Name"), "Behind");
        u.FillField(T("DataSource.Host"), My.IpAddress);
        u.FillField(T("DataSource.Port"), "3306");
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "root");
        u.FillField(T("DataSource.Password"), MySqlServerUi.Password);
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
        (await ReadAsync(u, h, "Behind", "SELECT 40 + 2")).ShouldBe(42L);
        var tunnel = h.Services.Connections.SshTunnels.ShouldHaveSingleItem();
        tunnel.Target.ShouldBe($"{My.IpAddress}:3306");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
