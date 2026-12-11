using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Drivers;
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
    [Feature("CONN-0047")]
    public void A_data_source_and_its_variants_whose_profiles_are_gone_show_their_own_settings()
    {
        using var h = new Harness();
        var store = h.Services.DataSources;
        var reader = store.SaveCredentialProfile(new CredentialProfile { Name = "Reader", User = "reader" });
        var bastion = store.SaveNetworkProfile(new NetworkProfile { Name = "Bastion" });
        var source = store.Save(new DataSource
        {
            Name = "profiled",
            CredentialProfileId = Guid.NewGuid(),
            NetworkProfileId = Guid.NewGuid(),
            Variants =
            [
                new ConnectionVariant { Name = "away", NetworkProfileId = Guid.NewGuid(), CredentialProfileId = Guid.NewGuid() },
                new ConnectionVariant { Name = "near", NetworkProfileId = bastion.Id, CredentialProfileId = reader.Id },
            ],
        });
        var editor = new DataSourceEditorViewModel(h.Services, source);
        editor.CredentialProfile.Value.ShouldBeNull("the profile is gone");
        editor.NetworkProfile.Value.ShouldBeNull("the profile is gone");

        editor.EditedVariant = editor.VariantChoices[1];
        editor.CredentialProfile.Value.ShouldBeNull("the profile is gone");
        editor.NetworkProfile.Value.ShouldBeNull("the profile is gone");
        editor.EditedVariant = editor.VariantChoices[2];
        editor.CredentialProfile.Value.ShouldBe(reader.Id);
        editor.NetworkProfile.Value.ShouldBe(bastion.Id);
        editor.EditedVariant = editor.VariantChoices[0];
        editor.CredentialProfile.Value.ShouldBeNull("its own settings");
    }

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

        u.FillField(T("DataSource.Name"), "orders");
        u.Check(T("DataSource.Starred"));
        u.FillField(T("DataSource.Folder"), "Clients/Acme");
        u.Pick(T("DataSource.Type"), "Staging");
        u.FillField(T("DataSource.OwnColor"), "#3fb950");
        u.FillField(T("DataSource.Tags"), "billing, eu, billing");
        u.FillField(T("DataSource.Host"), "db.example.com");
        u.FillField(T("DataSource.Port"), "6543");
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "app");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Saved"));
        u.FillField(T("DataSource.Password"), "s3cret");
        u.Pick(T("DataSource.SavePassword"), T("PasswordStorage.UntilRestart"));
        u.FillField(T("DataSource.Comment"), "Orders of Acme");
        u.FillField(T("DataSource.Notes"), "Owned by the billing team");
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
        u.FillField(T("DataSource.Host"), "/run/postgresql");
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

        u.FillField(T("DataSource.Url"), "postgresql://app@db.example.com:6543/shop?sslmode=verify-full&sslrootcert=~/ca.pem&sslcert=~/me.crt&sslkey=~/me.key&search_path=sales&target_session_attrs=read-write&application_name=etl&connect_timeout=7");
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
        u.FillField(T("DataSource.Url"), "postgresql://host:notaport/db");
        editor.StatusIsError.ShouldBeTrue();
        u.TextOf(T("DataSource.Host")).ShouldBe("db.example.com");

        // Saving needs a name and whole numbers.
        u.FillField(T("DataSource.Name"), " ");
        u.Click(T("DataSource.Save"));
        editor.Status.ShouldBe(T("DataSource.NameRequired"));
        u.FillField(T("DataSource.Name"), "shop");
        u.FillField(T("DataSource.Port"), "port");
        u.Click(T("DataSource.Save"));
        editor.StatusIsError.ShouldBeTrue();
        editor.Status!.ShouldContain(T("DataSource.Port"));
        h.Services.DataSources.All.ShouldBeEmpty();
        u.FillField(T("DataSource.Port"), "6543");
        u.Tab("DataSource.TabOptions");
        u.FillField(T("DataSource.QueryTimeout"), "-1");
        u.Click(T("DataSource.Save"));
        editor.Status!.ShouldContain(T("DataSource.QueryTimeout"));
        u.FillField(T("DataSource.QueryTimeout"), "0");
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
        u.FillField(T("DataSource.Host"), "db.example.com");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.None"));

        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.VerifyCa));
        u.Click(T("DataSource.BrowseRoot"));
        u.AnswerPrompt("~/ca.pem");
        u.Click(T("DataSource.BrowseCertificate"));
        u.AnswerPrompt("~/me.crt");
        u.Click(T("DataSource.BrowseKey"));
        u.AnswerPrompt("~/me.key");
        u.TextOf(T("DataSource.ClientKey")).ShouldBe("~/me.key");
        u.FillField(T("DataSource.RootCertificate"), "~/ca.pem");
        u.FillField(T("DataSource.ClientCertificate"), "~/me.crt");
        u.FillField(T("DataSource.ClientKey"), "~/me.key");
        u.FillField(T("DataSource.ClientKeyPassword"), "key-pw");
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
        u.FillField(T("DataSource.Host"), "pg.internal");
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy, "the connection test");
        driver.Opened[^1].Host.ShouldBe("pg.internal");

        // The URL to share has the TLS settings and never the password.
        u.Tab("DataSource.TabGeneral");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Saved"));
        u.FillField(T("DataSource.Password"), "never-in-url");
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

    [AvaloniaFact]
    [Feature("CONN-0027", "CONN-0028", "CONN-0029", "CONN-0068", "CONN-0136", "CONN-0202", "CONN-0203", "ADMN-0038")]
    public void Ssh_jump_chain_and_its_options_are_typed_and_saved()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var existing = store.Save(new DataSource
        {
            Name = "behind bastion",
            Ssh = new SshSettings { Enabled = true, Hops = [new SshHop { Host = "bastion", HostKeyFingerprint = "SHA256:abc" }] },
        });
        h.ViewModel.OpenDataSourceEditor(existing);
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        u.Tab("DataSource.TabSsh");
        u.Find<TextBlock>("SHA256:abc").ShouldNotBeNull("the saved fingerprint is shown");

        // The saved host key can be forgotten: the next connection asks again.
        u.Click(T("Ssh.ForgetKey"));
        u.Find<TextBlock>(T("Ssh.NoFingerprint")).ShouldNotBeNull();
        u.Find<Button>(T("Ssh.ForgetKey")).IsEffectivelyEnabled.ShouldBeFalse();

        // The first hop's details, then a second hop that reaches the database.
        u.FillField(T("Ssh.Host"), "bastion.example.com");
        u.FillField(T("DataSource.SshPort"), "2222");
        u.FillField(T("Ssh.User"), "ops");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.Password));
        u.FillField(T("DataSource.SshSecret"), "hop-pw");
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), "inner");
        u.FillField(T("Ssh.User"), "deploy");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.KeyFile));
        u.FillField(T("DataSource.SshKey"), "~/.ssh/typo");
        u.Click(T("Ssh.BrowseKey"));
        u.AnswerPrompt("~/.ssh/id_inner");
        u.TextOf(T("DataSource.SshKey")).ShouldBe("~/.ssh/id_inner");
        u.FillField(T("DataSource.SshSecret"), "key-pass");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.Agent));
        u.Find<TextBlock>(h.Services.SshAgent is null ? T("Ssh.NoAgent") : editor.Network.AgentKeys).ShouldNotBeNull("agent authentication lists the agent's keys");
        u.Pick(T("DataSource.SshAuth"), nameof(SshAuth.KeyFile));

        // A third hop added by mistake is removed again.
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), "mistake");
        u.Click(T("Ssh.RemoveHop"));
        u.Find<ListBox>(T("Ssh.Hops")).ItemCount.ShouldBe(2);

        // Picking a hop in the list shows its fields.
        u.Click(u.Find<TextBlock>("ops@bastion.example.com:2222"));
        u.TextOf(T("Ssh.User")).ShouldBe("ops");
        u.Click(u.Find<TextBlock>("deploy@inner:22"));
        u.TextOf(T("Ssh.User")).ShouldBe("deploy");

        u.Check(T("Ssh.UseConfig"), false);
        u.FillField(T("Ssh.KeepAlive"), "20");
        u.FillField(T("Ssh.Timeout"), "9");
        u.FillField(T("Ssh.LocalPort"), "15432");
        u.Check(T("Ssh.Expose"));
        u.Check(T("DataSource.SshUse"), false);
        u.Check(T("DataSource.SshUse"));
        h.Screenshot("62-data-source-ssh");
        u.Click(T("DataSource.Save"));

        var ssh = store.Find(existing.Id)!.Ssh;
        ssh.Enabled.ShouldBeTrue();
        ssh.UseSshConfig.ShouldBeFalse();
        ssh.KeepAliveSeconds.ShouldBe(20);
        ssh.TimeoutSeconds.ShouldBe(9);
        ssh.LocalPort.ShouldBe(15432);
        ssh.ExposeToNetwork.ShouldBeTrue();
        ssh.Hops.Count.ShouldBe(2);
        ssh.Hops[0].ShouldBe(new SshHop { Host = "bastion.example.com", Port = 2222, User = "ops", Auth = SshAuth.Password });
        ssh.Hops[1].ShouldBe(new SshHop { Host = "inner", Port = 22, User = "deploy", Auth = SshAuth.KeyFile, KeyFile = "~/.ssh/id_inner" });
        h.Services.Secrets.Get(existing.SshSecretKey(0)).ShouldBe("hop-pw");
        h.Services.Secrets.Get(existing.SshSecretKey(1)).ShouldBe("key-pass");

        // A port that is not a number is refused.
        u.FillField(T("Ssh.Timeout"), "soon");
        u.Click(T("DataSource.Save"));
        editor.StatusIsError.ShouldBeTrue();
        editor.Status!.ShouldContain(T("Ssh.Timeout"));
    }

    [AvaloniaFact]
    [Feature("CONN-0028")]
    public void Ssh_hosts_from_the_ssh_config_are_suggested_and_explained()
    {
        var home = Directory.CreateTempSubdirectory("dude-ssh-home").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".ssh"));
            File.WriteAllText(Path.Combine(home, ".ssh", "config"), "Host prod-bastion\n  HostName 10.0.0.5\n  User ops\n  Port 2200\n  IdentityFile ~/.ssh/prod\n  ProxyJump jump.example.com\n");
            using var h = new Harness(s => s.SshConfig = SshConfig.Load(home));
            var u = new User(h);
            u.NewDataSource(h);
            u.Tab("DataSource.TabSsh");
            u.Click(T("Ssh.AddHop"));
            var host = u.Find<AutoCompleteBox>(T("Ssh.Host"));
            host.ItemsSource.ShouldBe(new[] { "prod-bastion" });
            u.FillField(T("Ssh.Host"), "prod-bastion");
            u.Press(PhysicalKey.Escape); // closes the suggestions
            u.Find<TextBlock>(Loc("Ssh.FromConfig", "ops@10.0.0.5:2200 · ~/.ssh/prod · " + Loc("Ssh.Via", "jump.example.com"))).ShouldNotBeNull();
            u.Check(T("Ssh.UseConfig"), false);
            u.TryFind<TextBlock>(Loc("Ssh.FromConfig", "ops@10.0.0.5:2200 · ~/.ssh/prod · " + Loc("Ssh.Via", "jump.example.com"))).ShouldBeNull();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    [AvaloniaFact]
    [Feature("CONN-0141", "CONN-0071", "CONN-0144", "CONN-0145", "CONN-0118", "CONN-0318", "CONN-0201")]
    public void Proxy_and_tunnel_command_are_typed_picked_and_saved()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "via proxy");
        u.Tab("DataSource.TabProxy");
        u.Find<TextBox>(T("Proxy.Host")).IsEffectivelyEnabled.ShouldBeFalse("no proxy yet");
        u.Pick(T("Proxy.Kind"), nameof(ProxyKind.Http));
        u.FillField(T("Proxy.Host"), "proxy.corp");
        u.FillField(T("Proxy.Port"), "3128");
        u.FillField(T("Proxy.User"), "me");
        u.FillField(T("Proxy.Password"), "proxy-pw");

        // A template fills the command; its placeholders are then edited.
        u.Pick(T("Tunnel.Template"), T("Tunnel.CloudSql"));
        u.TextOf(T("Tunnel.Command")).ShouldBe("cloud-sql-proxy --port ${localPort} project:region:instance");
        u.Pick(T("Tunnel.Template"), T("Tunnel.AwsSsm"));
        u.TextOf(T("Tunnel.Ready")).ShouldBe("Waiting for connections");
        u.Pick(T("Tunnel.Template"), T("Tunnel.Kubernetes"));
        u.Find<CheckBox>(T("Tunnel.Use")).IsChecked.ShouldBe(true);
        u.FillField(T("Tunnel.Command"), "kubectl port-forward -n prod service/orders-db ${localPort}:5432");
        u.FillField(T("Tunnel.Ready"), "Forwarding from");
        u.FillField(T("Tunnel.Timeout"), "45");
        u.Check(T("Tunnel.Use"), false);
        u.Check(T("Tunnel.Use"));
        h.Screenshot("63-data-source-proxy");
        u.Click(T("DataSource.Save"));

        var saved = h.Services.DataSources.All.ShouldHaveSingleItem();
        saved.Proxy.ShouldBe(new Core.Connections.ProxySettings { Kind = ProxyKind.Http, Host = "proxy.corp", Port = 3128, User = "me" });
        h.Services.Secrets.Get(ConnectionManager.ProxySecretKey(saved)).ShouldBe("proxy-pw");
        saved.Tunnel.ShouldBe(new TunnelCommand { Enabled = true, Command = "kubectl port-forward -n prod service/orders-db ${localPort}:5432", ReadyText = "Forwarding from", StartTimeoutSeconds = 45 });

        u.FillField(T("Proxy.Port"), "x");
        u.Click(T("DataSource.Save"));
        editor.Status!.ShouldContain(T("Proxy.Port"));
    }

    [AvaloniaFact]
    [Feature("CONN-0110", "CONN-0132", "CONN-0060", "CONN-0130", "CONN-0321", "CONN-0192", "CONN-0057", "CONN-0214", "ADMN-0145", "ADMN-0019", "CONN-0175", "CONN-0185", "CONN-0065", "CONN-0077")]
    public void Options_driver_properties_and_hooks_are_typed_picked_and_saved()
    {
        using var h = new Harness();
        var u = new User(h);
        u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "tuned");
        u.Tab("DataSource.TabOptions");
        u.Check(T("DataSource.ReadOnly"));
        u.Pick(T("DataSource.SafeMode"), nameof(SafeModeLevel.ConfirmChanges));
        u.Pick(T("DataSource.TransactionMode"), nameof(TransactionMode.Manual));
        u.Pick(T("DataSource.Isolation"), nameof(IsolationLevel.Serializable));
        u.FillField(T("DataSource.DefaultSchema"), "sales");
        u.FillField(T("DataSource.Startup"), "SET work_mem = '64MB'");
        u.FillField(T("DataSource.KeepAlive"), "60");
        u.FillField(T("DataSource.IdleDisconnect"), "30");
        u.FillField(T("DataSource.IdleTransaction"), "10");
        u.FillField(T("DataSource.ConnectTimeout"), "5");
        u.FillField(T("DataSource.QueryTimeout"), "120");
        u.Check(T("DataSource.ConfirmScripts"));
        u.Check(T("DataSource.SingleDatabase"));
        u.FillField(T("DataSource.VisibleSchemas"), "sales, public");
        h.Screenshot("64-data-source-options");

        u.Tab("DataSource.TabAdvanced");
        u.FillField("search_path", "sales, public");
        u.Pick("target_session_attrs", "read-only");
        u.Check("pgbouncer");
        u.FillField("keepalives_idle", "30");
        u.FillField(T("DataSource.OtherProperties"), "application_name=etl\nbroken line");
        u.FillField(T("DataSource.BeforeConnect"), "echo before");
        u.FillField(T("DataSource.AfterConnect"), "echo after");
        u.FillField(T("DataSource.BeforeDisconnect"), "echo leaving");
        u.FillField(T("DataSource.AfterDisconnect"), "echo gone");
        h.Screenshot("65-data-source-advanced");
        u.Click(T("DataSource.Save"));

        var saved = h.Services.DataSources.All.ShouldHaveSingleItem();
        saved.ReadOnly.ShouldBeTrue();
        saved.SafeMode.ShouldBe(SafeModeLevel.ConfirmChanges);
        saved.TransactionMode.ShouldBe(TransactionMode.Manual);
        saved.IsolationLevel.ShouldBe(IsolationLevel.Serializable);
        saved.DefaultSchema.ShouldBe("sales");
        saved.StartupScript.ShouldBe("SET work_mem = '64MB'");
        saved.KeepAliveSeconds.ShouldBe(60);
        saved.IdleDisconnectMinutes.ShouldBe(30);
        saved.IdleTransactionMinutes.ShouldBe(10);
        saved.ConnectTimeoutSeconds.ShouldBe(5);
        saved.QueryTimeoutSeconds.ShouldBe(120);
        saved.ConfirmScriptConnections.ShouldBeTrue();
        saved.SingleDatabase.ShouldBeTrue();
        saved.VisibleSchemas.ShouldBe(["sales", "public"]);
        saved.Properties.ShouldBe(new Dictionary<string, string>
        {
            ["search_path"] = "sales, public",
            ["target_session_attrs"] = "read-only",
            ["pgbouncer"] = "true",
            ["keepalives_idle"] = "30",
            ["application_name"] = "etl",
        }, ignoreOrder: true);
        saved.Hooks.ShouldBe(new ConnectionHooks { BeforeConnect = "echo before", AfterConnect = "echo after", BeforeDisconnect = "echo leaving", AfterDisconnect = "echo gone" });

        // Back to the defaults: the type's guard and transaction mode, the driver's property values.
        u.Pick("target_session_attrs", T("DataSource.DefaultChoice"));
        u.Check("pgbouncer", false);
        u.FillField("search_path", string.Empty);
        u.Tab("DataSource.TabOptions");
        u.Pick(T("DataSource.SafeMode"), T("DataSource.TypeDefault"));
        u.Pick(T("DataSource.TransactionMode"), T("DataSource.TypeDefault"));
        u.Click(T("DataSource.Save"));
        saved = h.Services.DataSources.All.Single();
        saved.SafeMode.ShouldBeNull();
        saved.TransactionMode.ShouldBeNull();
        saved.Properties.Keys.ShouldBe(["keepalives_idle", "application_name"], ignoreOrder: true);
    }
}

