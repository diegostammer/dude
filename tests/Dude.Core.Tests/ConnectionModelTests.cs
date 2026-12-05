using System.Security.Cryptography;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

internal static class Platforms
{
    /// <summary>A fake platform with the given OS, home folder and environment.</summary>
    public static FakePlatform Make(OsFamily os = OsFamily.Linux, string home = "/home/ann", Dictionary<string, string>? env = null)
    {
        var platform = new FakePlatform { Os = os, HomeDirectory = home };
        foreach (var (key, value) in env ?? [])
        {
            platform.Environment[key] = value;
        }

        return platform;
    }
}

public class DataSourceStoreTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private DataSourceStore NewStore() => new(_dir.Combine("data-sources.json"));

    [Fact]
    [Feature("CONN-0031", "CONN-0042", "CONN-0124", "CONN-0117", "CONN-0170", "CONN-0055")]
    public void Saves_edits_and_reloads_data_sources_without_secrets()
    {
        var store = NewStore();
        var changes = 0;
        store.Changed += (_, _) => changes++;
        var source = store.Save(new DataSource
        {
            Name = "orders",
            Host = "db.prod",
            Port = 5433,
            Database = "shop",
            User = "app",
            Folder = " Production//EU/ ",
            Comment = "main shop",
            Notes = "Owned by the payments team",
            Color = "#FF0000",
            Icon = "🛒",
            Tags = ["eu", "payments"],
            Starred = true,
            Tls = new TlsSettings { Mode = TlsMode.VerifyFull, RootCertificate = "~/ca.pem" },
            Properties = new Dictionary<string, string> { ["search_path"] = "sales" },
        });
        source.Folder.ShouldBe("Production/EU");
        source.Path.ShouldBe("Production/EU/orders");
        changes.ShouldBe(1);
        File.ReadAllText(store.File).ShouldNotContain("\"password\":", Case.Insensitive);

        store.Save(source with { Name = "orders-eu" });
        var reloaded = NewStore();
        reloaded.All.Count.ShouldBe(1);
        var back = reloaded.Find(source.Id)!;
        back.Name.ShouldBe("orders-eu");
        back.Tls.Mode.ShouldBe(TlsMode.VerifyFull);
        back.Properties["SEARCH_PATH"].ShouldBe("sales");
        back.Tags.ShouldBe(["eu", "payments"]);
        back.Notes.ShouldBe("Owned by the payments team");
        reloaded.FindByName("ORDERS-EU")!.Id.ShouldBe(source.Id);
        reloaded.FindByName("Production/EU/orders-eu")!.Id.ShouldBe(source.Id);
        reloaded.FindByName("nope").ShouldBeNull();
        reloaded.Scope.ShouldBe(DataSourceScope.Global);
        new DataSource { Name = "top" }.Path.ShouldBe("top");
        new DataSource { Name = "top" }.Duplicate().Name.ShouldBe("top (copy)");
        File.WriteAllText(_dir.Combine("null.json"), "null");
        new DataSourceStore(_dir.Combine("null.json")).All.ShouldBeEmpty();

        Should.Throw<ArgumentException>(() => store.Save(new DataSource { Name = " " }));
        Should.Throw<ArgumentNullException>(() => store.Save(null!));
        Should.Throw<ArgumentException>(() => new DataSourceStore(""));
    }

    [Fact]
    [Feature("CONN-0049", "CONN-0047", "CONN-0188")]
    public void Duplicates_with_passwords_and_forgets_them_on_removal()
    {
        var store = NewStore();
        var secrets = new SessionSecretStore();
        var source = store.Save(new DataSource { Name = "a", Ssh = new SshSettings { Hops = [new SshHop { Host = "bastion" }] } });
        secrets.Set(source.SecretKey, "pw");
        secrets.Set(source.SshSecretKey(0), "passphrase");
        var copy = store.Duplicate(source.Id, secrets);
        copy.Name.ShouldBe("a (copy)");
        copy.Id.ShouldNotBe(source.Id);
        secrets.Get(copy.SecretKey).ShouldBe("pw");
        secrets.Get(copy.SshSecretKey(0)).ShouldBe("passphrase");
        store.All.Select(d => d.Name).ShouldBe(["a", "a (copy)"]);
        store.Duplicate(source.Id).Name.ShouldBe("a (copy) (2)");
        store.Duplicate(source.Id, null, "named").Name.ShouldBe("named");
        new SessionSecretStore().Get(copy.SecretKey).ShouldBeNull();

        var bare = store.Save(new DataSource { Name = "no secrets" });
        store.Duplicate(bare.Id, secrets);

        store.Remove(copy.Id, secrets).ShouldBeTrue();
        secrets.Get(copy.SecretKey).ShouldBeNull();
        secrets.Get(copy.SshSecretKey(0)).ShouldBeNull();
        store.Remove(copy.Id).ShouldBeFalse();
        store.Remove(source.Id).ShouldBeTrue();
        secrets.Get(source.SecretKey).ShouldBe("pw", "removing without the store keeps secrets");
        Should.Throw<KeyNotFoundException>(() => store.Duplicate(Guid.NewGuid()));
        Should.Throw<ArgumentNullException>(() => DataSourceStore.ForgetSecrets(null!, secrets));
        Should.Throw<ArgumentNullException>(() => DataSourceStore.ForgetSecrets(source, null!));
    }

    [Fact]
    [Feature("CONN-0054", "CONN-0092", "EXPL-0054", "EXPL-0092")]
    public void Organises_data_sources_in_nested_folders()
    {
        var store = NewStore();
        var a = store.Save(new DataSource { Name = "a", Folder = "Prod/EU" });
        var b = store.Save(new DataSource { Name = "b", Folder = "Prod" });
        var c = store.Save(new DataSource { Name = "c" });
        store.CreateFolder("Archive\\Old");
        store.CreateFolder("Archive/Old");
        store.Folders.ShouldBe(["Archive", "Archive/Old", "Prod", "Prod/EU"]);
        store.InFolder("Prod").Select(d => d.Name).ShouldBe(["b"]);
        store.InFolder("Prod", recursive: true).Select(d => d.Name).ShouldBe(["a", "b"]);

        store.RenameFolder("Prod", "Live");
        store.Find(a.Id)!.Folder.ShouldBe("Live/EU");
        store.Find(b.Id)!.Folder.ShouldBe("Live");
        store.RenameFolder("Archive/Old", "Archive/2025");
        store.Folders.ShouldContain("Archive/2025");

        store.Move(c.Id, a.Id, "Live/EU");
        store.All.Select(d => d.Name).ShouldBe(["c", "a", "b"]);
        store.Find(c.Id)!.Folder.ShouldBe("Live/EU");
        store.Move(c.Id, null);
        store.All[^1].Name.ShouldBe("c");
        store.Move(c.Id, Guid.NewGuid());
        store.All[^1].Name.ShouldBe("c");

        // Deleting a folder moves what it holds up one level, subfolders included.
        store.CreateFolder("Live/EU/Deep");
        store.DeleteFolder("Live/EU");
        store.Find(a.Id)!.Folder.ShouldBe("Live");
        store.Find(c.Id)!.Folder.ShouldBe("Live");
        store.Folders.ShouldContain("Live/Deep");
        store.DeleteFolder("Live");
        store.Find(a.Id)!.Folder.ShouldBe(string.Empty);
        store.Folders.ShouldBe(["Archive", "Archive/2025", "Deep"]);
        store.DeleteFolder("Archive");
        store.Folders.ShouldBe(["2025", "Deep"]);
        store.DeleteFolder("2025");
        store.DeleteFolder("Deep");
        store.Folders.ShouldBeEmpty();

        Should.Throw<ArgumentException>(() => store.CreateFolder(" / "));
        Should.Throw<ArgumentException>(() => store.RenameFolder("x", ""));
        Should.Throw<KeyNotFoundException>(() => store.Move(Guid.NewGuid(), null));
        DataSourceStore.NormalizeFolder(null).ShouldBe(string.Empty);
    }

    [Fact]
    [Feature("CONN-0186")]
    public void Bulk_edits_several_data_sources()
    {
        var store = NewStore();
        var a = store.Save(new DataSource { Name = "a" });
        var b = store.Save(new DataSource { Name = "b" });
        var c = store.Save(new DataSource { Name = "c" });
        store.Update([a.Id, b.Id], d => d with { ConnectionType = ConnectionTypes.Production, Id = Guid.NewGuid(), Folder = "x/" });
        store.Find(a.Id)!.ConnectionType.ShouldBe(ConnectionTypes.Production);
        store.Find(b.Id)!.Folder.ShouldBe("x");
        store.Find(c.Id)!.ConnectionType.ShouldBe(ConnectionTypes.Development);
        Should.Throw<ArgumentException>(() => store.Update([a.Id], d => d with { Name = "" }));
        Should.Throw<ArgumentNullException>(() => store.Update(null!, d => d));
        Should.Throw<ArgumentNullException>(() => store.Update([a.Id], null!));
    }

    [Fact]
    [Feature("CONN-0051", "CONN-0050")]
    public void Copies_and_pastes_data_sources_as_text()
    {
        var store = NewStore();
        var a = store.Save(new DataSource { Name = "a", Host = "h" });
        store.Save(new DataSource { Name = "b" });
        var text = store.ExportText([a.Id]);
        text.ShouldContain("\"host\": \"h\"");
        text.ShouldNotContain("\"b\"");

        var workspace = new DataSourceStore(_dir.Combine("ws/.dude/data-sources.json"), DataSourceScope.Workspace);
        workspace.Scope.ShouldBe(DataSourceScope.Workspace);
        var pasted = workspace.ImportText(text);
        pasted.Single().Name.ShouldBe("a");
        pasted.Single().Id.ShouldNotBe(a.Id);
        workspace.ImportText(text).Single().Name.ShouldBe("a (2)");
        File.Exists(workspace.File).ShouldBeTrue();
        workspace.ImportText("null").ShouldBeEmpty();
        Should.Throw<FormatException>(() => workspace.ImportText("<xml/>"));
        Should.Throw<ArgumentNullException>(() => workspace.ImportText(null!));
    }

    [Fact]
    [Feature("CONN-0052", "CONN-0146", "CONN-0327", "ADMN-0012")]
    public void Exports_and_imports_zip_packages_with_encrypted_passwords()
    {
        var store = NewStore();
        var secrets = new SessionSecretStore();
        var network = store.SaveNetworkProfile(new NetworkProfile { Name = "bastion", Ssh = new SshSettings { Enabled = true, Hops = [new SshHop { Host = "jump" }] } });
        store.SaveNetworkProfile(network with { Name = "bastion eu" });
        var credentials = store.SaveCredentialProfile(new CredentialProfile { Name = "readonly", User = "ro" });
        store.SaveConnectionType(new ConnectionType { Name = "Staging", Color = "#123456" });
        store.CreateFolder("Empty");
        var source = store.Save(new DataSource { Name = "a", NetworkProfileId = network.Id, CredentialProfileId = credentials.Id, Ssh = new SshSettings { Hops = [new SshHop()] } });
        store.Save(new DataSource { Name = "unrelated", NetworkProfileId = Guid.NewGuid() });
        secrets.Set(source.SecretKey, "pw");
        secrets.Set(source.SshSecretKey(0), "ssh-pw");
        store.NetworkProfile(network.Id)!.Name.ShouldBe("bastion eu");
        store.NetworkProfile(null).ShouldBeNull();
        store.CredentialProfile(credentials.Id)!.User.ShouldBe("ro");
        store.CredentialProfile(Guid.NewGuid()).ShouldBeNull();
        store.CredentialProfile(null).ShouldBeNull();
        store.NetworkProfiles.Count.ShouldBe(1);
        store.CredentialProfiles.Single().Name.ShouldBe("readonly");

        var zip = _dir.Combine("export.zip");
        store.ExportZip(zip, [source.Id], secrets, "export-pass");

        var target = new DataSourceStore(_dir.Combine("other.json"));
        target.SaveConnectionType(new ConnectionType { Name = "staging", Color = "#000000" });
        var targetSecrets = new SessionSecretStore();
        var imported = target.ImportZip(zip, targetSecrets, "export-pass").Single();
        targetSecrets.Get(imported.SecretKey).ShouldBe("pw");
        targetSecrets.Get(imported.SshSecretKey(0)).ShouldBe("ssh-pw");
        target.NetworkProfile(imported.NetworkProfileId)!.Name.ShouldBe("bastion eu");
        target.CredentialProfile(imported.CredentialProfileId)!.User.ShouldBe("ro");
        target.ConnectionTypes.Single().Color.ShouldBe("#000000", "existing types win");
        target.Folders.ShouldContain("Empty");

        Should.Throw<CryptographicException>(() => new DataSourceStore(_dir.Combine("third.json")).ImportZip(zip, new SessionSecretStore(), "wrong"));
        new DataSourceStore(_dir.Combine("fourth.json")).ImportZip(zip).Single().Name.ShouldBe("a");

        var plain = _dir.Combine("plain.zip");
        store.ExportZip(plain);
        var all = new DataSourceStore(_dir.Combine("fifth.json")).ImportZip(plain, new SessionSecretStore(), "unused");
        all.Count.ShouldBe(2);
        all.Single(d => d.Name == "unrelated").NetworkProfileId.ShouldNotBeNull("unknown profile ids are kept as they are");
        var noSecrets = _dir.Combine("nosecrets.zip");
        store.ExportZip(noSecrets, null, secrets, null);
        var bad = _dir.Combine("bad.zip");
        System.IO.Compression.ZipFile.Open(bad, System.IO.Compression.ZipArchiveMode.Create).Dispose();
        Should.Throw<FormatException>(() => store.ImportZip(bad));
        var nullZip = _dir.Combine("null.zip");
        using (var zipFile = System.IO.Compression.ZipFile.Open(nullZip, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zipFile.CreateEntry("data-sources.json").Open()))
        {
            writer.Write("null");
        }

        store.ImportZip(nullZip).ShouldBeEmpty();
        Should.Throw<ArgumentException>(() => store.ExportZip(""));
    }

    [Fact]
    [Feature("CONN-0054", "CONN-0092", "EXPL-0054", "EXPL-0092")]
    public void Folders_have_colours_and_icons_that_follow_renames_and_moves()
    {
        var store = NewStore();
        var a = store.Save(new DataSource { Name = "a", Folder = "Clients/Acme" });
        store.FolderStyleOf("Clients").ShouldBe(new FolderStyle("Clients"));
        store.SetFolderStyle("Clients/Acme/", "#F85149", " Building ");
        store.SetFolderStyle("Clients", null, "Briefcase");
        store.SetFolderStyle("Empty/Sub", "#3FB950", null);
        store.Folders.ShouldContain("Empty/Sub");
        store.FolderStyleOf("Clients/Acme").ShouldBe(new FolderStyle("Clients/Acme") { Color = "#F85149", Icon = "Building" });
        store.FolderStyleOf("Clients").Color.ShouldBeNull();
        store.FolderStyleOf("Empty/Sub").Icon.ShouldBeNull();
        store.SetFolderStyle("Clients", "#5B8DEF", "Briefcase");
        store.Save(new DataSource { Name = "b", Folder = "Clients/Other/Deep" });
        store.FolderColorOf("Clients/Other/Deep").ShouldBe("#5B8DEF", "subfolders inherit the colour");
        store.FolderColorOf("Clients/Acme").ShouldBe("#F85149");
        store.FolderColorOf("Nowhere").ShouldBeNull();
        store.SetFolderStyle("Clients", null, "Briefcase");

        store.RenameFolder("Clients", "Customers");
        store.FolderStyleOf("Customers/Acme").Icon.ShouldBe("Building");
        store.FolderStyleOf("Customers").Icon.ShouldBe("Briefcase");
        store.MoveFolder("Customers/Acme", "Empty");
        store.Find(a.Id)!.Folder.ShouldBe("Empty/Acme");
        store.FolderStyleOf("Empty/Acme").Color.ShouldBe("#F85149");
        store.MoveFolder("Empty/Acme", "");
        store.Find(a.Id)!.Folder.ShouldBe("Acme");
        store.DeleteFolder("Customers/Other");
        Should.Throw<ArgumentException>(() => store.MoveFolder("Empty", "Empty/Sub"));
        Should.Throw<ArgumentException>(() => store.SetFolderStyle("/", "#000000", null));

        var reloaded = new DataSourceStore(store.File);
        reloaded.FolderStyles.Count.ShouldBe(3);
        store.SetFolderStyle("Acme", " ", null);
        store.FolderStyleOf("Acme").ShouldBe(new FolderStyle("Acme"));
        store.DeleteFolder("Empty");
        store.FolderStyles.ShouldBe([new FolderStyle("Sub") { Color = "#3FB950" }, new FolderStyle("Customers") { Icon = "Briefcase" }], "a deleted folder's subfolders move up with their look");

        var zip = _dir.Combine("styles.zip");
        store.ExportZip(zip);
        var target = new DataSourceStore(_dir.Combine("styles-target.json"));
        target.SetFolderStyle("Customers", "#000000", null);
        target.ImportZip(zip);
        target.FolderStyleOf("Customers").Color.ShouldBe("#000000", "existing styles win");
        var fresh = new DataSourceStore(_dir.Combine("styles-fresh.json"));
        fresh.ImportZip(zip);
        fresh.FolderStyleOf("Customers").Icon.ShouldBe("Briefcase");
    }

    [Fact]
    [Feature("CONN-0128", "CONN-0129", "ADMN-0145")]
    public void Connection_types_are_the_users_to_add_rename_and_remove()
    {
        var store = NewStore();
        store.AllConnectionTypes.Select(t => t.Name).ShouldBe([ConnectionTypes.Development, ConnectionTypes.Test, ConnectionTypes.Production]);
        var dev = store.Save(new DataSource { Name = "dev" });
        var prod = store.Save(new DataSource { Name = "prod", ConnectionType = "production" });

        store.SaveConnectionType(new ConnectionType { Name = " Staging ", Color = "#AA00AA", Icon = "FlaskConical" }).Name.ShouldBe("Staging");
        store.SaveConnectionType(new ConnectionType { Name = "Production", Color = "#FF0000", Watermark = true });
        store.AllConnectionTypes.Select(t => t.Name).ShouldBe([ConnectionTypes.Development, ConnectionTypes.Test, ConnectionTypes.Production, "Staging"]);
        store.AllConnectionTypes[2].Color.ShouldBe("#FF0000", "an edited built-in keeps its place");

        // Renaming moves data sources along; a renamed built-in no longer shows under its old name.
        store.SaveConnectionType(new ConnectionType { Name = "Local", Color = "#00AA00" }, ConnectionTypes.Development);
        store.Find(dev.Id)!.ConnectionType.ShouldBe("Local");
        store.AllConnectionTypes.Select(t => t.Name).ShouldBe([ConnectionTypes.Test, ConnectionTypes.Production, "Staging", "Local"]);
        store.SaveConnectionType(new ConnectionType { Name = "Live", Color = "#FF0000" }, "Production");
        store.Find(prod.Id)!.ConnectionType.ShouldBe("Live");
        store.SaveConnectionType(new ConnectionType { Name = "staging", Color = "#123456" }, "Staging");
        store.AllConnectionTypes.Single(t => t.Name == "staging").Color.ShouldBe("#123456", "a change of case is not a rename clash");
        Should.Throw<ArgumentException>(() => store.SaveConnectionType(new ConnectionType { Name = "Live" }, "Local"));
        Should.Throw<ArgumentException>(() => store.SaveConnectionType(new ConnectionType { Name = " " }));

        store.RemoveConnectionType("Live", "staging");
        store.Find(prod.Id)!.ConnectionType.ShouldBe("staging");
        store.RemoveConnectionType(ConnectionTypes.Test, "Local");
        store.AllConnectionTypes.Select(t => t.Name).ShouldBe(["staging", "Local"]);
        ConnectionTypes.Find(null, store.ConnectionTypes).Name.ShouldBe("staging", "the first type offered is the default");
        new DataSourceStore(store.File).AllConnectionTypes.Count.ShouldBe(2);

        // A removed built-in can come back, by renaming another type to its name or by adding it again.
        store.SaveConnectionType(new ConnectionType { Name = "Temp" });
        store.SaveConnectionType(new ConnectionType { Name = ConnectionTypes.Test, Color = "#D29922" }, "Temp");
        store.AllConnectionTypes.Select(t => t.Name).ShouldBe([ConnectionTypes.Test, "staging", "Local"]);
        store.ConnectionTypes.Count(t => t.Name == ConnectionTypes.Test).ShouldBe(1, "the removal marker is replaced");
        store.RemoveConnectionType(ConnectionTypes.Test, "Local");
        store.SaveConnectionType(new ConnectionType { Name = ConnectionTypes.Test, Color = "#D29922" });
        store.AllConnectionTypes.Select(t => t.Name).ShouldBe([ConnectionTypes.Test, "staging", "Local"]);
        store.RemoveConnectionType("Local", "staging");
        store.RemoveConnectionType("staging", "Test");
        store.RemoveConnectionType("Test", "Anything");
        store.AllConnectionTypes.ShouldBeEmpty();
        ConnectionTypes.Find(null, store.ConnectionTypes).Name.ShouldBe(ConnectionTypes.Development, "with no types left the first built-in is the fallback");
        store.Find(dev.Id)!.ConnectionType.ShouldBe("Anything");
        Should.Throw<ArgumentException>(() => store.RemoveConnectionType(" ", "x"));
        Should.Throw<ArgumentException>(() => store.RemoveConnectionType("x", ""));
    }

    [Fact]
    [Feature("CONN-0324")]
    public void Searches_by_any_field()
    {
        var store = NewStore();
        store.Save(new DataSource { Name = "orders", Host = "eu.db", Tags = ["billing"] });
        store.Save(new DataSource { Name = "crm", Database = "contacts", Comment = "sales team" });
        store.Search("EU.").Select(d => d.Name).ShouldBe(["orders"]);
        store.Search("billing").Select(d => d.Name).ShouldBe(["orders"]);
        store.Search("sales").Select(d => d.Name).ShouldBe(["crm"]);
        store.Search("contacts").Select(d => d.Name).ShouldBe(["crm"]);
        store.Search("zzz").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => store.Search(null!));
        Should.Throw<ArgumentNullException>(() => store.SaveNetworkProfile(null!));
        Should.Throw<ArgumentNullException>(() => store.SaveConnectionType(null!));
    }
}

