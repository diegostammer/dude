using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The data source editor end to end, without a server: every field typed, picked or checked by a user and saved,
/// URL paste, validation, copy URL, and where TLS settings and the global proxy end up.
/// </summary>
public class DataSourceEditorFormUiTests
{
    [AvaloniaFact]
    [Feature("CONN-0121", "CONN-0042", "CONN-0117", "CONN-0170", "CONN-0055", "CONN-0054", "CONN-0128", "UIUX-0096", "CONN-0033", "CONN-0047")]
    public void Every_general_field_is_typed_picked_and_saved()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        store.SaveConnectionType(new ConnectionType { Name = "Staging", Color = "#D29922" });
        var editor = u.NewDataSource(h);
        u.Tab("DataSource.TabGeneral");

        u.Fill(T("DataSource.Name"), "orders");
        u.Check(T("DataSource.Starred"));
        u.Fill(T("DataSource.Folder"), "Clients/Acme");
        u.Pick(T("DataSource.Type"), "Staging");
        u.Fill(T("DataSource.OwnColor"), "#3fb950");
        u.Fill(T("DataSource.Tags"), "billing, eu, billing");
        u.Fill(T("DataSource.Host"), "db.example.com");
        u.Fill(T("DataSource.Port"), "6543");
        u.Fill(T("DataSource.Database"), "shop");
        u.Fill(T("DataSource.User"), "app");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Saved"));
        u.Fill(T("DataSource.Password"), "s3cret");
        u.Pick(T("DataSource.SavePassword"), T("PasswordStorage.UntilRestart"));
        u.Fill(T("DataSource.Comment"), "Orders of Acme");
        u.Fill(T("DataSource.Notes"), "Owned by the billing team");
        h.Screenshot("60-data-source-general");
        u.Click(T("DataSource.Save"));

        editor.StatusIsError.ShouldBeFalse(editor.Status);
        var saved = store.All.ShouldHaveSingleItem();
        saved.Name.ShouldBe("orders");
        saved.Starred.ShouldBeTrue();
        saved.Folder.ShouldBe("Clients/Acme");
        saved.ConnectionType.ShouldBe("Staging");
        saved.Color.ShouldBe("#3fb950");
        saved.Tags.ShouldBe(["billing", "eu"]);
        saved.Host.ShouldBe("db.example.com");
        saved.Port.ShouldBe(6543);
        saved.Database.ShouldBe("shop");
        saved.User.ShouldBe("app");
        saved.PasswordSource.ShouldBe(PasswordSource.Saved);
        saved.PasswordStorage.ShouldBe(PasswordStorage.UntilRestart);
        saved.Comment.ShouldBe("Orders of Acme");
        saved.Notes.ShouldBe("Owned by the billing team");
        h.Services.SessionSecrets.Get(saved.SecretKey).ShouldBe("s3cret");
        h.Services.Secrets.Get(saved.SecretKey).ShouldBeNull("kept until restart only");

        // "Never save" keeps no password at all; a socket folder as host connects through the socket.
        u.Pick(T("DataSource.SavePassword"), T("PasswordStorage.Never"));
        u.Fill(T("DataSource.Host"), "/run/postgresql");
        u.Click(T("DataSource.Save"));
        h.Services.SessionSecrets.Get(saved.SecretKey).ShouldBeNull();
        store.Find(saved.Id)!.ShouldSatisfyAllConditions(s => s.Transport.ShouldBe(Transport.Socket), s => s.SocketPath.ShouldBe("/run/postgresql"));

        // Colour and icon from the picker; the types manager from its button.
        u.Click(T("Explorer.Appearance"));
        u.Click(u.Find<Button>("#58A6FF"));
        u.Click(u.Find<Button>("Rocket"));
        u.Click("AppearanceOk");
        editor.Color.ShouldBe("#58A6FF");
        editor.Icon.ShouldBe("Rocket");
        u.Click(T("DataSource.ManageTypes"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionTypesViewModel>();
    }

    [AvaloniaFact]
    [Feature("CONN-0046", "CONN-0199", "CONN-0032", "CONN-0030", "CONN-0200")]
    public void A_pasted_url_fills_the_fields_keeps_what_the_form_does_not_show_and_bad_input_is_refused()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);

