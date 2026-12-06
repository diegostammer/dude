using System.Net;
using System.Text.Json.Nodes;
using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class AdminPolicyTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    [Feature("ADMN-0028")]
    public void Restrictions_come_from_the_policy_file_and_unknown_names_are_reported()
    {
        AdminPolicy.From(null).ShouldBeSameAs(AdminPolicy.None);
        var problems = new List<string>();
        var policy = AdminPolicy.From(JsonNode.Parse("""{ "restrictions": ["export", "DataEditing", "nonsense"], "exportDirectories": ["/srv/exports", " "] }""")!.AsObject(), problems);
        policy.Blocked.ShouldBe([Restriction.Export, Restriction.DataEditing], ignoreOrder: true);
        policy.Allows(Restriction.Export).ShouldBeFalse();
        policy.Allows(Restriction.Copy).ShouldBeTrue();
        policy.ExportDirectories.ShouldBe([Path.GetFullPath("/srv/exports")]);
        problems.ShouldHaveSingleItem().ShouldContain("nonsense");

        problems.Clear();
        var bad = AdminPolicy.From(JsonNode.Parse("""{ "restrictions": "export", "exportDirectories": [1] }""")!.AsObject(), problems);
        bad.Blocked.ShouldBeEmpty();
        bad.ExportDirectories.ShouldBeEmpty();
        problems.Count.ShouldBe(2);
        AdminPolicy.From(new JsonObject()).Blocked.ShouldBeEmpty();

        // A data source's own switches forbid data edits and imports on it, whatever the policy says.
        var locked = new DataSource { Restrictions = new ConnectionRestrictions { NoDataEdits = true, NoImport = true } };
        AdminPolicy.None.Allows(Restriction.DataEditing, locked).ShouldBeFalse();
        AdminPolicy.None.Allows(Restriction.Import, locked).ShouldBeFalse();
        AdminPolicy.None.Allows(Restriction.Export, locked).ShouldBeTrue();
        AdminPolicy.None.Allows(Restriction.Import, new DataSource()).ShouldBeTrue();
        policy.Allows(Restriction.Export, new DataSource()).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => AdminPolicy.ForbiddenBy(null!, Restriction.Copy));
        AdminPolicy.Name(Restriction.ScriptExecution).ShouldBe("scriptExecution");
    }

    [Fact]
    [Feature("ADMN-0028", "ADMN-0011")]
    public void The_settings_store_reads_the_restrictions_without_locking_settings_by_them()
    {
        var policyFile = _dir.Combine("policy.json");
        File.WriteAllText(policyFile, """{ "restrictions": ["copy"], "exportDirectories": ["/tmp"], "appearance": { "theme": "Dark" } }""");
        var store = new SettingsStore(_dir.Combine("settings.json"), policyFile: policyFile);
        store.Policy.ShouldBeSameAs(AdminPolicy.None);
        store.Load().ShouldBeNull();
        store.Policy.Allows(Restriction.Copy).ShouldBeFalse();
        store.LockedPaths.ShouldBe(["appearance.theme"]);

        File.WriteAllText(policyFile, """{ "restrictions": ["copy", "teleport"] }""");
        store.Load().ShouldNotBeNull().ShouldContain("teleport");
    }

    [Fact]
    [Feature("ADMN-0033")]
    public void Exports_stay_inside_the_allowed_folders_and_never_go_through_links_or_devices()
    {
        var allowed = Directory.CreateDirectory(_dir.Combine("exports")).FullName;
        var elsewhere = Directory.CreateDirectory(_dir.Combine("elsewhere")).FullName;
        var free = AdminPolicy.None;
        free.CheckExport(_dir.Combine("anywhere.csv")).ShouldBeNull();
        free.CheckExport(allowed).ShouldBe(ExportRefusal.Folder);
        free.CheckExport("/dev/null").ShouldBe(ExportRefusal.Device);
        var target = _dir.Combine("target.csv");
        File.WriteAllText(target, "x");
        var link = _dir.Combine("link.csv");
        File.CreateSymbolicLink(link, target);
        free.CheckExport(link).ShouldBe(ExportRefusal.Link);
        free.CheckExport(target).ShouldBeNull(); // an ordinary file is overwritten

        var confined = new AdminPolicy([], [allowed]);
        confined.CheckExport(Path.Combine(allowed, "rows.csv")).ShouldBeNull();
        confined.CheckExport(Path.Combine(allowed, "sub", "rows.csv")).ShouldBeNull();
        confined.CheckExport(Path.Combine(elsewhere, "rows.csv")).ShouldBe(ExportRefusal.OutsideAllowedFolders);
        confined.CheckExport(Path.Combine(allowed, "..", "elsewhere", "rows.csv")).ShouldBe(ExportRefusal.OutsideAllowedFolders);
        confined.CheckExport(allowed + "-evil" + Path.DirectorySeparatorChar + "rows.csv").ShouldBe(ExportRefusal.OutsideAllowedFolders);

        // A folder link inside the allowed folder that points outside it does not open a way out.
        var escape = Path.Combine(allowed, "escape");
        Directory.CreateSymbolicLink(escape, elsewhere);
        confined.CheckExport(Path.Combine(escape, "rows.csv")).ShouldBe(ExportRefusal.OutsideAllowedFolders);
        Should.Throw<ArgumentException>(() => free.CheckExport(" "));
    }
}