public class ConnectionTypeTests
{
    [Fact]
    [Feature("CONN-0128", "CONN-0129", "ADMN-0145", "ADMN-0148", "ADMN-0019")]
    public void Types_give_defaults_that_data_sources_can_override()
    {
        var dev = new DataSource { Name = "dev" };
        ConnectionTypes.ColorOf(dev).ShouldBe("#3FB950");
        ConnectionTypes.TransactionModeOf(dev).ShouldBe(TransactionMode.Auto);
        ConnectionTypes.SafeModeOf(dev).ShouldBe(SafeModeLevel.Off);

        var prod = new DataSource { Name = "prod", ConnectionType = "production" };
        ConnectionTypes.TransactionModeOf(prod).ShouldBe(TransactionMode.Manual);
        ConnectionTypes.SafeModeOf(prod).ShouldBe(SafeModeLevel.ConfirmChanges);
        ConnectionTypes.IdleTransactionMinutesOf(prod).ShouldBe(15);
        ConnectionTypes.Find(ConnectionTypes.Production).Watermark.ShouldBeTrue();
        ConnectionTypes.SafeModeOf(new DataSource { ConnectionType = ConnectionTypes.Test }).ShouldBe(SafeModeLevel.ConfirmDestructive);

        var custom = new[] { new ConnectionType { Name = "Staging", Color = "#ABCDEF", TransactionMode = TransactionMode.Smart } };
        var staging = new DataSource { Name = "s", ConnectionType = "Staging" };
        ConnectionTypes.ColorOf(staging, custom).ShouldBe("#ABCDEF");
        ConnectionTypes.TransactionModeOf(staging, custom).ShouldBe(TransactionMode.Smart);
        ConnectionTypes.Find("unknown").ShouldBe(new ConnectionType { Name = "unknown", Color = ConnectionTypes.NeutralColor });
        ConnectionTypes.Find(null).Name.ShouldBe(ConnectionTypes.Development);

        ConnectionTypes.ColorOf(prod with { Color = "#000001" }).ShouldBe("#000001");
        ConnectionTypes.TransactionModeOf(prod with { TransactionMode = TransactionMode.Auto }).ShouldBe(TransactionMode.Auto);
        ConnectionTypes.SafeModeOf(prod with { SafeMode = SafeModeLevel.Off }).ShouldBe(SafeModeLevel.Off);
        ConnectionTypes.SafeModeOf(dev with { ReadOnly = true }).ShouldBe(SafeModeLevel.ReadOnly);
        ConnectionTypes.SafeModeOf(dev, organizationMinimum: SafeModeLevel.ConfirmDestructive).ShouldBe(SafeModeLevel.ConfirmDestructive);
        ConnectionTypes.IdleTransactionMinutesOf(dev with { IdleTransactionMinutes = 3 }).ShouldBe(3);
        Should.Throw<ArgumentNullException>(() => ConnectionTypes.ColorOf(null!));
        Should.Throw<ArgumentNullException>(() => ConnectionTypes.TransactionModeOf(null!));
        Should.Throw<ArgumentNullException>(() => ConnectionTypes.SafeModeOf(null!));
        Should.Throw<ArgumentNullException>(() => ConnectionTypes.IdleTransactionMinutesOf(null!));
    }

