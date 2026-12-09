using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.App.ViewModels;
using Dude.Sdk.Connections;
using MySqlConnector;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SSL certificate wizard of the data source editor: the user generates a CA, server and client certificates, a
/// MySQL server starts with the generated server files, and the data source connects with verify-full and the client
/// certificate that the server requires of the account.
/// </summary>
public class MySqlCertificateWizardUiTests
{
    private const string RootPassword = "dude-test";
    private const string Account = "certuser";
    private const string AccountPassword = "cert-pass";

    /// <summary>DUDE_TEST_MYSQL_IMAGE (the version matrix) or mysql:8.4.</summary>
    private static string Image => Environment.GetEnvironmentVariable("DUDE_TEST_MYSQL_IMAGE") is { Length: > 0 } image ? image : "mysql:8.4";

    /// <summary>A server with the wizard's server certificate, and an account that must present a client certificate named <see cref="Account"/>.</summary>
    private static async Task<IContainer> StartServerAsync(GeneratedCertificatesFiles files)
    {
        var ca = await File.ReadAllBytesAsync(files.Ca, TestContext.Current.CancellationToken);
        var certificate = await File.ReadAllBytesAsync(files.ServerCertificate, TestContext.Current.CancellationToken);
        var key = await File.ReadAllBytesAsync(files.ServerKey, TestContext.Current.CancellationToken);
        var container = await Containers.StartAsync(() => new ContainerBuilder(Image)
            .WithName($"dude-test-my-tls-{Guid.NewGuid():N}"[..24])
            .WithEnvironment("MYSQL_ROOT_PASSWORD", RootPassword)
            .WithEnvironment("MARIADB_ROOT_PASSWORD", RootPassword)
            .WithPortBinding(3306, true)
            .WithResourceMapping(ca, FilePath.Of("/tls/ca.pem"))
            .WithResourceMapping(certificate, FilePath.Of("/tls/server-cert.pem"))
            .WithResourceMapping(key, FilePath.Of("/tls/server-key.pem"))
            .WithCommand("--skip-name-resolve", "--ssl-ca=/tls/ca.pem", "--ssl-cert=/tls/server-cert.pem", "--ssl-key=/tls/server-key.pem")
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(Containers.ReadyTimeout)))
            .Build(), TestContext.Current.CancellationToken);
        await using var root = new MySqlConnection(Root(container));
        await root.OpenAsync(TestContext.Current.CancellationToken);
        await using var create = new MySqlCommand(
            $"CREATE USER {Account}@'%' IDENTIFIED BY '{AccountPassword}' REQUIRE SUBJECT '/CN={Account}'; GRANT SELECT ON mysql.* TO {Account}@'%'", root);
        await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return container;
    }

    private static string Root(IContainer container) =>
        $"Server=127.0.0.1;Port={container.GetMappedPublicPort(3306)};User ID=root;Password={RootPassword};Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true";

    private sealed record GeneratedCertificatesFiles(string Ca, string ServerCertificate, string ServerKey);

    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            try
            {
                await using var db = new MySqlConnection(Root(container));
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is MySqlException or System.Net.Sockets.SocketException or TimeoutException or InvalidOperationException or IOException)
            {
                await Task.Delay(500);
                return false;
            }
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0233")]
    public async Task The_wizard_generates_certificates_a_server_uses_and_fills_the_tls_fields_with_the_client_files()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dude-ui-certs", Guid.NewGuid().ToString("N"));
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "MySQL");
        u.FillField(T("DataSource.Name"), "TLS shop");
        u.FillField(T("DataSource.Host"), "localhost");
        u.FillField(T("DataSource.User"), Account);
        u.FillField(T("DataSource.Password"), AccountPassword);

        // The wizard starts from the data source's host and user.
        u.Tab("DataSource.TabTls");
        u.Click(T("Certificates.Open"));
        editor.ShowCertificateWizard.ShouldBeTrue();
        u.TextOf(T("Certificates.ServerNames")).ShouldBe("localhost");
        u.TextOf(T("Certificates.ClientName")).ShouldBe(Account);
        u.TextOf(T("Certificates.Folder")).ShouldNotBeNull().ShouldContain("certificates");
        u.Click(T("Certificates.BrowseFolder"));
        u.AnswerPrompt(folder + "-browsed");
        u.TextOf(T("Certificates.Folder")).ShouldBe(folder + "-browsed");
        u.FillField(T("Certificates.Folder"), folder);
        u.FillField(T("Certificates.ClientName"), Account);

        // What it cannot make is said, and nothing is written.
        u.FillField(T("Certificates.Days"), "0");
        u.Click(T("Certificates.Generate"));
        (editor.CertificateStatus, editor.CertificateStatusIsError).ShouldBe((T("Certificates.BadDays"), true));
        u.FillField(T("Certificates.Days"), "30");
        u.FillField(T("Certificates.ServerNames"), " , ");
        u.Click(T("Certificates.Generate"));
        (editor.CertificateStatus, editor.CertificateStatusIsError).ShouldBe((T("Certificates.NeedNames"), true));
        Directory.Exists(folder).ShouldBeFalse();

        u.FillField(T("Certificates.ServerNames"), "localhost, 127.0.0.1");
        u.Click(T("Certificates.Generate"));
        editor.CertificateStatusIsError.ShouldBeFalse(editor.CertificateStatus);
        editor.CertificateStatus.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Certificates.Generated", 7, folder));
        u.Click(u.Find<TextBox>(T("Certificates.Sample")));
        u.TextOf(T("Certificates.Sample")).ShouldNotBeNull().ShouldContain("[mysqld]");
        h.Screenshot("mysql-certificate-wizard");

        // Generating again asks before replacing; no keeps the files.
        var first = await File.ReadAllTextAsync(Path.Combine(folder, "ca.pem"), TestContext.Current.CancellationToken);
        u.Click(T("Certificates.Generate"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about replacing the certificates");
        u.Click("ConfirmNo");
        await Until(() => !h.ViewModel.Confirm.IsOpen, "the question to close");
        (await File.ReadAllTextAsync(Path.Combine(folder, "ca.pem"), TestContext.Current.CancellationToken)).ShouldBe(first);
        u.Click(T("Certificates.Generate"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about replacing the certificates");
        u.Click("ConfirmYes");
        await Until(() => File.ReadAllText(Path.Combine(folder, "ca.pem")) != first, "new certificates");

        // The client files go into the TLS fields, verifying the server fully.
        u.Click(T("Certificates.Use"));
        editor.Tls.ShouldBe(TlsMode.VerifyFull);
        u.TextOf(T("DataSource.RootCertificate")).ShouldBe(Path.Combine(folder, "ca.pem"));
        u.TextOf(T("DataSource.ClientCertificate")).ShouldBe(Path.Combine(folder, "client-cert.pem"));
        u.TextOf(T("DataSource.ClientKey")).ShouldBe(Path.Combine(folder, "client-key.pem"));
        editor.CertificateStatus.ShouldBe(T("Certificates.Used"));
        u.Click(T("Certificates.Open"));
        editor.ShowCertificateWizard.ShouldBeFalse("the button folds the wizard away again");

        await using var server = await StartServerAsync(new(Path.Combine(folder, "ca.pem"), Path.Combine(folder, "server-cert.pem"), Path.Combine(folder, "server-key.pem")));
        try
        {
            u.Tab("DataSource.TabGeneral");
            u.FillField(T("DataSource.Port"), server.GetMappedPublicPort(3306).ToString(CultureInfo.InvariantCulture));
            u.Click(T("DataSource.Test"));
            await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test", 120);
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            u.Click(T("DataSource.Save"));

            h.ViewModel.OpenConsole(h.Services.DataSources.All.Single());
            var console = await u.RunInConsole(h, "SELECT CURRENT_USER()");
            Convert.ToString(console.Results.Single().Rows.Single()[0], CultureInfo.InvariantCulture).ShouldStartWith(Account + "@");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