public class TrustedCommandTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private sealed class Recorder : ICommandRunner
    {
        public List<string> Ran { get; } = [];

        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Ran.Add(command);
            return Task.FromResult(new CommandResult(0, "secret", string.Empty));
        }

        public IRunningCommand Start(string command, Action<string> onOutput)
        {
            Ran.Add(command);
            return null!;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("ADMN-0018")]
    public void The_allowlist_is_an_editable_file_with_one_command_per_line()
    {
        var list = new TrustedCommands(_dir.Combine("sub", "trusted.txt"));
        list.Text.ShouldBeEmpty();
        list.All.ShouldBeEmpty();
        list.Add("  pass show db  ");
        list.Add("pass show db");
        list.Contains("pass show db").ShouldBeTrue();
        list.Text = "# comment\nfirst\n\nsecond";
        list.All.ShouldBe(["first", "second"]);
        list.Add("third");
        list.All.ShouldBe(["first", "second", "third"]);
        list.Remove("second");
        list.All.ShouldBe(["first", "third"]);
        list.Text.ShouldStartWith("# comment");
        Should.Throw<ArgumentException>(() => list.Add(" "));
    }

    [Fact]
    [Feature("ADMN-0018")]
    public async Task Untrusted_commands_are_confirmed_once_and_remembered()
    {
        var inner = new Recorder();
        var list = new TrustedCommands(_dir.Combine("trusted.txt"));
        var asked = new List<string>();
        var answer = true;
        var enabled = true;
        var runner = new TrustingCommandRunner(inner, list, (command, _) =>
        {
            asked.Add(command);
            return Task.FromResult(answer);
        }, () => enabled);

        (await runner.RunAsync("pass show db", TimeSpan.FromSeconds(1), Ct)).Output.ShouldBe("secret");
        (await runner.RunAsync("pass show db", TimeSpan.FromSeconds(1), Ct)).Succeeded.ShouldBeTrue();
        asked.ShouldBe(["pass show db"]);
        list.All.ShouldBe(["pass show db"]);

        answer = false;
        (await Should.ThrowAsync<ConnectionException>(() => runner.RunAsync("rm -rf /", TimeSpan.FromSeconds(1), Ct))).Message.ShouldContain("not trusted");
        inner.Ran.ShouldNotContain("rm -rf /");
        Should.Throw<ConnectionException>(() => runner.Start("kubectl port-forward", _ => { }));
        await Should.ThrowAsync<ConnectionException>(() => runner.ApproveAsync("kubectl port-forward", Ct));
        answer = true;
        await runner.ApproveAsync("kubectl port-forward", Ct);
        runner.Start("kubectl port-forward", _ => { });
        inner.Ran.ShouldContain("kubectl port-forward");

        runner.Confirm = null;
        await Should.ThrowAsync<ConnectionException>(() => runner.ApproveAsync("echo new", Ct));

        // Turned off, every command runs as before.
        enabled = false;
        await runner.RunAsync("echo off", TimeSpan.FromSeconds(1), Ct);
        runner.Start("echo off too", _ => { });
        inner.Ran.ShouldContain("echo off too");
        await Should.ThrowAsync<ArgumentException>(() => runner.ApproveAsync(" ", Ct));
    }
}

