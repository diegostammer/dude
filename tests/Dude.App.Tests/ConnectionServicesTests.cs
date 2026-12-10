using System.Buffers.Binary;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;
using PasswordStorage = Dude.Core.Settings.PasswordStorage;

namespace Dude.App.Tests;

/// <summary>The corners of the connection services and editors that the end-to-end tests do not reach.</summary>
public class ConnectionServicesTests
{
    /// <summary>Services over a throw-away folder, without a window.</summary>
    private sealed class Services : IDisposable
    {
        public Services(bool keychain = true)
        {
            Root = Path.Combine(Path.GetTempPath(), "dude-unit-tests", Guid.NewGuid().ToString("N"));
            Paths = AppPaths.Resolve(new HostPlatform(), Root);
            App = new AppServices(Paths, new HostPlatform(), "test");
            App.Vault.Protectors = TestKeychain.Protectors(Paths, keychain);
        }

        public string Root { get; }

        public AppPaths Paths { get; }

        public AppServices App { get; }

        public void Dispose()
        {
            App.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    /// <summary>A key protector that is never available.</summary>
    private sealed class Unavailable : IKeyProtector
    {
        public string Name => "none";

        public bool IsAvailable => false;

        public byte[]? LoadKey() => null;

        public void StoreKey(byte[] key)
        {
        }

        public void DeleteKey()
        {
        }
    }

    [Fact]
    [Feature("CONN-0188", "CONN-0047")]
    public void The_vault_follows_the_password_storage_setting()
    {
        using var s = new Services();
        var storage = PasswordStorage.OsKeychain;
        var vault = new PasswordVault(s.Paths, new HostPlatform(), () => storage) { Protectors = TestKeychain.Protectors(s.Paths) };
        var changes = 0;
        vault.StateChanged += (_, _) => changes++;
        var asked = 0;
        vault.MasterPasswordNeeded += (_, _) => asked++;

        // Locked: secrets wait in memory.
        vault.Keys.ShouldBeEmpty();
        vault.Set("a", "1");
        vault.Keys.ShouldBe(["a"]);
        vault.Persists.ShouldBeTrue();

        // The keychain opens the vault and takes what waited.
        vault.TryOpen().ShouldBeTrue();
        vault.State.ShouldBe(VaultState.Open);
        vault.Get("a").ShouldBe("1");
        vault.Exists.ShouldBeTrue();
        vault.Delete("a").ShouldBeTrue();
        vault.Delete("a").ShouldBeFalse();
        vault.Set("a", "1");
        vault.StorageChanged();
        vault.State.ShouldBe(VaultState.Open, "nothing changed");

        // To a master password: the secrets wait for a new master password.
        storage = PasswordStorage.MasterPassword;
        vault.StorageChanged();
        vault.State.ShouldBe(VaultState.Locked);
        asked.ShouldBe(1);
        vault.Get("a").ShouldBe("1");
        vault.Unlock("master").ShouldBeTrue();
        vault.Get("a").ShouldBe("1");

        // Not saving: secrets stay for the session only; back to the keychain they are saved again.
        storage = PasswordStorage.DoNotSave;
        vault.StorageChanged();
        vault.State.ShouldBe(VaultState.NotSaving);
        vault.Persists.ShouldBeFalse();
        vault.Get("a").ShouldBe("1");
        vault.Set("b", "2");
        storage = PasswordStorage.OsKeychain;
        vault.StorageChanged();
        vault.State.ShouldBe(VaultState.Open);
        vault.Keys.ShouldBe(["a", "b"], ignoreOrder: true);
        changes.ShouldBeGreaterThan(4);

        // A keychain that cannot delete its key (gone meanwhile) does not stop a change.
        vault.Protectors = (kind, password) => kind == PasswordStorage.OsKeychain ? null : TestKeychain.Protectors(s.Paths)(kind, password);
        storage = PasswordStorage.DoNotSave;
        vault.StorageChanged();
        vault.State.ShouldBe(VaultState.NotSaving);
        vault.NeedsMasterPassword.ShouldBeFalse();
        vault.Reset();
        vault.Keys.ShouldBeEmpty();
        Should.Throw<ArgumentException>(() => vault.Unlock(string.Empty));

        // Nobody listening for the master-password question: secrets just wait.
        var quiet = new PasswordVault(s.Paths, new HostPlatform(), () => storage) { Protectors = TestKeychain.Protectors(s.Paths, keychain: false) };
        storage = PasswordStorage.OsKeychain;
        quiet.Set("x", "1");
        quiet.TryOpen().ShouldBeFalse();
        storage = PasswordStorage.DoNotSave;
        quiet.StorageChanged();
        storage = PasswordStorage.MasterPassword;
        quiet.StorageChanged();
        quiet.Get("x").ShouldBe("1");
    }

    [Fact]
    [Feature("CONN-0188")]
    public void A_secret_saved_before_the_first_master_password_asks_for_one_when_someone_listens()
    {
        using var s = new Services();
        var vault = new PasswordVault(s.Paths, new HostPlatform(), () => PasswordStorage.MasterPassword) { Protectors = TestKeychain.Protectors(s.Paths) };
        vault.Set("a", "1"); // nobody listens yet
        var asked = 0;
        vault.MasterPasswordNeeded += (_, _) => asked++;
        vault.Set("b", "2");
        asked.ShouldBe(1);
        vault.Get("a").ShouldBe("1");
    }

    [Fact]
    [Feature("CONN-0190")]
    public void A_vault_that_cannot_open_says_why_and_stops_asking()
    {
        using var s = new Services();
        var vault = new PasswordVault(s.Paths, new HostPlatform(), () => PasswordStorage.OsKeychain) { Protectors = TestKeychain.Protectors(s.Paths) };
        vault.TryOpen().ShouldBeTrue();
        vault.Set("a", "1");

        // The key went missing: the vault cannot be read until it is reset.
        File.Delete(Path.Combine(s.Paths.Config, "test-keychain.key"));
        var again = new PasswordVault(s.Paths, new HostPlatform(), () => PasswordStorage.OsKeychain) { Protectors = TestKeychain.Protectors(s.Paths) };
        var asked = 0;
        again.MasterPasswordNeeded += (_, _) => asked++;
        again.TryOpen().ShouldBeFalse();
        again.Problem.ShouldNotBeNull().ShouldContain("key is missing");
        again.Set("b", "2");
        asked.ShouldBe(0);
        again.StorageChanged();
        asked.ShouldBe(0);

        // A protector that is not available also leaves it locked, with the reason.
        var unavailable = new PasswordVault(s.Paths, new HostPlatform(), () => PasswordStorage.OsKeychain) { Protectors = (_, _) => new Unavailable() };
        unavailable.TryOpen().ShouldBeFalse();
        unavailable.Problem.ShouldNotBeNull().ShouldContain("not available");

        // A wrong master password is just wrong.
        var master = new PasswordVault(s.Paths, new HostPlatform(), () => PasswordStorage.MasterPassword) { Protectors = TestKeychain.Protectors(s.Paths) };
        again.Reset();
        master.Unlock("first").ShouldBeTrue();
        var locked = new PasswordVault(s.Paths, new HostPlatform(), () => PasswordStorage.MasterPassword) { Protectors = TestKeychain.Protectors(s.Paths) };
        locked.Unlock("second").ShouldBeFalse();
        locked.Problem.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => new PasswordVault(null!, new HostPlatform(), () => PasswordStorage.OsKeychain));
    }