    [Fact]
    [Feature("CONN-0071", "CONN-0144", "CONN-0145", "CONN-0118", "CONN-0318")]
    public void Tunnel_command_templates_cover_kubernetes_ssm_and_cloud_sql()
    {
        TunnelCommand.Kubernetes("svc/postgres", "db", 5432).Command.ShouldBe("kubectl port-forward -n db svc/postgres ${localPort}:5432");
        TunnelCommand.Kubernetes("pod/pg-0", null, 5432).Command.ShouldBe("kubectl port-forward pod/pg-0 ${localPort}:5432");
        TunnelCommand.AwsSsm("i-123", "db.internal", 5432).Command.ShouldContain("--target i-123");
        TunnelCommand.AwsSsm("i-123", "db.internal", 5432).ReadyText.ShouldBe("Waiting for connections");
        TunnelCommand.CloudSqlProxy("proj:region:inst").Command.ShouldBe("cloud-sql-proxy --port ${localPort} proj:region:inst");
        new TunnelCommand().StartTimeoutSeconds.ShouldBe(30);
        new ProxySettings().Port.ShouldBe(1080);
        new SshSettings().KeepAliveSeconds.ShouldBe(30);
        new ConnectionHooks().BeforeConnect.ShouldBeNull();
    }
}

public class ConnectionVariablesTests
{
    [Fact]
    [Feature("CONN-0184", "CONN-0320", "UIUX-0064")]
    public void Expands_environment_user_workspace_and_data_source_variables()
    {
        var platform = Platforms.Make(env: new() { ["DB_HOST"] = "db.local", ["USER"] = "ann" });
        var source = new DataSource { Name = "orders", Host = "h", Port = 5433, Database = "shop", User = "app" };
        var variables = new ConnectionVariables(platform, source, "/work", new Dictionary<string, string> { ["localPort"] = "40001" });
        variables.Expand("${env:DB_HOST}:${port}/${database}?u=${user}&n=${datasource.name}&h=${host}").ShouldBe("db.local:5433/shop?u=app&n=orders&h=h");
        variables.Expand("${user.home}/.ssh/id_ed25519 ${user.name} ${workspace} ${localPort}").ShouldBe("/home/ann/.ssh/id_ed25519 ann /work 40001");
        variables.Expand("${env:MISSING}|${unknown}|$${literal}|${unclosed").ShouldBe("|${unknown}|${literal}|${unclosed");
        variables.Expand("no variables").ShouldBe("no variables");
        variables.Expand(null).ShouldBeNull();
        variables.Expand("$").ShouldBe("$");
        variables["custom"] = "x";
        variables.Expand("${custom}").ShouldBe("x");

        var windows = new ConnectionVariables(Platforms.Make(OsFamily.Windows, env: new() { ["USERNAME"] = "bob" }), new DataSource());
        windows.Expand("${user.name}${port}${database}${user}").ShouldBe("bob");
        new ConnectionVariables(Platforms.Make()).Expand("${user.name}").ShouldBe(string.Empty);
        Should.Throw<ArgumentNullException>(() => new ConnectionVariables(null!));
    }
}