        u.Fill(T("DataSource.Url"), "postgresql://app@db.example.com:6543/shop?sslmode=verify-full&sslrootcert=~/ca.pem&sslcert=~/me.crt&sslkey=~/me.key&search_path=sales&target_session_attrs=read-write&application_name=etl&connect_timeout=7");
        editor.Status.ShouldBe(T("DataSource.UrlRead"));
        u.TextOf(T("DataSource.Host")).ShouldBe("db.example.com");
        u.TextOf(T("DataSource.Port")).ShouldBe("6543");
        u.TextOf(T("DataSource.Database")).ShouldBe("shop");
        u.TextOf(T("DataSource.User")).ShouldBe("app");
        u.Tab("DataSource.TabTls");
        u.Find<ComboBox>(T("DataSource.Ssl")).SelectedItem.ShouldBe(TlsMode.VerifyFull);
        u.TextOf(T("DataSource.RootCertificate")).ShouldBe("~/ca.pem");
        u.TextOf(T("DataSource.ClientCertificate")).ShouldBe("~/me.crt");
        u.TextOf(T("DataSource.ClientKey")).ShouldBe("~/me.key");
        u.Tab("DataSource.TabOptions");
        u.TextOf(T("DataSource.ConnectTimeout")).ShouldBe("7");
        u.Tab("DataSource.TabAdvanced");
        u.TextOf("search_path").ShouldBe("sales");
        u.Find<ComboBox>("target_session_attrs").SelectedItem.ShouldBe("read-write");
        u.TextOf(T("DataSource.OtherProperties")).ShouldBe("application_name=etl");

        // A URL that cannot be read says why and changes nothing.
        u.Tab("DataSource.TabGeneral");
        u.Fill(T("DataSource.Url"), "postgresql://host:notaport/db");
        editor.StatusIsError.ShouldBeTrue();
        u.TextOf(T("DataSource.Host")).ShouldBe("db.example.com");