public class SecretManagerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Cli(CommandResult result, bool timeout = false) : ICommandRunner
    {
        public string? Last { get; private set; }

        public Task<CommandResult> RunAsync(string command, TimeSpan timeout_, CancellationToken cancellationToken = default)
        {
            Last = command;
            return timeout ? throw new TimeoutException() : Task.FromResult(result);
        }

        public IRunningCommand Start(string command, Action<string> onOutput) => throw new NotSupportedException();
    }

    private sealed class FakeVault(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body) };

    [Fact]
    [Feature("ADMN-0024")]
    public void Each_cloud_reads_its_secret_with_its_own_command_line_tool()
    {
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.AwsSecretsManager, Name = "prod/orders" })
            .ShouldBe("aws secretsmanager get-secret-value --secret-id prod/orders --query SecretString --output text");
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.AwsSecretsManager, Name = "arn:aws:secretsmanager:eu-west-1:1:secret:db", Location = "eu-west-1" })
            .ShouldEndWith("--region eu-west-1");
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.AwsParameterStore, Name = "/db/password" })
            .ShouldBe("aws ssm get-parameter --name /db/password --with-decryption --query Parameter.Value --output text");
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.AwsParameterStore, Name = "/db/password", Location = "us-east-1" }).ShouldEndWith("--region us-east-1");
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.AzureKeyVault, Name = "db-password", Location = "team-vault" })
            .ShouldBe("az keyvault secret show --vault-name team-vault --name db-password --query value --output tsv");
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.GoogleSecretManager, Name = "db-password" })
            .ShouldBe("gcloud secrets versions access latest --secret=db-password");
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.GoogleSecretManager, Name = "db-password", Location = "my-project" }).ShouldEndWith("--project=my-project");
        SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.HashiCorpVault, Name = "secret/data/db" }).ShouldBeNull();

        Should.Throw<ConnectionException>(() => SecretManagers.CommandFor(new SecretReference { Provider = SecretProvider.AzureKeyVault, Name = "db" })).Message.ShouldContain("vault name");
        Should.Throw<ConnectionException>(() => SecretManagers.CommandFor(new SecretReference { Name = "db; rm -rf ~" })).Message.ShouldContain("may only contain");
        Should.Throw<ConnectionException>(() => SecretManagers.CommandFor(new SecretReference { Name = "db", Location = "$(whoami)" }));
        Should.Throw<ArgumentNullException>(() => SecretManagers.CommandFor(null!));
    }

    [Fact]
    [Feature("ADMN-0024")]
    public async Task Command_line_secrets_give_the_password_or_a_readable_error()
    {
        var platform = Platforms.Make();
        var aws = new SecretReference { Provider = SecretProvider.AwsSecretsManager, Name = "prod/orders" };
        (await new SecretManagers(new Cli(new(0, "s3cret\n", "")), platform).GetAsync(aws, Ct)).ShouldBe("s3cret");
        (await new SecretManagers(new Cli(new(0, """{"username":"app","password":"p@ss"}""", "")), platform).GetAsync(aws, Ct)).ShouldBe("p@ss");
        (await new SecretManagers(new Cli(new(255, "", "AccessDenied")), platform).GetAsync(aws, Ct).ShouldThrowAsync<ConnectionException>()).Message.ShouldContain("AccessDenied");
        (await new SecretManagers(new Cli(new(0, "", ""), timeout: true), platform).GetAsync(aws, Ct).ShouldThrowAsync<ConnectionException>()).Message.ShouldContain("timed out");
        await Should.ThrowAsync<ArgumentNullException>(() => new SecretManagers(new Cli(new(0, "", "")), platform).GetAsync(null!, Ct));
    }

    [Fact]
    [Feature("ADMN-0024")]
    public void A_field_is_picked_out_of_a_json_secret()
    {
        SecretManagers.Pick("plain", new SecretReference()).ShouldBe("plain");
        Should.Throw<ConnectionException>(() => SecretManagers.Pick("plain", new SecretReference { Name = "s", Field = "pw" }));
        SecretManagers.Pick("""{"token":"t"}""", new SecretReference()).ShouldBe("t");
        SecretManagers.Pick("""{"a":"1","pw":"2"}""", new SecretReference { Field = "pw" }).ShouldBe("2");
        SecretManagers.Pick("""{"pin":1234}""", new SecretReference { Field = "pin" }).ShouldBe("1234");
        Should.Throw<ConnectionException>(() => SecretManagers.Pick("""{"a":"1","b":"2"}""", new SecretReference { Name = "s" })).Message.ShouldContain("no field password");
        Should.Throw<ConnectionException>(() => SecretManagers.Pick("""{"a":"1"}""", new SecretReference { Name = "s", Field = "b" }));
    }

    [Fact]
    [Feature("ADMN-0024")]
    public async Task Vault_is_read_over_http_with_the_users_token()
    {
        using var home = new TempDir();
        var platform = Platforms.Make(home: home.Path, env: new() { ["VAULT_ADDR"] = "https://vault.example.com:8200" });
        var vault = new SecretReference { Provider = SecretProvider.HashiCorpVault, Name = "secret/data/orders" };
        var cli = new Cli(new(0, "", ""));

        // No token yet.
        using var none = new FakeVault(_ => Json("{}"));
        (await new SecretManagers(cli, platform, none).GetAsync(vault, Ct).ShouldThrowAsync<ConnectionException>()).Message.ShouldContain("no token");

        // A token from "vault login" (~/.vault-token); KV version 2.
        File.WriteAllText(Path.Combine(home.Path, ".vault-token"), "file-token\n");
        using var kv2 = new FakeVault(_ => Json("""{"data":{"data":{"password":"kv2"},"metadata":{"version":3}}}"""));
        (await new SecretManagers(cli, platform, kv2).GetAsync(vault, Ct)).ShouldBe("kv2");
        kv2.Last!.RequestUri!.ToString().ShouldBe("https://vault.example.com:8200/v1/secret/data/orders");
        kv2.Last.Headers.GetValues("X-Vault-Token").ShouldBe(["file-token"]);

        // VAULT_TOKEN wins; KV version 1 and an address given on the data source.
        platform.Environment["VAULT_TOKEN"] = "env-token";
        using var kv1 = new FakeVault(_ => Json("""{"data":{"password":"kv1","data":"not-kv2"}}"""));
        (await new SecretManagers(cli, platform, kv1).GetAsync(vault with { Location = "http://127.0.0.1:8200/" }, Ct)).ShouldBe("kv1");
        kv1.Last!.RequestUri!.ToString().ShouldBe("http://127.0.0.1:8200/v1/secret/data/orders");
        kv1.Last.Headers.GetValues("X-Vault-Token").ShouldBe(["env-token"]);

        using var nested = new FakeVault(_ => Json("""{"data":{"data":{"password":"x"}}}"""));
        (await new SecretManagers(cli, platform, nested).GetAsync(vault with { Field = "data" }, Ct)).ShouldBe("""{"password":"x"}""");

        using var denied = new FakeVault(_ => Json("{}", HttpStatusCode.Forbidden));
        (await new SecretManagers(cli, platform, denied).GetAsync(vault, Ct).ShouldThrowAsync<ConnectionException>()).Message.ShouldContain("403");
        using var down = new FakeVault(_ => throw new HttpRequestException("connection refused"));
        (await new SecretManagers(cli, platform, down).GetAsync(vault, Ct).ShouldThrowAsync<ConnectionException>()).Message.ShouldContain("connection refused");
        (await new SecretManagers(cli, platform).GetAsync(vault with { Location = "http://127.0.0.1:1" }, Ct).ShouldThrowAsync<ConnectionException>())
            .Message.ShouldStartWith("HashiCorp Vault: ", Case.Sensitive, "its own HTTP client reaches no server there");

        // The address must be an http(s) address.
        platform.Environment.Remove("VAULT_ADDR");
        (await new SecretManagers(cli, platform, kv1).GetAsync(vault, Ct).ShouldThrowAsync<ConnectionException>()).Message.ShouldContain("VAULT_ADDR");
        await new SecretManagers(cli, platform, kv1).GetAsync(vault with { Location = "file:///etc/passwd" }, Ct).ShouldThrowAsync<ConnectionException>();
        new SecretManagers(cli, platform).Timeout.ShouldBe(TimeSpan.FromSeconds(30));
    }

    [Fact]
    [Feature("ADMN-0024")]
    public async Task A_data_source_takes_its_password_from_a_secret_manager()
    {
        var platform = Platforms.Make();
        var cli = new Cli(new(0, "from-azure", ""));
        var resolver = new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, cli) { SecretManagers = new SecretManagers(cli, platform) };
        var source = new DataSource
        {
            Name = "orders",
            PasswordSource = PasswordSource.SecretManager,
            Secret = new SecretReference { Provider = SecretProvider.AzureKeyVault, Name = "orders-db", Location = "team" },
        };
        (await resolver.ResolveAsync(source, source.PasswordSource, "app", new ConnectionVariables(platform, source), Ct)).ShouldBe("from-azure");
        cli.Last.ShouldStartWith("az keyvault secret show");
    }
}