public class PgPassTests
{
    [Fact]
    [Feature("CONN-0093")]
    public void Matches_like_libpq()
    {
        var file = new PgPass("""
            # comment
            db.prod:5432:shop:app:first\:part
            *:*:*:app:fallback
            localhost:5433:*:*:local\\secret
            broken:line

            """);
        file.Count.ShouldBe(3);
        file.Find("db.prod", 5432, "shop", "app").ShouldBe("first:part");
        file.Find("db.other", 5432, "shop", "app").ShouldBe("fallback");
        file.Find("localhost", 5433, "x", "y").ShouldBe("local\\secret");
        file.Find("/var/run/postgresql", 5433, "x", "y").ShouldBe("local\\secret");
        file.Find("db.other", 5432, "shop", "nobody").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => new PgPass(null!));
    }

    [Fact]
    public void Finds_the_file_where_libpq_looks()
    {
        PgPass.DefaultPath(Platforms.Make(env: new() { ["PGPASSFILE"] = "/etc/pgpass" })).ShouldBe("/etc/pgpass");
        PgPass.DefaultPath(Platforms.Make()).ShouldBe(Path.Combine("/home/ann", ".pgpass"));
        PgPass.DefaultPath(Platforms.Make(OsFamily.Windows, env: new() { ["APPDATA"] = "C:\\AppData" })).ShouldBe(Path.Combine("C:\\AppData", "postgresql", "pgpass.conf"));
        PgPass.DefaultPath(Platforms.Make(OsFamily.Windows, home: "C:\\Users\\ann")).ShouldBe(Path.Combine("C:\\Users\\ann", "postgresql", "pgpass.conf"));
        PgPass.Load("/no/such/file").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => PgPass.DefaultPath(null!));
    }
}