    [AvaloniaFact]
    [Feature("ADMN-0038")]
    public void Host_keys_are_saved_only_when_trusted_and_on_the_hop_they_belong_to()
    {
        using var s = new Services();
        var app = s.App;
        var store = app.DataSources;
        var own = store.Save(new DataSource { Name = "own", Ssh = new SshSettings { Enabled = true, Hops = [new SshHop { Host = "a" }, new SshHop { Host = "b", HostKeyFingerprint = "SHA256:known" }] } });
        var profile = store.SaveNetworkProfile(new NetworkProfile { Name = "p", Ssh = new SshSettings { Enabled = true, Hops = [new SshHop { Host = "c" }] } });
        var shared = store.Save(new DataSource { Name = "shared", NetworkProfileId = profile.Id });
        var remembered = new List<HostKeyRemembered>();
        var trust = true;
        app.TrustHostKey = (_, _) => trust;
        var connections = app.Connections;

        // Seen, then trusted: saved on the data source.
        connections.HostKeySeen!(own, 0, "SHA256:one");
        connections.HostKeySeen(own, 1, "SHA256:ignored-known"); // a hop with a fingerprint is checked, not saved
        connections.HostKeySeen(own, 5, "SHA256:no-such-hop");
        connections.TrustNewHostKey("a", "SHA256:one").ShouldBeTrue();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        store.Find(own.Id)!.Ssh.Hops[0].HostKeyFingerprint.ShouldBe("SHA256:one");
        connections.TrustNewHostKey("x", "SHA256:never-seen").ShouldBeTrue();

        // Refused: nothing saved.
        connections.HostKeySeen(shared, 0, "SHA256:two");
        trust = false;
        connections.TrustNewHostKey("c", "SHA256:two").ShouldBeFalse();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        store.NetworkProfile(profile.Id)!.Ssh.Hops[0].HostKeyFingerprint.ShouldBeNull();

        // A shared profile's hop is saved on the profile; a data source not saved yet is only reported.
        app.HostKeyRemembered += (_, seen) => remembered.Add(seen);
        app.RememberHostKey(shared, 0, "SHA256:three");
        store.NetworkProfile(profile.Id)!.Ssh.Hops[0].HostKeyFingerprint.ShouldBe("SHA256:three");
        var unsaved = new DataSource { Name = "new" };
        app.RememberHostKey(unsaved, 0, "SHA256:four");
        store.Find(unsaved.Id).ShouldBeNull();
        remembered.Select(r => r.Fingerprint).ShouldBe(["SHA256:three", "SHA256:four"]);
        Should.Throw<ArgumentNullException>(() => app.RememberHostKey(null!, 0, "x"));

        // Replacing the secret store rebuilds the connection manager on it (in the open workspace).
        app.Workspaces.Create(Path.Combine(s.Root, "ws"), "ws");
        var secrets = new SessionSecretStore();
        app.Secrets = secrets;
        app.Secrets.ShouldBeOfType<RestrictedSecretStore>().Inner.ShouldBe(secrets);
        app.Connections.ShouldNotBe(connections);
    }