public class SavedPasswordPolicyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("ADMN-0028")]
    public async Task Forbidding_saved_passwords_keeps_typed_ones_out_of_the_store()
    {
        var inner = new SessionSecretStore();
        var allowed = false;
        var store = new RestrictedSecretStore(inner, () => allowed);
        store.Persists.ShouldBeFalse();
        store.Set("a", "1");
        store.Get("a").ShouldBeNull();
        allowed = true;
        store.Set("a", "1");
        store.Get("a").ShouldBe("1");
        store.Keys.ShouldBe(["a"]);
        store.Persists.ShouldBeFalse(); // the session store never persists
        store.Delete("a").ShouldBeTrue();
        store.Inner.ShouldBeSameAs(inner);

        PasswordRequest? asked = null;
        var resolver = new CredentialResolver(store, new SessionSecretStore(), Platforms.Make(), null!, (request, _) =>
        {
            asked = request;
            return Task.FromResult<PasswordAnswer?>(new PasswordAnswer("typed", Save: true));
        })
        { SavingAllowed = () => false };
        var source = new DataSource { Name = "x", PasswordSource = PasswordSource.Prompt };
        (await resolver.ResolveAsync(source, PasswordSource.Prompt, "u", new ConnectionVariables(Platforms.Make()), Ct)).ShouldBe("typed");
        asked!.SavingAllowed.ShouldBeFalse();
        asked.CanSave.ShouldBeFalse();
        new PasswordRequest(source, "u", "connect").CanSave.ShouldBeTrue();
    }
}