public class CredentialResolverTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private sealed class ScriptedRunner(CommandResult result, bool timeout = false) : ICommandRunner
    {
        public string? LastCommand { get; private set; }

        public Task<CommandResult> RunAsync(string command, TimeSpan timeout_, CancellationToken cancellationToken = default)
        {
            LastCommand = command;
            return timeout ? throw new TimeoutException() : Task.FromResult(result);
        }

        public IRunningCommand Start(string command, Action<string> onOutput) => throw new NotSupportedException();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionVariables Vars(DataSource source) => new(Platforms.Make(), source);

    [Fact]
    [Feature("CONN-0211", "CONN-0048")]
    public async Task Saved_passwords_follow_the_storage_policy()
    {
        var saved = new SessionSecretStore();
        var session = new SessionSecretStore();
        var prompts = 0;
        var resolver = new CredentialResolver(saved, session, Platforms.Make(), new ScriptedRunner(new(0, "", "")), (request, _) =>
        {
            prompts++;
            request.Purpose.ShouldBe("connect");
            return Task.FromResult<PasswordAnswer?>(new PasswordAnswer("typed", request.CanSave));
        });

        var forever = new DataSource { Name = "f" };
        (await resolver.ResolveAsync(forever, PasswordSource.Saved, "u", Vars(forever), Ct)).ShouldBe("typed");
        saved.Get(forever.SecretKey).ShouldBe("typed");
        (await resolver.ResolveAsync(forever, PasswordSource.Saved, "u", Vars(forever), Ct)).ShouldBe("typed");
        prompts.ShouldBe(1);

        var restart = new DataSource { Name = "r", PasswordStorage = PasswordStorage.UntilRestart };
        await resolver.ResolveAsync(restart, PasswordSource.Saved, "u", Vars(restart), Ct);
        session.Get(restart.SecretKey).ShouldBe("typed");
        saved.Get(restart.SecretKey).ShouldBeNull();
        resolver.ForgetSessionPasswords();
        session.Keys.ShouldBeEmpty();

        var never = new DataSource { Name = "n", PasswordStorage = PasswordStorage.Never };
        saved.Set(never.SecretKey, "stale");
        await resolver.ResolveAsync(never, PasswordSource.Saved, "u", Vars(never), Ct);
        await resolver.ResolveAsync(never, PasswordSource.Prompt, "u", Vars(never), Ct);
        prompts.ShouldBe(4);

        (await resolver.ResolveAsync(never, PasswordSource.None, "u", Vars(never), Ct)).ShouldBeNull();
        resolver.Remember(forever, "");
        saved.Get(forever.SecretKey).ShouldBe(string.Empty, "an empty password can be saved");
        resolver.Remember(forever, null);
        saved.Get(forever.SecretKey).ShouldBeNull();
        resolver.Remember(never, "x");
        Should.Throw<ArgumentNullException>(() => resolver.Remember(null!, "x"));
    }

    [Fact]
    public async Task Prompt_answers_without_saving_still_last_until_restart_when_asked()
    {
        var session = new SessionSecretStore();
        var resolver = new CredentialResolver(new SessionSecretStore(), session, Platforms.Make(), new ScriptedRunner(new(0, "", "")),
            (_, _) => Task.FromResult<PasswordAnswer?>(new PasswordAnswer("once", false)));
        var restart = new DataSource { Name = "r", PasswordStorage = PasswordStorage.UntilRestart };
        await resolver.ResolveAsync(restart, PasswordSource.Prompt, "u", Vars(restart), Ct);
        session.Get(restart.SecretKey).ShouldBe("once");

        var forever = new DataSource { Name = "f" };
        await resolver.ResolveAsync(forever, PasswordSource.Prompt, "u", Vars(forever), Ct);
        session.Get(forever.SecretKey).ShouldBeNull();

        var cancelling = new CredentialResolver(new SessionSecretStore(), session, Platforms.Make(), new ScriptedRunner(new(0, "", "")), (_, _) => Task.FromResult<PasswordAnswer?>(null));
        (await Should.ThrowAsync<ConnectionException>(() => cancelling.ResolveAsync(forever, PasswordSource.Prompt, "u", Vars(forever), Ct))).Message.ShouldContain("cancelled");
        var noPrompt = new CredentialResolver(new SessionSecretStore(), session, Platforms.Make(), new ScriptedRunner(new(0, "", "")));
        (await Should.ThrowAsync<ConnectionException>(() => noPrompt.ResolveAsync(forever, PasswordSource.Saved, "u", Vars(forever), Ct))).Message.ShouldContain("password is required");
        await Should.ThrowAsync<ArgumentNullException>(() => noPrompt.ResolveAsync(null!, PasswordSource.Saved, "u", Vars(forever), Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => noPrompt.ResolveAsync(forever, PasswordSource.Saved, "u", null!, Ct));
    }

    [Fact]
    [Feature("CONN-0134", "CONN-0038", "CONN-0039", "CONN-0163")]
    public async Task Password_commands_print_tokens()
    {
        var runner = new ScriptedRunner(new CommandResult(0, "token-123\r\nnote: expires in 15 min", ""));
        var resolver = new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), Platforms.Make(), runner) { CommandTimeout = TimeSpan.FromSeconds(5) };
        var source = new DataSource
        {
            Name = "rds",
            Host = "db.rds.amazonaws.com",
            Port = 5432,
            User = "iam_user",
            PasswordSource = PasswordSource.Command,
            PasswordCommand = "aws rds generate-db-auth-token --hostname ${host} --port ${port} --username ${user}",
        };
        (await resolver.ResolveAsync(source, PasswordSource.Command, "iam_user", Vars(source), Ct)).ShouldBe("token-123");
        runner.LastCommand.ShouldBe("aws rds generate-db-auth-token --hostname db.rds.amazonaws.com --port 5432 --username iam_user");
        resolver.CommandTimeout.ShouldBe(TimeSpan.FromSeconds(5));

        var failing = new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), Platforms.Make(), new ScriptedRunner(new CommandResult(2, "", "not logged in")));
        (await Should.ThrowAsync<ConnectionException>(() => failing.ResolveAsync(source, PasswordSource.Command, "u", Vars(source), Ct))).Message.ShouldContain("exit code 2). not logged in");
        var slow = new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), Platforms.Make(), new ScriptedRunner(new(0, "", ""), timeout: true));
        (await Should.ThrowAsync<ConnectionException>(() => slow.ResolveAsync(source, PasswordSource.Command, "u", Vars(source), Ct))).Message.ShouldContain("timed out");
        (await Should.ThrowAsync<ConnectionException>(() => slow.ResolveAsync(source with { PasswordCommand = " " }, PasswordSource.Command, "u", Vars(source), Ct))).Message.ShouldContain("empty");
    }

    [Fact]
    public async Task Environment_and_pgpass_sources()
    {
        var pgpass = _dir.Combine("pgpass");
        File.WriteAllText(pgpass, "db:5432:shop:app:from-file\nlocalhost:5432:*:*:socket-pw\n");
        var platform = Platforms.Make(env: new() { ["PGPASSFILE"] = pgpass, ["DB_PASSWORD"] = "from-env" });
        var prompted = false;
        var resolver = new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, new ScriptedRunner(new(0, "", "")), (r, _) =>
        {
            prompted = true;
            r.Purpose.ShouldContain("pgpass");
            return Task.FromResult<PasswordAnswer?>(new PasswordAnswer("asked", false));
        });
        var source = new DataSource { Name = "s", Host = "db", Port = 5432, Database = "shop", User = "app", PasswordCommand = "DB_PASSWORD" };
        (await resolver.ResolveAsync(source, PasswordSource.Environment, "app", Vars(source), Ct)).ShouldBe("from-env");
        (await resolver.ResolveAsync(source, PasswordSource.PgPass, "app", Vars(source), Ct)).ShouldBe("from-file");
        var socket = source with { Transport = Transport.Socket, SocketPath = "/run/pg", Port = null, Database = null };
        (await resolver.ResolveAsync(socket, PasswordSource.PgPass, "other", Vars(socket), Ct)).ShouldBe("socket-pw");
        (await resolver.ResolveAsync(socket with { SocketPath = null }, PasswordSource.PgPass, null, Vars(socket), Ct)).ShouldBe("socket-pw");
        (await resolver.ResolveAsync(source with { Host = "elsewhere" }, PasswordSource.PgPass, "app", Vars(source), Ct)).ShouldBe("asked");
        prompted.ShouldBeTrue();

        platform.Environment.Remove("PGPASSFILE");
        (await resolver.ResolveAsync(source with { Host = "elsewhere" }, PasswordSource.PgPass, "app", Vars(source), Ct)).ShouldBe("asked", "no file: prompt");
        (await Should.ThrowAsync<ConnectionException>(() => resolver.ResolveAsync(source with { PasswordCommand = "NOT_SET" }, PasswordSource.Environment, "app", Vars(source), Ct))).Message.ShouldContain("NOT_SET is not set");
        (await Should.ThrowAsync<ConnectionException>(() => resolver.ResolveAsync(source with { PasswordCommand = null }, PasswordSource.Environment, "app", Vars(source), Ct))).Message.ShouldContain("no environment variable");
    }
}