        // Saving needs a name and whole numbers.
        u.Fill(T("DataSource.Name"), " ");
        u.Click(T("DataSource.Save"));
        editor.Status.ShouldBe(T("DataSource.NameRequired"));
        u.Fill(T("DataSource.Name"), "shop");
        u.Fill(T("DataSource.Port"), "port");
        u.Click(T("DataSource.Save"));
        editor.StatusIsError.ShouldBeTrue();
        editor.Status!.ShouldContain(T("DataSource.Port"));
        h.Services.DataSources.All.ShouldBeEmpty();
        u.Fill(T("DataSource.Port"), "6543");
        u.Tab("DataSource.TabOptions");
        u.Fill(T("DataSource.QueryTimeout"), "-1");
        u.Click(T("DataSource.Save"));
        editor.Status!.ShouldContain(T("DataSource.QueryTimeout"));
        u.Fill(T("DataSource.QueryTimeout"), "0");
        u.Click(T("DataSource.Save"));
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        // What the form does not show survives the save: the certificate paths read from the URL.
        var saved = h.Services.DataSources.All.ShouldHaveSingleItem();
        saved.Tls.ShouldSatisfyAllConditions(
            t => t.Mode.ShouldBe(TlsMode.VerifyFull),
            t => t.RootCertificate.ShouldBe("~/ca.pem"),
            t => t.ClientCertificate.ShouldBe("~/me.crt"),
            t => t.ClientKey.ShouldBe("~/me.key"));
        saved.Properties.ShouldBe(new Dictionary<string, string> { ["search_path"] = "sales", ["target_session_attrs"] = "read-write", ["application_name"] = "etl" }, ignoreOrder: true);
        saved.ConnectTimeoutSeconds.ShouldBe(7);
    }

    /// <summary>PostgreSQL's URLs and properties, but connecting only records the settings it was given.</summary>
    private sealed class RecordingDriver : Sdk.Drivers.IDriver
    {
        public List<ConnectionSettings> Opened { get; } = [];

        public Sdk.Drivers.DriverInfo Info => Drivers.PostgreSql.PostgresDriver.Instance.Info;

        public Sdk.Dialects.SqlDialect Dialect => Drivers.PostgreSql.PostgresDriver.Instance.Dialect;

        public ConnectionSettings ParseUrl(string url) => Drivers.PostgreSql.PostgresDriver.Instance.ParseUrl(url);

        public string BuildUrl(ConnectionSettings settings) => Drivers.PostgreSql.PostgresDriver.Instance.BuildUrl(settings);

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Opened.Add(settings);
            throw new InvalidOperationException("recorded");
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0069", "CONN-0070", "CONN-0140", "CONN-0115", "CONN-0139", "CONN-0142", "CONN-0081")]
    public async Task Tls_settings_trusted_certificates_and_the_global_proxy_reach_the_connection()
    {
        var driver = new RecordingDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var u = new User(h);
        var security = h.Services.Settings.Current.Security;
        security.TrustedCertificateFiles.Add("~/corp-ca.pem");
        var proxy = h.Services.Settings.Current.Proxy;
        proxy.Mode = Core.Settings.ProxyMode.Manual;
        proxy.Host = "proxy.corp";
        proxy.Port = 3128;
        proxy.User = "me";
        proxy.Bypass = ["*.internal"];
        h.Services.Secrets.Set(GlobalProxy.SecretKey, "proxy-pw");
        var editor = u.NewDataSource(h);
        u.Fill(T("DataSource.Host"), "db.example.com");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.None"));

        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.VerifyCa));
        u.Click(T("DataSource.BrowseRoot"));
        u.Answer("~/ca.pem");
        u.Click(T("DataSource.BrowseCertificate"));
        u.Answer("~/me.crt");
        u.Click(T("DataSource.BrowseKey"));
        u.Answer("~/me.key");
        u.Fill(T("DataSource.ClientKeyPassword"), "key-pw");
        u.Check(T("DataSource.SystemTrust"), false);
        u.Pick(T("DataSource.TlsVersion"), "TLS 1.3");
        h.Screenshot("61-data-source-tls");
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy, "the connection test");

        var tls = driver.Opened.ShouldHaveSingleItem().Tls;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        tls.Mode.ShouldBe(TlsMode.VerifyCa);
        tls.RootCertificate.ShouldBe(home + "/ca.pem");
        tls.ClientCertificate.ShouldBe(home + "/me.crt");
        tls.ClientKey.ShouldBe(home + "/me.key");
        tls.ClientKeyPassword.ShouldBe("key-pw");
        tls.UseSystemTrustStore.ShouldBeFalse();
        tls.MinimumProtocol.ShouldBe("1.3");
        tls.TrustedCertificates.ShouldBe([home + "/corp-ca.pem"]);
        driver.Opened[0].Host.ShouldBe("127.0.0.1", "the global proxy relays the connection");

        // A host on the bypass list connects directly.
        u.Tab("DataSource.TabGeneral");
        u.Fill(T("DataSource.Host"), "pg.internal");
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy, "the connection test");
        driver.Opened[^1].Host.ShouldBe("pg.internal");

        // The URL to share has the TLS settings and never the password.
        u.Tab("DataSource.TabGeneral");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Saved"));
        u.Fill(T("DataSource.Password"), "never-in-url");
        u.Click(T("DataSource.CopyUrl"));
        editor.Status.ShouldBe(T("DataSource.UrlCopied"));
        var copied = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(h.Window.Clipboard!);
        copied.ShouldNotBeNull().ShouldStartWith("postgresql://pg.internal/");
        copied.ShouldContain("sslmode=verify-ca");
        copied.ShouldContain("sslrootcert=~%2Fca.pem");
        copied.ShouldNotContain("never-in-url");

        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.All.ShouldHaveSingleItem();
        saved.Tls.MinimumProtocol.ShouldBe("1.3");
        h.Services.Secrets.Get(ConnectionManager.TlsKeySecretKey(saved)).ShouldBe("key-pw");
    }
}