    [AvaloniaFact]
    [Feature("CONN-0211")]
    public async Task Without_a_window_nobody_can_be_asked_for_a_password()
    {
        using var s = new Services();
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); // a server that answers
        listener.Start();
        var source = s.App.DataSources.Save(new DataSource { Name = "asks", Host = "127.0.0.1", Port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port, PasswordSource = PasswordSource.Prompt });
        var e = await Should.ThrowAsync<ConnectionException>(() => s.App.Connections.OpenAsync(source, s.App.DataSources, cancellationToken: TestContext.Current.CancellationToken));
        e.Message.ShouldContain("cancelled");
    }

    [AvaloniaFact]
    [Feature("CONN-0060")]
    public async Task The_monitor_follows_a_rebuilt_connection_manager_and_reports_failures()
    {
        using var s = new Services();
        var monitor = s.App.Monitor;
        monitor.IsRunning.ShouldBeFalse();
        await monitor.TickAsync();
        s.App.Secrets = new SessionSecretStore();
        await monitor.TickAsync();
        monitor.Start();
        monitor.IsRunning.ShouldBeTrue();
        monitor.Stop();
        Should.Throw<ArgumentNullException>(() => new ConnectionMonitor(null!));
    }

    [Fact]
    [Feature("PLAT-0025")]
    public void Paths_handed_to_the_running_instance_are_made_absolute()
    {
        var cwd = Path.GetFullPath(Path.GetTempPath());
        LaunchArguments.Absolute(["a.sql", "--config-dir", "conf", "--lang", "de", "--log-level", "Debug", "--screenshot", "s.png", "--workspace", "ws", "--new-instance", "--diagram", "Orders", "--export-png", "o.png"], cwd)
            .ShouldBe([Path.Combine(cwd, "a.sql"), "--config-dir", "conf", "--lang", "de", "--log-level", "Debug", "--screenshot", "s.png", "--workspace", Path.Combine(cwd, "ws"), "--new-instance",
                "--diagram", "Orders", "--export-png", Path.Combine(cwd, "o.png")]);
        Should.Throw<ArgumentNullException>(() => LaunchArguments.Absolute(null!, cwd));
    }

    /// <summary>An SSH agent that answers every request with one prepared reply.</summary>
    private sealed class AgentStream(byte[] reply) : Stream
    {
        private readonly MemoryStream _reply = new([.. BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness((uint)reply.Length)), .. reply]);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _reply.Length;