public class ShellCommandRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ShellCommandRunner Runner => new(new HostPlatform());

    [Fact]
    public async Task Runs_commands_and_captures_output()
    {
        var result = await Runner.RunAsync("echo hello && echo oops 1>&2", TimeSpan.FromSeconds(30), Ct);
        result.Succeeded.ShouldBeTrue();
        result.Output.ShouldBe("hello");
        result.Error.ShouldBe("oops");
        var failed = await Runner.RunAsync("exit 3", TimeSpan.FromSeconds(30), Ct);
        failed.ExitCode.ShouldBe(3);
        failed.Succeeded.ShouldBeFalse();
    }

    [Fact]
    public async Task Times_out_and_cancels()
    {
        var slow = OperatingSystem.IsWindows() ? "ping -n 30 127.0.0.1 > nul" : "sleep 30";
        await Should.ThrowAsync<TimeoutException>(() => Runner.RunAsync(slow, TimeSpan.FromMilliseconds(300), Ct));
        using var cancel = new CancellationTokenSource(300);
        await Should.ThrowAsync<OperationCanceledException>(() => Runner.RunAsync(slow, TimeSpan.FromSeconds(30), cancel.Token));
        await Should.ThrowAsync<ArgumentException>(() => Runner.RunAsync(" ", TimeSpan.FromSeconds(1), Ct));
    }

    [Fact]
    public async Task Starts_long_running_commands_and_stops_them()
    {
        var lines = new List<string>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = OperatingSystem.IsWindows() ? "echo ready && ping -n 30 127.0.0.1 > nul" : "echo ready; echo err 1>&2; sleep 30";
        using (var running = Runner.Start(command, line =>
        {
            lock (lines)
            {
                lines.Add(line);
            }

            if (line.Contains("ready", StringComparison.Ordinal))
            {
                ready.TrySetResult();
            }
        }))
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            running.HasExited.ShouldBeFalse();
            running.ExitCode.ShouldBeNull();
        }

        using var quick = Runner.Start("exit 4", _ => { });
        for (var i = 0; i < 100 && !quick.HasExited; i++)
        {
            await Task.Delay(50, Ct);
        }

        quick.ExitCode.ShouldBe(4);
        Should.Throw<ArgumentNullException>(() => Runner.Start("echo", null!));
    }

    [Fact]
    public void End_of_stream_lines_are_ignored()
    {
        var buffer = new System.Text.StringBuilder();
        ShellCommandRunner.Append(buffer, null);
        ShellCommandRunner.Append(buffer, "x");
        buffer.ToString().ShouldBe("x" + Environment.NewLine);
        var seen = new List<string>();
        ShellCommandRunner.Report(seen.Add, null);
        ShellCommandRunner.Report(seen.Add, "y");
        seen.ShouldBe(["y"]);
        ShellCommandRunner.Shell(OsFamily.Windows).ShouldBe(("cmd.exe", "/c"));
        ShellCommandRunner.Shell(OsFamily.MacOS).ShouldBe(("/bin/sh", "-c"));
    }

    [Fact]
    public void Password_cipher_round_trips_and_rejects_tampering()
    {
        var data = "secret data"u8.ToArray();
        var sealedBytes = PasswordCipher.Encrypt(data, "pw");
        PasswordCipher.Decrypt(sealedBytes, "pw").ShouldBe(data);
        Should.Throw<CryptographicException>(() => PasswordCipher.Decrypt(sealedBytes, "other"));
        Should.Throw<CryptographicException>(() => PasswordCipher.Decrypt([1, 2, 3], "pw"));
        var wrongMagic = sealedBytes.ToArray();
        wrongMagic[0] ^= 1;
        Should.Throw<CryptographicException>(() => PasswordCipher.Decrypt(wrongMagic, "pw"));
        Should.Throw<ArgumentNullException>(() => PasswordCipher.Encrypt(null!, "pw"));
        Should.Throw<ArgumentException>(() => PasswordCipher.Encrypt(data, ""));
        Should.Throw<ArgumentNullException>(() => PasswordCipher.Decrypt(null!, "pw"));
        Should.Throw<ArgumentException>(() => PasswordCipher.Decrypt(data, ""));
    }
}