public class ProtectedDataSourceTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    [Feature("ADMN-0026")]
    public void The_data_source_file_can_be_encrypted_with_a_password()
    {
        var file = _dir.Combine("data-sources.json");
        var store = new DataSourceStore(file);
        store.Save(new DataSource { Name = "orders", Host = "db.internal" });
        store.IsEncrypted.ShouldBeFalse();
        store.Unlock("anything").ShouldBeTrue(); // nothing to unlock
        store.Protect("correct horse");
        store.IsEncrypted.ShouldBeTrue();
        File.ReadAllText(file).ShouldNotContain("db.internal");

        var reopened = new DataSourceStore(file);
        reopened.IsLocked.ShouldBeTrue();
        reopened.IsEncrypted.ShouldBeTrue();
        reopened.All.ShouldBeEmpty();
        reopened.Save(new DataSource { Name = "lost" }); // refused while locked
        Should.Throw<InvalidOperationException>(() => reopened.Protect(null));
        var changed = 0;
        reopened.Changed += (_, _) => changed++;
        reopened.Unlock("wrong").ShouldBeFalse();
        reopened.Unlock("correct horse").ShouldBeTrue();
        changed.ShouldBe(1);
        reopened.All.ShouldHaveSingleItem().Host.ShouldBe("db.internal");

        // Edits stay encrypted; an empty password saves plain JSON again.
        reopened.Save(reopened.All[0] with { Database = "shop" });
        PasswordCipher.IsEncrypted(File.ReadAllBytes(file)).ShouldBeTrue();
        reopened.Protect(string.Empty);
        reopened.IsEncrypted.ShouldBeFalse();
        File.ReadAllText(file).ShouldContain("\"database\": \"shop\"");
    }

    [Fact]
    [Feature("ADMN-0027")]
    public void Administrators_supply_data_sources_the_user_cannot_change()
    {
        var admin = Directory.CreateDirectory(_dir.Combine("admin")).FullName;
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(admin, "a.json"), $$"""{ "dataSources": [ { "id": "{{id}}", "name": "warehouse", "folder": "Company", "host": "${env:WAREHOUSE_HOST}" }, { "name": " " } ] }""");
        File.WriteAllText(Path.Combine(admin, "b.json"), "{ not json");
        File.WriteAllText(Path.Combine(admin, "notes.txt"), "ignored");
        new Dude.Core.Platform.AppPaths("c", "d", "e", "f", false).ProvisionedDataSources.ShouldBeNull();
        new Dude.Core.Platform.AppPaths("c", "d", "e", "f", false, "/etc/dude").ProvisionedDataSources.ShouldBePath("/etc/dude/data-sources");
        var file = _dir.Combine("data-sources.json");
        var store = new DataSourceStore(file);
        var mine = store.Save(new DataSource { Name = "mine", Folder = "Company" });
        File.WriteAllText(Path.Combine(admin, "c.json"), $$"""{ "dataSources": [ { "id": "{{mine.Id}}", "name": "takeover" } ] }""");

        store.LoadProvisioned(null).ShouldBeEmpty();
        store.LoadProvisioned(_dir.Combine("missing")).ShouldBeEmpty();
        var problems = store.LoadProvisioned(admin);
        problems.ShouldHaveSingleItem().ShouldStartWith("b.json");
        var warehouse = store.FindByName("warehouse").ShouldNotBeNull();
        warehouse.Managed.ShouldBeTrue();
        warehouse.Host.ShouldBe("${env:WAREHOUSE_HOST}");
        store.Find(mine.Id)!.Name.ShouldBe("mine"); // an administrator file cannot take over the user's own
        store.IsReadOnly(warehouse).ShouldBeTrue();
        store.IsReadOnly(mine).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => store.IsReadOnly(null!));

        var refused = new List<DataSource?>();
        store.Refused += (_, s) => refused.Add(s);
        store.Save(warehouse with { Host = "elsewhere" }).Host.ShouldBe("${env:WAREHOUSE_HOST}");
        store.Remove(warehouse.Id).ShouldBeFalse();
        store.Move(warehouse.Id, null, "Mine");
        store.Update([warehouse.Id, mine.Id, Guid.NewGuid()], s => s with { Starred = true });
        refused.Count.ShouldBe(4);
        refused.ShouldAllBe(s => s == warehouse);
        store.Find(mine.Id)!.Starred.ShouldBeTrue();
        store.Find(warehouse.Id)!.Starred.ShouldBeFalse();

        // Folders move without the administrator's data sources; a copy is the user's own.
        store.RenameFolder("Company", "Work");
        store.Find(warehouse.Id)!.Folder.ShouldBe("Company");
        store.Find(mine.Id)!.Folder.ShouldBe("Work");
        store.DeleteFolder("Company");
        store.Find(warehouse.Id)!.Folder.ShouldBe("Company");
        store.Duplicate(warehouse.Id).Managed.ShouldBeFalse();

        // Never written to the user's file.
        File.ReadAllText(file).ShouldNotContain("warehouse\"");
        new DataSourceStore(file).All.Select(s => s.Name).ShouldBe(["mine", "warehouse (copy)"]);

        // Loading again replaces the earlier ones.
        File.Delete(Path.Combine(admin, "a.json"));
        store.LoadProvisioned(admin);
        store.FindByName("warehouse").ShouldBeNull();
    }

    [Fact]
    [Feature("ADMN-0028", "ADMN-0027")]
    public void A_policy_that_forbids_editing_refuses_every_change()
    {
        var store = new DataSourceStore(_dir.Combine("data-sources.json"));
        var source = store.Save(new DataSource { Name = "orders", Folder = "A", ConnectionType = "Test" });
        var network = store.SaveNetworkProfile(new NetworkProfile { Name = "n" });
        var credential = store.SaveCredentialProfile(new CredentialProfile { Name = "c" });
        store.CreateFolder("Empty");
        store.EditingAllowed = () => false;
        var refusals = 0;
        store.Refused += (_, s) =>
        {
            s.ShouldBeNull();
            refusals++;
        };

        store.IsReadOnly(source).ShouldBeTrue();
        store.Save(new DataSource { Name = "new" }).Name.ShouldBe("new");
        store.Save(source with { Name = "renamed" }).Name.ShouldBe("orders");
        store.Remove(source.Id).ShouldBeFalse();
        store.Duplicate(source.Id).ShouldBe(source);
        store.Update([source.Id], s => s with { Starred = true });
        store.Move(source.Id, null, "B");
        store.CreateFolder("C");
        store.RenameFolder("A", "D");
        store.MoveFolder("A", "Empty");
        store.SetFolderStyle("A", "#FF0000", null);
        store.DeleteFolder("A");
        store.SaveNetworkProfile(network with { Name = "n2" }).Name.ShouldBe("n2");
        store.SaveCredentialProfile(credential with { Name = "c2" });
        store.RemoveNetworkProfile(network.Id).ShouldBeFalse();
        store.RemoveCredentialProfile(credential.Id).ShouldBeFalse();
        store.SaveConnectionType(new ConnectionType { Name = "Mine" });
        store.RemoveConnectionType("Test", "Development");
        store.ImportText(store.ExportText([source.Id])).ShouldBeEmpty();
        refusals.ShouldBe(18);

        var reopened = new DataSourceStore(store.File);
        reopened.All.ShouldHaveSingleItem().ShouldSatisfyAllConditions(s => s.Name.ShouldBe("orders"), s => s.Folder.ShouldBe("A"), s => s.Starred.ShouldBeFalse());
        reopened.NetworkProfiles.ShouldHaveSingleItem().Name.ShouldBe("n");
        reopened.Folders.ShouldBe(["A", "Empty"]);
    }
}