        public override long Position { get => _reply.Position; set => _reply.Position = value; }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _reply.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
        }
    }

    private static string Loc(string key, params object[] args) => Localization.Loc.Instance.Format(key, args);

    private static byte[] SshString(byte[] value) => [.. BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness((uint)value.Length)), .. value];

    [AvaloniaFact]
    [Feature("CONN-0068", "CONN-0028", "CONN-0071")]
    public void The_ssh_form_lists_agent_keys_explains_config_hosts_and_checks_its_numbers()
    {
        using var s = new Services();
        var form = new NetworkSettingsEditor(s.App, editsSecrets: true);
        byte[] key = [.. SshString(Encoding.ASCII.GetBytes("ssh-ed25519")), .. SshString([1, 2, 3])];
        byte[] one = [12, 0, 0, 0, 1, .. SshString(key), .. SshString(Encoding.UTF8.GetBytes("laptop"))];
        s.App.SshAgent = new SshAgent(() => new AgentStream(one));
        form.AgentKeys.ShouldBe(Loc("Ssh.AgentKeys", "laptop (ssh-ed25519)"));
        s.App.SshAgent = new SshAgent(() => new AgentStream([12, 0, 0, 0, 0]));
        form.AgentKeys.ShouldBe(T("Ssh.AgentEmpty"));
        s.App.SshAgent = new SshAgent(() => new AgentStream([5]));
        form.AgentKeys.ShouldBe(T("Ssh.NoAgent"));

        // An alias with only a host name; a host that is no alias; no selection.
        s.App.SshConfig = new SshConfig("Host short\n  HostName 10.1.1.1\nHost named\n  User bob\n");
        form.SshConfigHint.ShouldBeNull();
        form.AddHop();
        form.SelectedHop!.Host = "short";
        form.SshConfigHint.ShouldBe(Loc("Ssh.FromConfig", "10.1.1.1:22"));
        form.SelectedHop.Host = "named";
        form.SshConfigHint.ShouldBe(Loc("Ssh.FromConfig", "bob@named:22"));
        form.SelectedHop.Host = "elsewhere";
        form.SshConfigHint.ShouldBeNull();
        form.SelectedHop.Label.ShouldBe("elsewhere:22");
        form.SelectedHop.User = "me";
        form.SelectedHop.Label.ShouldBe("me@elsewhere:22");

        // Hops: changes of another hop, removing the last one, forgetting with none selected.
        form.AddHop();
        form.Hops[0].Host = "first";
        form.Hops[1].User = "x";
        form.SelectedHop = null;
        form.RemoveHop();
        form.ForgetHostKey();
        form.SelectedHop = form.Hops[1];
        form.RemoveHop();
        form.SelectedHop.ShouldBe(form.Hops[0]);
        form.RemoveHop();
        form.SelectedHop.ShouldBeNull();
        form.TunnelTemplate = form.TunnelTemplates[0];
        form.TunnelTemplate = null;
        form.TunnelCommandText.ShouldStartWith("kubectl");

        // Every number is checked; a hop's port too.
        var errors = new List<string>();
        form.AddHop();
        form.SelectedHop!.Host = "h";
        form.SelectedHop.Port = "x";
        form.Build(errors.Add).ShouldBeNull();
        form.SelectedHop.Port = "22";
        foreach (var (set, label) in new (Action<string>, string)[]
        {
            (v => form.KeepAlive = v, "Ssh.KeepAlive"), (v => form.LocalPort = v, "Ssh.LocalPort"), (v => form.TunnelTimeout = v, "Tunnel.Timeout"),
        })
        {
            set("-5");
            form.Build(errors.Add).ShouldBeNull();
            errors[^1].ShouldContain(T(label));
            set("1");
        }

        form.Build(errors.Add).ShouldNotBeNull();
        errors.Count.ShouldBe(4);
        NetworkSettingsEditor.Number(null, "Ssh.Timeout", errors.Add).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => form.Build(null!));
        Should.Throw<ArgumentNullException>(() => form.StoreSecrets(null!));
        Should.Throw<ArgumentNullException>(() => form.Load(null!, new(), new()));
        Should.Throw<ArgumentNullException>(() => form.Load(new(), null!, new()));
        Should.Throw<ArgumentNullException>(() => form.Load(new(), new(), null!));
    }

    /// <summary>PostgreSQL's driver with a boolean property that defaults to true and URLs without an application name.</summary>
    private sealed class OddDriver : IDriver
    {
        public DriverInfo Info { get; } = Drivers.PostgreSql.PostgresDriver.Instance.Info with
        {
            Properties = [new DriverProperty("fast", DriverPropertyType.Boolean, "true", "Go fast")],
        };

        public Sdk.Dialects.SqlDialect Dialect => Drivers.PostgreSql.PostgresDriver.Instance.Dialect;

        public ConnectionSettings ParseUrl(string url) => url.Contains("socket-without-path", StringComparison.Ordinal)
            ? new ConnectionSettings { DriverId = "postgresql", Transport = Transport.Socket, SocketPath = null }
            : Drivers.PostgreSql.PostgresDriver.Instance.ParseUrl(url) with { ApplicationName = null };

        public string BuildUrl(ConnectionSettings settings) => "odd://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [AvaloniaFact]
    [Feature("CONN-0175", "CONN-0046", "CONN-0033")]
    public void The_editor_handles_unusual_sources_urls_and_properties()
    {
        using var s = new Services();
        s.App.Drivers.Register(new OddDriver());
        var store = s.App.DataSources;
        var source = store.Save(new DataSource
        {
            Name = "odd",
            Transport = Transport.Socket,
            SocketPath = null,
            Host = "fallback",
            CredentialProfileId = Guid.NewGuid(),
            NetworkProfileId = Guid.NewGuid(),
            Tls = new TlsSettings { MinimumProtocol = "1.1" },
            Properties = new(StringComparer.OrdinalIgnoreCase) { ["fast"] = "false" },
        });
        var editor = new DataSourceEditorViewModel(s.App, source);
        editor.Host.ShouldBe("fallback");
        editor.CredentialProfile.Value.ShouldBeNull("an unknown profile falls back to the data source's own");
        editor.NetworkProfile.Value.ShouldBeNull();
        editor.TlsVersion.Value.ShouldBeNull();
        var fast = editor.DriverProperties.Single();
        fast.Description.ShouldBe("Go fast");
        fast.Effective.ShouldBe("false");
        fast.IsChecked = true;
        fast.Effective.ShouldBeNull("the default");
        new DriverPropertyItem(new DriverProperty("odd", DriverPropertyType.Boolean, "maybe", "d"), null).ShouldSatisfyAllConditions(
            i => i.IsChecked.ShouldBeFalse(), i => i.Effective.ShouldBeNull());

        // Nobody listens: the actions still work.
        editor.ManageTypes();
        editor.ManageProfiles();
        editor.CopyUrl();
        editor.Status.ShouldBe(T("DataSource.UrlCopied"));
        editor.Save();
        editor.Status.ShouldBe(T("DataSource.Saved"));
        editor.KeepAlive = "x";
        editor.ConnectionUrl().ShouldBeNull();
        editor.KeepAlive = "300";

        // A socket URL without a port or a socket folder; a URL without an application name.
        editor.Url = "postgresql:///shop?host=/run/postgresql";
        editor.Host.ShouldBe("/run/postgresql");
        editor.Port.ShouldBeEmpty();
        editor.Properties.ShouldBeEmpty();
        editor.Url = "postgresql://socket-without-path";
        editor.Host.ShouldBe("/run/postgresql", "a socket URL without a folder keeps the host");

        // Host keys of other data sources, of a shared profile or of a missing hop change nothing.
        editor.Network.AddHop();
        editor.Network.SelectedHop!.Host = "bastion";
        s.App.RememberHostKey(new DataSource { Name = "other" }, 0, "SHA256:other");
        s.App.RememberHostKey(source, 3, "SHA256:missing");
        editor.Network.SelectedHop.Fingerprint.ShouldBeNull();
        var profile = store.SaveNetworkProfile(new NetworkProfile { Name = "shared" });
        editor.NetworkProfile = editor.NetworkProfiles.Single(p => p.Value == profile.Id);
        s.App.RememberHostKey(source with { NetworkProfileId = null }, 0, "SHA256:shared");
        editor.Network.SelectedHop.Fingerprint.ShouldBeNull();
        editor.NetworkProfile = editor.NetworkProfiles[0];
        s.App.RememberHostKey(source with { NetworkProfileId = null }, 0, "SHA256:own");
        editor.Network.SelectedHop.Fingerprint.ShouldBe("SHA256:own");
    }

    [AvaloniaFact]
    [Feature("CONN-0146", "CONN-0327")]
    public async Task The_profiles_manager_without_selection_or_questions()
    {
        using var s = new Services();
        var profiles = new ConnectionProfilesViewModel(s.App);
        profiles.TabIcon.ShouldBe("Network");
        profiles.AskPath.ShouldBeNull();
        profiles.SaveNetwork();
        profiles.SaveCredential();
        profiles.Status.ShouldBeNull("nothing selected, nothing saved");

        // Profiles deleted elsewhere are not saved again.
        profiles.AddNetwork();
        profiles.AddCredential();
        profiles.AddCredential();
        profiles.CredentialProfiles.Select(p => p.Name).ShouldBe([T("Profiles.NewCredential"), T("Profiles.NewCredential") + " (2)"]);
        var network = profiles.SelectedNetwork!;
        var credential = profiles.SelectedCredential!;
        s.App.DataSources.RemoveNetworkProfile(network.Id);
        s.App.DataSources.RemoveCredentialProfile(credential.Id);
        profiles.SelectedNetwork = network;
        profiles.SelectedCredential = credential;
        profiles.SaveNetwork();
        profiles.SaveCredential();
        s.App.DataSources.NetworkProfiles.ShouldBeEmpty();

        // Without a confirmation, deleting just deletes.
        profiles.SelectedCredential = profiles.CredentialProfiles.Single();
        await profiles.DeleteCredential();
        s.App.DataSources.CredentialProfiles.ShouldBeEmpty();
        profiles.SelectedNetwork = null;
        await profiles.DeleteNetwork();
        profiles.SelectedCredential = null;
        await profiles.DeleteCredential();
    }

    [AvaloniaFact]
    [Feature("CONN-0119", "CONN-0083", "CONN-0045", "CONN-0315", "CONN-0126")]
    public async Task Connectivity_view_models_without_listeners_or_selection()
    {
        using var s = new Services();

        // The catalog and the explorer with nobody listening, nothing selected.
        new ConnectionCatalogViewModel(s.App).Choose(ConnectionCatalogViewModel.Presets[0]);
        var listened = new ConnectionCatalogViewModel(s.App);
        DataSource? chosen = null;
        listened.Chosen += (_, source) => chosen = source;
        listened.Choose(ConnectionCatalogViewModel.Presets[0]);
        chosen.ShouldNotBeNull().Name.ShouldBe(ConnectionCatalogViewModel.Presets[0].Name);
        Should.Throw<ArgumentNullException>(() => new ConnectionCatalogViewModel(s.App).Choose(null!));
        var explorer = new ExplorerToolViewModel(s.App);
        explorer.OpenCatalog();
        explorer.OpenInNewWindow();
        await explorer.Connect();
        await explorer.Disconnect();
        await explorer.Reconnect();
        await explorer.ChangePassword();
        explorer.ManageConnectionTypes();
        new ProblemItem("text").ShouldSatisfyAllConditions(p => p.HasFix.ShouldBeFalse(), p => p.FixLabel.ShouldBeNull());
        new ProblemItem("text").Fix();
        new MainWindowViewModel(s.App).OpenInNewWindow(new DataSource { Name = "nowhere" });

        // The editor: no choice resets to the fields; a libpq string is read by the data source's own driver; a bad URL keeps its text.
        var editor = new DataSourceEditorViewModel(s.App, null);
        editor.ConnectBy = null!;
        editor.UsesUrl.ShouldBeFalse();
        editor.UsesUrl = true;
        editor.DatabaseUrl = "host=db dbname=shop";
        editor.HasProblems.ShouldBeFalse();
        editor.DatabaseUrl = "postgresql://h:bad/x";
        editor.Build()!.Url.ShouldBe("postgresql://h:bad/x");

        // Found databases: details without user or port; reopened from a file.
        var item = new FoundDatabaseItem(new FoundDatabase(new DataSource { Name = "x", Host = "h", Database = "d" }, "here"));
        item.Detail.ShouldBe("h/d · here");
        var file = Path.Combine(s.Root, ".env");
        await File.WriteAllTextAsync(file, "DATABASE_URL=postgresql://u@h:5433/d\n", TestContext.Current.CancellationToken);
        var found = new FoundDatabasesViewModel(s.App, string.Empty, []);
        found.RestoreState(new Dictionary<string, string>());
        found.Items.ShouldBeEmpty();
        found.RestoreState(new Dictionary<string, string> { ["where"] = file });
        found.Items.Single().Detail.ShouldBe("u@h:5433/d · .env");
        found.ObjectKey.ShouldBe(found.Id);
        Should.Throw<ArgumentNullException>(() => found.RestoreState(null!));

        // The multiple-choice question: a second question answers the first with "cancel"; Escape cancels.
        var choice = new ChoiceViewModel();
        choice.Choose("nothing asked");
        var first = choice.AskAsync("t", "m", ["A", "B", "Cancel"]);
        var second = choice.AskAsync("t", "m", ["C", "Stop"]);
        (await first).ShouldBe(2);
        choice.Cancel();
        (await second).ShouldBe(1);
        choice.IsOpen.ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => choice.AskAsync("t", "m", null!));
    }

    [AvaloniaFact]
    [Feature("CONN-0043", "CONN-0064", "CONN-0079", "CONN-0155", "CONN-0193", "CONN-0259", "CONN-0138")]
    public async Task Connectivity_round_three_view_models_handle_every_case()
    {
        using var s = new Services();
        s.App.Drivers.Register(new FakeDriver());

        // The editor: templates added and removed, a driver change carrying typed properties over, files moved only into an empty folder.
        var source = s.App.DataSources.Save(new DataSource { Name = "e", SessionTemplates = [new SessionTemplate { Name = "kept" }] });
        var editor = new DataSourceEditorViewModel(s.App, source);
        editor.SessionTemplates.Single().Name.ShouldBe("kept");
        editor.AddSessionTemplate();
        editor.RemoveSessionTemplate(editor.SessionTemplates[1]);
        editor.SessionTemplates.Count.ShouldBe(1);
        editor.DriverProperties.First(p => p.IsText).Value = "on";
        var typed = editor.DriverProperties.First(p => p.IsText).Name;
        editor.DriverChoice = editor.Drivers.Single(d => d.Value == "fakedb");
        editor.Properties.ShouldContain(typed + "=on");
        editor.DriverChoice = editor.Drivers.Single(d => d.Value == "postgresql");
        var from = s.App.FilesFolderOf(source);
        Directory.CreateDirectory(from);
        File.WriteAllText(Path.Combine(from, "a.sql"), "x");
        var busy = Path.Combine(s.Root, "busy");
        Directory.CreateDirectory(busy);
        File.WriteAllText(Path.Combine(busy, "other.sql"), "y");
        editor.FilesFolder = busy;
        editor.Save();
        File.Exists(Path.Combine(from, "a.sql")).ShouldBeTrue("a folder that holds files already is not filled");
        var empty = Path.Combine(s.Root, "empty");
        Directory.CreateDirectory(empty);
        editor.FilesFolder = empty;
        editor.Save();
        File.Exists(Path.Combine(empty, "other.sql")).ShouldBeTrue("the files move from the folder used until now");
        editor.Save(); // the same folder: nothing to move
        File.Exists(Path.Combine(empty, "other.sql")).ShouldBeTrue();
        var fresh = Path.Combine(s.Root, "fresh");
        editor.FilesFolder = fresh;
        editor.Save();
        File.Exists(Path.Combine(fresh, "other.sql")).ShouldBeTrue("a folder that does not exist yet is made");
        Directory.Delete(fresh, recursive: true);
        var later = Path.Combine(s.Root, "later");
        editor.FilesFolder = later;
        editor.Save();
        Directory.Exists(later).ShouldBeFalse("nothing to move from a folder that is gone");
        editor.UsesUrl = true;
        editor.DatabaseUrl = "not a url";
        editor.Build()!.Url.ShouldBe("not a url");
        s.App.Workspaces.Create(Path.Combine(s.Root, "ws"), "ws");
        new DataSourceEditorViewModel(s.App, source).Projects.Count.ShouldBe(2);

        // Data sources and drivers: a template summary with and without a port, a refresh while a driver is shown.
        new TemplateDetail(new DataSource { Name = "t", Port = 1, Database = "d" }).Summary.ShouldContain(":1/d");
        new TemplateDetail(new DataSource { Name = "t" }).Summary.ShouldNotContain(":");
        var manager = new DataSourcesManagerViewModel(s.App, x => new DataSourceEditorViewModel(s.App, x));
        manager.UseTemplate();
        manager.RemoveTemplate();
        manager.OpenUsage(null);
        manager.SelectedDriver = manager.Drivers[0];
        s.App.DataSources.Save(new DataSource { Name = "new", DriverId = manager.Drivers[0].Info.Id });
        manager.Detail.ShouldBeOfType<DriverDetail>().Usages.ShouldContain(d => d.Name == "new");
        s.App.Templates.Save(source, "tpl");
        manager.SelectedTemplate = manager.Templates.Single();
        var started = new List<DataSource>();
        manager.NewFromTemplate += (_, d) => started.Add(d);
        manager.UseTemplate();
        started.Single().Name.ShouldBe("tpl");

        // Generated names, tunnels, certificates.
        var dialect = s.App.Drivers.Get("postgresql").Dialect;
        SqlNames.For(new DataSource { Qualification = SchemaQualification.Never }, dialect, "sales", "t").ShouldBe("t");
        SqlNames.For(new DataSource { Qualification = SchemaQualification.ExceptDefault }, dialect, null, "t").ShouldBe("t");
        SqlNames.For(new DataSource { Qualification = SchemaQualification.ExceptDefault, DefaultSchema = "sales" }, dialect, "sales", "t").ShouldBe("t");
        SqlNames.For(new DataSource { Qualification = SchemaQualification.ExceptDefault }, dialect, "sales", "t").ShouldBe("sales.t");
        SqlNames.For(new DataSource(), dialect, "public", "T").ShouldBe("public.\"T\"");
        Should.Throw<ArgumentNullException>(() => SqlNames.For(null!, dialect, null, "t"));
        Should.Throw<ArgumentNullException>(() => SqlNames.Format(null!, false, null, "t"));
        new TunnelItem("d", "l", "t", "u", 1, false).State.ShouldBe(T("Tunnels.Down"));
        new TunnelItem("d", "l", "t", "u", 1, true).State.ShouldBe(T("Tunnels.Alive"));
        var unreadable = Path.Combine(s.Root, "bad.crt");
        File.WriteAllText(unreadable, "not a certificate");
        CertificateItem.Read(unreadable).IsReadable.ShouldBeFalse();

        // The explorer without a window to open.
        var explorer = new ExplorerToolViewModel(s.App);
        explorer.Rebuild();
        explorer.Selected = explorer.Roots.OfType<DataSourceNode>().First();
        explorer.OpenInNewWindow();
        await explorer.OpenConsoleWithTemplate();
    }

    [AvaloniaFact]
    [Feature("EXPL-0133", "CONN-0157")]
    public async Task Tags_and_the_cloud_explorer_without_a_window_or_a_selection()
    {
        using var s = new Services();
        var explorer = new ExplorerToolViewModel(s.App);
        explorer.CanTag.ShouldBeFalse();
        await explorer.EditTags();
        await explorer.ChooseTagColor();
        explorer.TagColor("anything").ShouldStartWith("#");
        explorer.TagColor("anything").ShouldBe(explorer.TagColor("ANYTHING"));
        Should.Throw<ArgumentNullException>(() => explorer.TagColor(null!));
        explorer.Filter = "#";
        explorer.TagFilter.ShouldBeNull();
        explorer.Filter = "name";
        explorer.TagFilter.ShouldBeNull();
        explorer.Filter = string.Empty;

        // A data source without tags, or without the window's questions, has no colour to choose.
        s.App.DataSources.Save(new DataSource { Name = "t" });
        explorer.Rebuild();
        explorer.Selected = explorer.Roots.OfType<DataSourceNode>().Single();
        await explorer.ChooseTagColor();
        s.App.DataSources.Save(explorer.Roots.OfType<DataSourceNode>().Single().Source with { Tags = ["a"] });
        explorer.Selected = explorer.Roots.OfType<DataSourceNode>().Single();
        await explorer.ChooseTagColor();
        explorer.Choose = (_, _, _) => Task.FromResult(0);
        await explorer.ChooseTagColor();
        explorer.Selected = explorer.Roots.OfType<DataSourceNode>().Single();
        explorer.AskAppearance = (_, _, _, _) => Task.FromResult<Appearance?>(null);
        await explorer.ChooseTagColor();
        s.App.Settings.Current.Explorer.TagColors.ShouldBeEmpty();

        // The cloud explorer: saved accounts come back with their AWS secret; a plain add of nothing.
        var account = new Core.Connections.Cloud.CloudAccount { Provider = Core.Connections.Cloud.CloudProvider.Aws, Name = "a" };
        s.App.Settings.Current.Connectivity.CloudAccounts.Add(account);
        s.App.Secrets.Set(account.SecretKey, "secret");
        var cloud = new CloudExplorerViewModel(s.App);
        cloud.Accounts.Single().AwsSecretAccessKey.ShouldBe("secret");
        cloud.Accounts.Single().Name = " ";
        cloud.Accounts.Single().Build().Name.ShouldBe(T("Cloud.Provider.Aws"));
        (await cloud.AskCode("x", TestContext.Current.CancellationToken)).ShouldBeNull();
        cloud.AddSelected();
        cloud.Status.ShouldBe(Localization.Loc.Instance.Format("Cloud.Added", 0));
        Should.Throw<ArgumentNullException>(() => cloud.SaveAccount(null!));
        Should.Throw<ArgumentNullException>(() => cloud.RemoveAccount(null!));
        await Should.ThrowAsync<ArgumentNullException>(() => cloud.Discover(null!));
        new CloudInstanceItem(new Core.Connections.Cloud.DiscoveredDatabase(account, "r", "s", "n", "h", 1)).Detail.ShouldBe("h:1 · " + T("Cloud.SignsInWithPassword"));
    }

    [AvaloniaFact]
    [Feature("CONN-0125", "CONN-0045", "CONN-0066", "CONN-0043", "CONN-0129")]
    public async Task Last_connectivity_branches_selection_urls_code_styles_templates_and_types()
    {
        using var s = new Services();

        // Connect and disconnect act on the data source an object belongs to, or on nothing.
        var explorer = new ExplorerToolViewModel(s.App);
        await explorer.Connect();
        s.App.DataSources.Save(new DataSource { Name = "nowhere", Host = "127.0.0.1", Port = Tunnels.FreePort(), PasswordSource = PasswordSource.None });
        explorer.Rebuild();
        var node = explorer.Roots.OfType<DataSourceNode>().Single();
        var database = new ObjectNode(node, null, new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Database, "shop"));
        node.Children.Add(database);
        explorer.Selected = database;
        explorer.SelectedSourceNodes.ShouldBeEmpty();
        explorer.SelectedSource.ShouldBe(node);
        await explorer.Disconnect();
        node.IsConnected.ShouldBeFalse();
        explorer.Selected = node;
        await explorer.Connect();
        node.Error.ShouldNotBeNull("nothing listens there");

        // A URL password: none in blank text, read from libpq key/value text too.
        var editor = new DataSourceEditorViewModel(s.App, null) { UsesUrl = true, DatabaseUrl = "   " };
        editor.Build().ShouldNotBeNull().Url.ShouldBeNull();
        editor.DatabaseUrl = "host=db password=kv-secret";
        editor.Build()!.Url.ShouldBe("host=db");
        editor.Password.ShouldBe("kv-secret");
        DataSourceEditorViewModel.WithoutPassword("host=db password = 'a \\' b' dbname=x").ShouldBe("host=db dbname=x");
        DataSourceEditorViewModel.WithoutPassword("password=s host=db").ShouldBe("host=db");
        DataSourceEditorViewModel.WithoutPassword("postgresql://u:p@h/d?password=q&sslmode=require").ShouldBe("postgresql://u@h/d?sslmode=require");

        // An existing code style is kept and changed; a socket folder as host; no port.
        var styled = s.App.DataSources.Save(new DataSource { Name = "styled", CodeStyle = new Dude.Sql.Formatting.FormatOptions { IndentSize = 2, LeadingCommas = true } });
        var restyle = new DataSourceEditorViewModel(s.App, styled) { KeywordCase = Dude.Sql.Formatting.WordCase.Lower, Host = "/var/run/postgresql", Port = string.Empty };
        var built = restyle.Build().ShouldNotBeNull();
        built.CodeStyle.ShouldNotBeNull().ShouldSatisfyAllConditions(c => c.KeywordCase.ShouldBe(Dude.Sql.Formatting.WordCase.Lower), c => c.LeadingCommas.ShouldBeTrue());
        built.Transport.ShouldBe(Transport.Socket);
        built.SocketPath.ShouldBe("/var/run/postgresql");
        built.Port.ShouldBeNull();
        new DataSourceEditorViewModel(s.App, null) { SecretName = null }.Build()!.Secret.Name.ShouldBeEmpty();
        new DataSourceEditorViewModel(s.App, null) { HasCodeStyle = true, Port = "6543" }.Build()!.ShouldSatisfyAllConditions(
            d => d.CodeStyle.ShouldNotBeNull(), d => d.Port.ShouldBe(6543), d => d.Transport.ShouldBe(Transport.Tcp), d => d.Url.ShouldBeNull());

        // A template used with nobody listening; saving the types with none selected.
        s.App.Templates.Save(styled, "t");
        var manager = new DataSourcesManagerViewModel(s.App, x => new DataSourceEditorViewModel(s.App, x)) { SelectedTemplate = s.App.Templates.All.Single() };
        manager.UseTemplate();
        var types = new ConnectionTypesViewModel(s.App) { Selected = null };
        types.Save();
        s.App.DataSources.ConnectionTypes.ShouldBeEmpty();
        types.Selected = types.Types[0];
        types.Save();
    }
}