/// <summary>Shared profiles, saved passwords and launching DUDE again, end to end.</summary>
public class ConnectionServicesUiTests
{
    private static string Root() => Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));

    [AvaloniaFact]
    [Feature("CONN-0146", "CONN-0327", "CONN-0202")]
    public void Network_and_credential_profiles_are_managed_and_used_by_data_sources()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "orders");
        u.Click(T("DataSource.ManageProfiles"));
        var profiles = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionProfilesViewModel>();

        // A network profile: a jump host and a SOCKS proxy; secrets stay with each data source.
        u.Tab("Profiles.Network");
        u.Click(T("Profiles.AddNetwork"));
        u.FillField(T("Profiles.NetworkName"), "EU bastion");
        u.Click(T("Ssh.AddHop"));
        u.FillField(T("Ssh.Host"), "bastion.eu");
        u.FillField(T("Ssh.User"), "ops");
        u.TryFind<TextBox>(T("DataSource.SshSecret")).ShouldBeNull("a profile has no secrets of its own");
        u.Pick(T("Proxy.Kind"), nameof(ProxyKind.Socks5));
        u.FillField(T("Proxy.Host"), "socks.eu");
        u.TryFind<TextBox>(T("Proxy.Password")).ShouldBeNull();
        h.Screenshot("66-connection-profiles");
        u.Click(T("Profiles.SaveNetwork"));
        profiles.Status.ShouldBe(T("Profiles.Saved"));
        var network = store.NetworkProfiles.ShouldHaveSingleItem();
        network.Name.ShouldBe("EU bastion");
        network.Ssh.ShouldSatisfyAllConditions(s => s.Enabled.ShouldBeTrue(), s => s.Hops.Single().Host.ShouldBe("bastion.eu"));
        network.Proxy.Host.ShouldBe("socks.eu");

        // A second profile gets its own name; a name is required.
        u.Click(T("Profiles.AddNetwork"));
        store.NetworkProfiles.Select(p => p.Name).ShouldBe(["EU bastion", T("Profiles.NewNetwork")]);
        u.FillField(T("Profiles.NetworkName"), " ");
        u.Click(T("Profiles.SaveNetwork"));
        profiles.Status.ShouldBe(T("Profiles.NameRequired"));
        u.FillField(T("Ssh.Timeout"), "never");
        u.FillField(T("Profiles.NetworkName"), "Spare");
        u.Click(T("Profiles.SaveNetwork"));
        profiles.StatusIsError.ShouldBeTrue("a bad number is refused");
        u.Click(T("Profiles.DeleteNetwork"));
        u.Click("ConfirmYes");
        store.NetworkProfiles.ShouldHaveSingleItem().Name.ShouldBe("EU bastion");
        u.Click(u.Find<TextBlock>("EU bastion"));
        u.Find<TextBox>(T("Profiles.NetworkName")).Text.ShouldBe("EU bastion");

        // A credential profile.
        u.Tab("Profiles.Credentials");
        u.Click(T("Profiles.AddCredential"));
        u.FillField(T("Profiles.CredentialName"), "Read-only");
        u.FillField(T("Profiles.User"), "reader");
        u.Pick(T("Profiles.PasswordSource"), T("PasswordSource.Prompt"));
        u.Click(T("Profiles.SaveCredential"));
        store.CredentialProfiles.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            p => p.Name.ShouldBe("Read-only"), p => p.User.ShouldBe("reader"), p => p.PasswordSource.ShouldBe(PasswordSource.Prompt));
        u.FillField(T("Profiles.CredentialName"), " ");
        u.Click(T("Profiles.SaveCredential"));
        profiles.Status.ShouldBe(T("Profiles.NameRequired"));
        u.FillField(T("Profiles.CredentialName"), "Read-only");
        u.Click(u.Find<TextBlock>("Read-only"));

        // The data source uses both: its own user and SSH fields are then not editable.
        h.ViewModel.Factory.Show(editor);
        u.Tab("DataSource.TabGeneral");
        u.Pick(T("DataSource.CredentialProfile"), "Read-only");
        u.Find<TextBox>(T("DataSource.User")).IsEffectivelyEnabled.ShouldBeFalse();
        u.Tab("DataSource.TabSsh");
        u.Pick(T("DataSource.NetworkProfile"), "EU bastion");
        u.Find<TextBlock>(Dude.App.Localization.Loc.Instance.Format("DataSource.UsesNetworkProfile", "EU bastion")).ShouldNotBeNull();
        u.Find<CheckBox>(T("DataSource.SshUse")).IsEffectivelyEnabled.ShouldBeFalse();
        u.Click(T("DataSource.Save"));
        var source = store.All.ShouldHaveSingleItem();
        source.NetworkProfileId.ShouldBe(network.Id);
        source.CredentialProfileId.ShouldBe(store.CredentialProfiles.Single().Id);
        profiles.NetworkProfiles.Single().DataSources.ShouldBe(1);

        // The command palette opens the manager too.
        u.RunCommand("Cmd.ConnectionProfiles");
        h.ViewModel.Factory.ActiveDocument.ShouldBe(profiles);

        // The manager reopens with the session.
        h.ViewModel.Windows!.SaveSession();
        var restored = h.ViewModel.Windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        ((MainWindowViewModel)restored.DataContext!).Factory.OpenDocuments.OfType<ConnectionProfilesViewModel>().ShouldHaveSingleItem();
        restored.Close();

        // Deleting a profile leaves its settings on the data source.
        u.Tab("Profiles.Credentials");
        u.Click(T("Profiles.DeleteCredential"));
        u.Click("ConfirmNo");
        store.CredentialProfiles.ShouldHaveSingleItem();
        u.Click(T("Profiles.DeleteCredential"));
        u.Click("ConfirmYes");
        store.CredentialProfiles.ShouldBeEmpty();
        store.Find(source.Id)!.ShouldSatisfyAllConditions(s => s.CredentialProfileId.ShouldBeNull(), s => s.User.ShouldBe("reader"));
        u.Tab("Profiles.Network");
        u.Click(T("Profiles.DeleteNetwork"));
        u.Click("ConfirmYes");
        store.Find(source.Id)!.Ssh.Hops.Single().Host.ShouldBe("bastion.eu");
        h.ViewModel.Factory.Show(editor);
        u.Tab("DataSource.TabSsh");
        u.Find<ComboBox>(T("DataSource.NetworkProfile")).SelectedItem!.ToString().ShouldBe(T("DataSource.OwnSettings"));

    }

    [AvaloniaFact]
    [Feature("CONN-0031", "CONN-0322", "ADMN-0144", "CONN-0188", "CONN-0047")]
    public void Saved_passwords_survive_a_restart_and_can_be_locked_forgotten_and_reset()
    {
        var root = Root();
        try
        {
            Guid id;
            using (var h = new Harness(root: root))
            {
                var u = new User(h);
                u.NewDataSource(h);
                u.FillField(T("DataSource.Name"), "kept");
                u.FillField(T("DataSource.Password"), "forever-pw");
                u.Click(T("DataSource.Save"));
                id = h.Services.DataSources.All.Single().Id;
                h.Services.Vault.State.ShouldBe(Services.VaultState.Open);
            }

            using (var h = new Harness(root: root))
            {
                var u = new User(h);
                var source = h.Services.DataSources.Find(id)!;
                h.Services.Secrets.Get(source.SecretKey).ShouldBe("forever-pw", "the vault kept it across the restart");
                h.ViewModel.OpenDataSourceEditor(source);
                u.Find<TextBox>(T("DataSource.Password")).Text.ShouldBe("forever-pw");

                // Lock: saved passwords cannot be read; unlock (the keychain needs no password).
                u.RunCommand("Cmd.LockVault");
                h.Services.Secrets.Get(source.SecretKey).ShouldBeNull();
                u.RunCommand("Cmd.UnlockVault");
                h.Services.Secrets.Get(source.SecretKey).ShouldBe("forever-pw");

                // Passwords kept until restart are forgotten on request.
                h.Services.SessionSecrets.Set("datasource:x:password", "session-pw");
                u.RunCommand("Cmd.ForgetSessionPasswords");
                h.Services.SessionSecrets.Keys.ShouldBeEmpty();

                // Reset deletes every saved password, after asking.
                u.RunCommand("Cmd.ResetVault");
                u.Click("ConfirmNo");
                h.Services.Secrets.Get(source.SecretKey).ShouldBe("forever-pw");
                u.RunCommand("Cmd.ResetVault");
                u.Click("ConfirmYes");
                h.Services.Secrets.Get(source.SecretKey).ShouldBeNull();
                h.ViewModel.Toasts.ShouldContain(t => t.Message == T("Vault.ResetDone"));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0190", "ADMN-0022", "CONN-0322")]
    public void Without_a_keychain_a_master_password_protects_saved_passwords()
    {
        var root = Root();
        void NoKeychain(Services.AppServices s) => s.Vault.Protectors = TestKeychain.Protectors(s.Paths, keychain: false);
        try
        {
            Guid id;
            using (var h = new Harness(NoKeychain, root: root))
            {
                var u = new User(h);
                h.Services.Vault.State.ShouldBe(Services.VaultState.Locked, "nothing to unlock yet: no question at start-up");
                h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
                u.NewDataSource(h);
                u.FillField(T("DataSource.Name"), "guarded");
                u.FillField(T("DataSource.Password"), "db-pw");
                u.Click(T("DataSource.Save"));
                id = h.Services.DataSources.All.Single().Id;

                // The first saved password asks for a new master password, typed twice.
                h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Choose"));
                h.Screenshot("67-master-password");
                u.AnswerPrompt("master-1");
                h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Repeat"));
                u.AnswerPrompt("typo");
                h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Mismatch"));
                u.AnswerPrompt("master-1");
                u.AnswerPrompt("master-1");
                h.Services.Vault.State.ShouldBe(Services.VaultState.Open);
            }

            using (var h = new Harness(NoKeychain, root: root))
            {
                var u = new User(h);
                Harness.Pump();

                // At start-up the vault asks for its password; a wrong one is asked again.
                h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Enter"));
                u.AnswerPrompt("wrong");
                h.ViewModel.Prompt.Title.ShouldBe(T("Vault.Wrong"));
                u.AnswerPrompt("master-1");
                var source = h.Services.DataSources.Find(id)!;
                h.Services.Secrets.Get(source.SecretKey).ShouldBe("db-pw");

                // Lock, then cancel the unlock question: the passwords stay locked.
                u.RunCommand("Cmd.LockVault");
                u.RunCommand("Cmd.UnlockVault");
                u.Press(PhysicalKey.Escape);
                h.Services.Secrets.Get(source.SecretKey).ShouldBeNull();
                h.ViewModel.Toasts.ShouldContain(t => t.Message == T("Vault.StillLocked"));
                u.RunCommand("Cmd.UnlockVault");
                u.AnswerPrompt("master-1");
                h.Services.Secrets.Get(source.SecretKey).ShouldBe("db-pw");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaFact]
    [Feature("PLAT-0025")]
    public async Task A_second_launch_opens_its_workspace_and_files_in_the_running_window()
    {
        using var h = new Harness();
        var folder = Directory.CreateTempSubdirectory("dude-launch").FullName;
        try
        {
            var file = Path.Combine(folder, "report.sql");
            await File.WriteAllTextAsync(file, "SELECT 1;", TestContext.Current.CancellationToken);
            var instanceDir = Path.Combine(h.Root, "instance");
            using var primary = Core.Instance.SingleInstance.Acquire(instanceDir, []);
            h.ViewModel.AttachCommandLine(null, primary);
            h.Window.WindowState = WindowState.Minimized;

            // "dude --workspace <folder> report.sql" started from the folder, while DUDE runs.
            var args = Services.LaunchArguments.Absolute(["--workspace", ".", "report.sql"], folder);
            using (var second = Core.Instance.SingleInstance.Acquire(instanceDir, args))
            {
                second.IsPrimary.ShouldBeFalse();
            }

            await Until(() => h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Any(), "the file to open");
            h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single().Path.ShouldBe(file);
            h.Services.Workspaces.Current!.Directory.ShouldBe(folder);
            await Until(() => h.Window.WindowState == WindowState.Normal, "the window to come back");

            // Arguments that make no sense are reported.
            using (Core.Instance.SingleInstance.Acquire(instanceDir, ["--bogus"]))
            {
            }

            await Until(() => h.ViewModel.Toasts.Any(t => t.Title == T("CommandLine.Title")), "the warning");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

/// <summary>The data source editor against a real PostgreSQL server: password sources, what a console sees, housekeeping.</summary>
[Collection(PostgresUiCollection.Name)]
public class DataSourceEditorUiTests(PostgresUi pg)
{
    /// <summary>Fills the server fields of a new data source for the test server.</summary>
    private DataSourceEditorViewModel NewShop(Harness h, User u, string name)
    {
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), name);
        u.FillField(T("DataSource.Host"), pg.Host);
        u.FillField(T("DataSource.Port"), pg.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "dude");
        return editor;
    }

    private static async Task Test(User u, DataSourceEditorViewModel editor)
    {
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test");
    }

    [AvaloniaFact]
    [Feature("CONN-0211", "CONN-0093", "CONN-0134", "CONN-0320", "CONN-0044", "CONN-0019", "CONN-0048")]
    public async Task Every_password_source_connects()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = NewShop(h, u, "sources");

        // Asked every time: the password prompt opens on connect.
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Prompt"));
        u.TryFind<TextBox>(T("DataSource.Password")).ShouldBeNull("nothing to save");
        u.Click(T("DataSource.Test"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the password question");
        h.ViewModel.Prompt.IsSecret.ShouldBeTrue();
        u.AnswerPrompt(PostgresUi.Password);
        await Until(() => !editor.IsBusy, "the connection test");
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Diagnostics.ShouldNotBeNull().ShouldContain("PostgreSQL");
        u.Click(u.Find<TextBox>(T("DataSource.Diagnostics")));

        // No password: the server refuses.
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.None"));
        await Test(u, editor);
        editor.StatusIsError.ShouldBeTrue();

        // An environment variable.
        var variable = "DUDE_E2E_PW_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Environment.SetEnvironmentVariable(variable, PostgresUi.Password);
        try
        {
            u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Environment"));
            u.FillField(T("DataSource.PasswordVariable"), variable);
            await Test(u, editor);
            editor.StatusIsError.ShouldBeFalse(editor.Status);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        // The output of a command.
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Command"));
        u.FillField(T("DataSource.PasswordCommand"), $"echo {PostgresUi.Password}");
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        // The pgpass file (PGPASSFILE points at it).
        var pgpass = Path.Combine(h.Root, "pgpass");
        await File.WriteAllTextAsync(pgpass, $"{pg.Host}:{pg.Port}:shop:dude:{PostgresUi.Password}\n", TestContext.Current.CancellationToken);
        var previous = Environment.GetEnvironmentVariable("PGPASSFILE");
        Environment.SetEnvironmentVariable("PGPASSFILE", pgpass);
        try
        {
            u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.PgPass"));
            u.Find<TextBlock>(T("DataSource.PgPassHint")).ShouldNotBeNull();
            h.Screenshot("68-data-source-pgpass");
            await Test(u, editor);
            editor.StatusIsError.ShouldBeFalse(editor.Status);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PGPASSFILE", previous);
        }

        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().ShouldSatisfyAllConditions(
            s => s.PasswordSource.ShouldBe(PasswordSource.PgPass),
            s => s.PasswordCommand.ShouldBe($"echo {PostgresUi.Password}"));
    }

    [AvaloniaFact]
    [Feature("CONN-0061", "CONN-0133", "CONN-0255", "CONN-0062", "ADMN-0019", "ADMN-0151", "CONN-0110")]
    public async Task Default_schema_startup_script_and_read_only_take_effect_in_a_console()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = NewShop(h, u, "Shop E2E");
        u.FillField(T("DataSource.Password"), PostgresUi.Password);
        u.Tab("DataSource.TabOptions");
        u.FillField(T("DataSource.DefaultSchema"), "sales");
        u.FillField(T("DataSource.Startup"), "SET application_name = 'dude-e2e-startup'");
        u.Click(T("DataSource.Save"));
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        async Task<QueryConsoleViewModel> RunInConsole(string sql)
        {
            u.Click(u.TreeRow("Shop E2E"));
            u.Click(u.Find<Button>(T("Explorer.Console")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            u.TypeInto(u.Find<Control>(T("Console.Editor")), sql);
            u.Click(u.Find<Button>(T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Output.Count > 0, "the script to run");
            return console;
        }

        var console = await RunInConsole("SELECT current_schema(), current_setting('application_name');");
        var row = console.Results.ShouldHaveSingleItem().Rows.ShouldHaveSingleItem();
        row[0].ShouldBe("sales");
        row[1].ShouldBe("dude-e2e-startup");

        // Read-only: statements that change anything are not run.
        h.ViewModel.Factory.Show(editor);
        u.Tab("DataSource.TabOptions");
        u.Check(T("DataSource.ReadOnly"));
        u.Click(T("DataSource.Save"));
        var refused = await RunInConsole("CREATE TABLE e2e_read_only_probe (id int);");
        refused.Output.ShouldContain(line => line.Contains("read-only", StringComparison.OrdinalIgnoreCase));
        await using var check = new Npgsql.NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Database=shop;Username=dude;Password={PostgresUi.Password};Pooling=false");
        await check.OpenAsync(TestContext.Current.CancellationToken);
        await using var exists = new Npgsql.NpgsqlCommand("SELECT to_regclass('sales.e2e_read_only_probe') IS NOT NULL", check);
        ((bool)(await exists.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("CONN-0060", "CONN-0130", "CONN-0127", "EXEC-0102", "CONN-0132", "ADMN-0008")]
    public async Task Connection_housekeeping_runs_on_a_timer_and_reports_what_it_did()
    {
        using var h = new Harness();
        var store = h.Services.DataSources;
        var idle = pg.Add(h, "idle");
        store.Save(store.Find(idle.Id)! with { IdleDisconnectMinutes = 15 });
        var lost = pg.Add(h, "lost");
        store.Save(store.Find(lost.Id)! with { KeepAliveSeconds = 1, StartupScript = "SET application_name = 'dude-e2e-lost'" });
        var forgotten = pg.Add(h, "forgotten");
        store.Save(store.Find(forgotten.Id)! with { IdleTransactionMinutes = 10, TransactionMode = TransactionMode.Manual });

        var connections = new Dictionary<string, Connection>();
        foreach (var source in store.All)
        {
            connections[source.Name] = await h.Services.Connections.OpenAsync(source, store, cancellationToken: TestContext.Current.CancellationToken);
        }

        await connections["forgotten"].Session.ExecuteAsync("SELECT 1", cancellationToken: TestContext.Current.CancellationToken).CountAsync(TestContext.Current.CancellationToken);
        connections["forgotten"].Session.TransactionStatus.ShouldNotBe(TransactionStatus.Idle);

        // The server drops the "lost" session.
        await using (var admin = new Npgsql.NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Database=shop;Username=dude;Password={PostgresUi.Password};Pooling=false"))
        {
            await admin.OpenAsync(TestContext.Current.CancellationToken);
            await using var kill = new Npgsql.NpgsqlCommand("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'dude-e2e-lost'", admin);
            await kill.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var start = DateTimeOffset.UtcNow;
        var offset = TimeSpan.FromMinutes(6);
        var monitor = h.Services.Monitor;
        monitor.Clock = () => start + offset;
        monitor.Interval = TimeSpan.FromMilliseconds(100);
        monitor.Start();
        monitor.IsRunning.ShouldBeTrue();

        bool Toast(string source, string key) => h.ViewModel.Toasts.Any(t => t.Title == source && t.Message == T(key));
        await Until(() => Toast("lost", "Monitor.Lost"), "the lost connection to be reported");
        await Until(() => !h.Services.Connections.Open.Contains(connections["lost"]), "the dead session to be closed");
        await Until(() => Toast("forgotten", "Monitor.IdleTransactionWarning"), "the idle transaction warning");
        h.Screenshot("69-connection-housekeeping");
        await monitor.TickAsync(); // another round warns no more
        Harness.Pump();
        h.ViewModel.Toasts.Count(t => t.Title == "forgotten" && t.Message == T("Monitor.IdleTransactionWarning")).ShouldBe(1);

        offset = TimeSpan.FromMinutes(16);
        await Until(() => Toast("forgotten", "Monitor.IdleTransactionRolledBack"), "the rollback");
        await Until(() => Toast("idle", "Monitor.IdleDisconnect"), "the idle disconnect");
        h.Services.Connections.Open.ShouldNotContain(connections["idle"]);
        monitor.Stop();
        monitor.IsRunning.ShouldBeFalse();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public void A_boolean_driver_property_saves_only_a_value_that_differs_from_its_default()
    {
        foreach (var (fallback, on) in new[] { ("true", true), ("false", false), ("maybe", false), ((string?)null, false) })
        {
            var item = new DriverPropertyItem(new DriverProperty("p", DriverPropertyType.Boolean, fallback, "d"), null);
            item.IsChecked.ShouldBe(on);
            item.Effective.ShouldBeNull("the default");
            item.IsChecked = !on;
            item.Effective.ShouldBe(on ? "false" : "true");
        }
    }
}