public class RunCommandLineTests
{
    [Fact]
    [Feature("ADMN-0039")]
    public void Dude_run_takes_a_data_source_a_script_and_the_write_guards()
    {
        var run = CommandLineParser.Parse(["run", "--datasource", "Shop", "--file", "q.sql", "--output", "json", "--allow-writes", "--config-dir", "/tmp/x"]);
        run.Success.ShouldBeTrue();
        run.Options.Run.ShouldBe(new RunRequest("Shop", "q.sql") { Output = RunRequest.Json, AllowWrites = true });
        run.Options.ConfigDirectory.ShouldBe("/tmp/x");
        CommandLineParser.Parse(["run", "--datasource", "Shop", "--file", "-", "--allow-ddl"]).Options.Run.ShouldBe(new RunRequest("Shop", "-") { AllowDdl = true });
        CommandLineParser.Parse(["run", "--datasource", "Shop", "--file", "q.sql", "--output", "csv"]).Options.Run!.Output.ShouldBe(RunRequest.Csv);
        CommandLineParser.Parse(["run", "--file", "q.sql"]).Success.ShouldBeFalse();
        CommandLineParser.Parse(["run", "--datasource", "Shop"]).Errors.ShouldHaveSingleItem().ShouldContain("--file");
        CommandLineParser.Parse(["run", "--datasource", "Shop", "--file", "q.sql", "--output", "xml"]).Errors.ShouldHaveSingleItem().ShouldContain("xml");
        foreach (var option in new[] { "--datasource", "--file", "--output", "--allow-writes", "--allow-ddl" })
        {
            CommandLineParser.Parse([option, "x"]).Errors.ShouldContain($"Unknown option '{option}'."); // only for "run"
        }

        CommandLineParser.Parse(["q.sql"]).Options.Run.ShouldBeNull();
        CommandLineOptions.HelpText.ShouldContain("--allow-ddl");
        CommandLineParser.Parse(["--light-edit", "notes.md"]).Options.LightEdit.ShouldBe("notes.md");
        CommandLineOptions.HelpText.ShouldContain("--light-edit");
    }
}
