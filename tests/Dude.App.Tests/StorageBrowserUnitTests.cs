using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.CloudServices;
using Dude.Testing.Azure;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The storage browser's corners a user rarely reaches: what is missing before a credential can be made, S3 offered
/// or not, a refusal while connecting, prompts cancelled, and the storage tab without a container or a file picker
/// (against a scripted HTTP handler; the end-to-end tests run against Azurite and MinIO).
/// </summary>
public sealed class StorageBrowserUnitTests
{
    private static readonly string Key = Convert.ToBase64String(new byte[64]);

    private static (Harness H, Scripted Http) World(Func<HttpRequestMessage, HttpResponseMessage>? answer = null)
    {
        var h = new Harness();
        var http = new Scripted(answer ?? (_ => Xml("<EnumerationResults><Containers><Container><Name>c1</Name></Container></Containers><Blobs /></EnumerationResults>")));
        h.Services.CloudHandler = http;
        return (h, http);
    }

    private static HttpResponseMessage Xml(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/xml") };

    [AvaloniaFact]
    [Feature("BKUP-0004", "BKUP-0003", "CONN-0312")]
    public async Task A_credential_waits_for_a_container_and_a_secret_and_s3_is_offered_where_the_server_backs_up_to_it()
    {
        var (h, _) = World();
        using var _h = h;
        IReadOnlyList<string>? ran = null;
        var storage = new StorageBrowserViewModel(h.Services, allowS3: false) { RunStatements = s => { ran = s; return Task.CompletedTask; } };
        storage.ShowCredential.ShouldBeTrue();
        new StorageBrowserViewModel(h.Services).ShowCredential.ShouldBeFalse();
        storage.Kinds.Select(k => k.Value).ShouldBe([StorageKind.AzureBlob]);
        storage.AllowS3(true);
        storage.Kinds.Select(k => k.Value).ShouldBe([StorageKind.AzureBlob, StorageKind.S3]);
        storage.Kind = StorageKind.S3;
        storage.CredentialKinds.Select(k => k.Value).ShouldBe([UrlCredentialKind.S3AccessKey]);
        storage.CredentialKind.ShouldBe(UrlCredentialKind.S3AccessKey);
        storage.AllowS3(false);
        storage.Kind.ShouldBe(StorageKind.AzureBlob);
        storage.CredentialKind.ShouldBe(UrlCredentialKind.SharedAccessSignature);

        // Nothing to name the credential after, then no key to sign a SAS with.
        storage.CheckedUrls.ShouldBeEmpty();
        storage.ContainerUrl.ShouldBeEmpty();
        storage.CredentialStatements().ShouldBeEmpty();
        storage.Account = "acct";
        storage.Container = "c1";
        storage.ServerSas(1).ShouldBeEmpty();
        await storage.CreateCredential();
        ran.ShouldBeNull();
        storage.StatusIsError.ShouldBeTrue();
        storage.Status.ShouldBe(T("Ms.Incomplete"));
        storage.SasDays = "not a number";
        storage.AccountKey = Key;
        storage.CredentialStatements()[1].ShouldContain("&se=" + Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(365).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        storage.CredentialKind = UrlCredentialKind.ManagedIdentity;
        storage.NeedsSasDays.ShouldBeFalse();
        await storage.CreateCredential();
        ran.ShouldNotBeNull()[1].ShouldBe("CREATE CREDENTIAL [https://acct.blob.core.windows.net/c1] WITH IDENTITY = 'Managed Identity';");

        // An S3 key without its access key id is not a secret yet.
        storage.AllowS3(true);
        storage.Kind = StorageKind.S3;
        storage.Endpoint = "https://minio:9000";
        storage.CredentialStatements().ShouldBeEmpty();
        storage.AccessKey = "ak";
        storage.SecretKey = "sk";
        storage.CredentialStatements()[1].ShouldBe("CREATE CREDENTIAL [s3://minio:9000/c1] WITH IDENTITY = 'S3 Access Key', SECRET = 'ak:sk';");
    }

    [AvaloniaFact]
    [Feature("CONN-0312")]
    public async Task Connecting_without_an_account_or_with_a_refused_key_says_why_and_prompts_can_be_cancelled()
    {
        var (h, http) = World(request => request.RequestUri!.Query.Contains("comp=list", StringComparison.Ordinal) && !request.RequestUri.Query.Contains("restype", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<Error><Code>AuthorizationFailure</Code><Message>No.</Message></Error>") }
            : Xml("<EnumerationResults><Blobs><Blob><Name>x.bak</Name><Properties><Last-Modified>Sun, 06 Dec 2026 10:30:00 GMT</Last-Modified><Content-Length>3</Content-Length></Properties></Blob></Blobs></EnumerationResults>"));
        using var _h = h;
        var storage = new StorageBrowserViewModel(h.Services) { Account = "acct", AccountKey = Key };

        // A Microsoft account that is not linked: no subscriptions, no key.
        storage.Auth = StorageAuth.MicrosoftAccount;
        storage.UsesAccount.ShouldBeTrue();
        await storage.LoadSubscriptions();
        storage.StatusIsError.ShouldBeTrue();
        storage.Status.ShouldBe(T("Azure.NoAccount"));
        storage.StorageAccount = new AzureStorageAccount("acct", "/id", "https://acct.blob.core.windows.net/");
        storage.AccountKey.ShouldBeEmpty();
        await storage.Connect();
        storage.Status.ShouldBe(T("Azure.NoAccount"));
        storage.AccountKey = Key; // read already: not read again
        await storage.Connect();
        storage.Status.ShouldBe("AuthorizationFailure: No.");
        storage.StorageAccount = null;
        storage.Subscription = null;
        storage.Account.ShouldBe("acct");

        // A refused key; a SAS without a typed container is refused the same way.
        storage.Auth = StorageAuth.AccountKey;
        await storage.Connect();
        storage.Status.ShouldBe("AuthorizationFailure: No.");
        storage.IsConnected.ShouldBeFalse();
        storage.Auth = StorageAuth.SharedAccessSignature;
        storage.Sas = "sv=1&sig=2";
        await storage.Connect();
        storage.StatusIsError.ShouldBeTrue();

        // Choosing a container before connecting lists nothing; once connected, choosing one lists its blobs.
        storage.Container = "typed";
        storage.Items.ShouldBeEmpty();
        await storage.Connect();
        storage.Containers.ShouldBe(["typed"]);
        storage.Items.Single().Item.ShouldBe(new StorageItem("x.bak", 3, new DateTimeOffset(2026, 12, 6, 10, 30, 0, TimeSpan.Zero)));
        storage.Items.Single().ToString().ShouldBe("x.bak");
        storage.ServerSas(30).ShouldBe("sv=1&sig=2");
        var before = http.Requests.Count;
        storage.Container = null;
        storage.Container = string.Empty;
        storage.Container = "other";
        await Until(() => !storage.IsBusy && http.Requests.Count == before + 1, "the blobs of the other container");

        // New container: no prompt, the prompt cancelled, or left empty.
        await storage.NewContainer();
        storage.AskText = (_, _) => Task.FromResult<string?>(null);
        await storage.NewContainer();
        storage.AskText = (_, _) => Task.FromResult<string?>(string.Empty);
        await storage.NewContainer();
        storage.Containers.ShouldBe(["typed"]);
    }

    [AvaloniaFact]
    [Feature("CONN-0312")]
    public async Task The_storage_tab_does_nothing_without_a_container_a_file_picker_or_a_chosen_blob()
    {
        var (h, http) = World(_ => Xml("<EnumerationResults><Containers><Container><Name>c1</Name></Container></Containers><Blobs><Blob><Name>x.bak</Name><Properties><Last-Modified>Sun, 06 Dec 2026 10:30:00 GMT</Last-Modified><Content-Length>3</Content-Length></Properties></Blob></Blobs></EnumerationResults>"));
        using var _h = h;
        var tab = new AzureStorageViewModel(h.Services);
        tab.TabIcon.ShouldBe("Cloud");
        await tab.Upload();
        await tab.Download();
        await tab.Delete();
        http.Requests.ShouldBeEmpty();
        tab.Storage.Account = "acct";
        tab.Storage.AccountKey = Key;
        await tab.Storage.Connect();
        tab.HasItem.ShouldBeFalse();
        await tab.Upload(); // no file picker
        await tab.Download();
        tab.Storage.SelectedItem = tab.Storage.Items[0];
        tab.Storage.Items[0].IsChecked = true; // nobody listens for ticks here
        tab.Storage.CheckedUrls.ShouldBe(["https://acct.blob.core.windows.net/c1/x.bak"]);
        tab.HasItem.ShouldBeTrue();
        await tab.Download(); // no file picker
        var requests = http.Requests.Count;
        await tab.Delete(); // nobody to ask: deleted
        http.Requests.Skip(requests).First().Method.ShouldBe(HttpMethod.Delete);

        // With a file picker: nothing picked to upload, no file to save to, then the blob saved; ticks heard.
        var dialogs = new FakeFileDialogs();
        tab.Dialogs = dialogs;
        await tab.Upload();
        tab.Storage.SelectedItem = tab.Storage.Items[0];
        await tab.Download();
        var saved = Path.Combine(h.Root, "x.bak");
        dialogs.SaveAs.Enqueue(saved);
        await tab.Download();
        File.Exists(saved).ShouldBeTrue();
        var ticks = 0;
        tab.Storage.CheckedChanged += (_, _) => ticks++;
        tab.Storage.Items[0].IsChecked = !tab.Storage.Items[0].IsChecked;
        ticks.ShouldBe(1);

        // A container with no name: nothing to upload to.
        tab.Storage.Container = string.Empty;
        await tab.Upload();
        dialogs.Asked.Count(a => a == T("Storage.Upload")).ShouldBe(1);
    }

    [AvaloniaFact]
    [Feature("BKUP-0004")]
    public void A_backup_to_url_writes_format_names_no_credential_for_s3_and_follows_the_region()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "localhost" });
        var backup = new MsBackupViewModel(h.Services, source, null) { Database = "db", Destination = "URL", Credential = "legacy", MediaMode = "FORMAT", MediaName = "m" };
        backup.Url = "https://a.blob.core.windows.net/c/db.bak";
        backup.IsS3.ShouldBeFalse();
        backup.Script.ShouldStartWith("BACKUP DATABASE [db] TO URL = N'https://a.blob.core.windows.net/c/db.bak' WITH FORMAT, MEDIANAME = N'm', CHECKSUM, CREDENTIAL = N'legacy', STATS = 10;");
        backup.Url = "s3://minio:9000/b/db.bak";
        backup.IsS3.ShouldBeTrue();
        backup.Script.ShouldNotContain("CREDENTIAL");
        var changed = new List<string?>();
        backup.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        backup.Storage.Region = "sa-east-1";
        changed.ShouldContain(nameof(MsBackupViewModel.Script));
        backup.Script.ShouldContain("BACKUP_OPTIONS = N'{\"s3\": {\"region\": \"sa-east-1\"}}'");
        backup.Storage.Endpoint = "x";
        changed.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    [Feature("CONN-0312")]
    public void The_storage_tab_comes_back_with_the_session()
    {
        Dude.Core.Settings.WindowSession session;
        using (var h = new Harness())
        {
            new User(h).RunCommand("Cmd.AzureStorage");
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureStorageViewModel>().Storage.AskText.ShouldNotBeNull();
            session = h.ViewModel.CaptureSession();
        }

        using var again = new Harness();
        again.ViewModel.RestoreSession(session);
        Harness.Pump();
        again.ViewModel.Factory.OpenDocuments.OfType<AzureStorageViewModel>().ShouldHaveSingleItem();
    }

    [AvaloniaFact]
    [Feature("CONN-0312")]
    public async Task The_subscription_storage_account_suffix_and_container_are_chosen_in_the_storage_tab()
    {
        using var stub = new AzureStub();
        using var h = new Harness();
        var u = new User(h);
        h.Services.UseStub(stub);
        JsonNode Account(string name, string suffix) => new JsonObject
        {
            ["id"] = "/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.Storage/storageAccounts/" + name,
            ["name"] = name,
            ["properties"] = new JsonObject { ["primaryEndpoints"] = new JsonObject { ["blob"] = $"https://{name}.blob.{suffix}/" } },
        };
        stub.Overrides.Add(("GET", "arm.stub.test", new Regex("/providers/Microsoft.Storage/storageAccounts$"), _ => StubAnswer.Json(200, new JsonObject
        {
            ["value"] = new JsonArray(Account("acct", "core.windows.net"), Account("govacct", "core.usgovcloudapi.net")),
        })));
        stub.Overrides.Add(("POST", "arm.stub.test", new Regex("/listKeys$"), _ => StubAnswer.Json(200, new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject { ["keyName"] = "key1", ["value"] = Key }),
        })));
        var blobs = new Blobs(stub.Router);
        h.Services.CloudHandler = blobs;
        await h.Services.LinkAsync();

        u.RunCommand("Cmd.AzureStorage");
        var storage = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureStorageViewModel>().Storage;
        u.Pick(T("Storage.Auth"), T("Storage.Auth.MicrosoftAccount"));
        await Until(() => storage.Scope.Tenant is not null, "the directories");
        u.Click(u.Find<Avalonia.Controls.Button>(T("Deploy.LoadSubscriptions")));
        await Until(() => !storage.IsBusy && storage.StorageAccount is not null, "the storage accounts");
        u.Pick(T("Deploy.Subscription"), "Production (sub-prod)");
        await Until(() => !storage.IsBusy && storage.StorageAccounts.Count == 2, "the storage accounts");

        // Another cloud's account brings its storage suffix; the suffix can be typed too.
        u.Pick(T("Storage.StorageAccounts"), "govacct");
        storage.Account.ShouldBe("govacct");
        storage.Suffix.ShouldBe("core.usgovcloudapi.net");
        u.Pick(T("Storage.StorageAccounts"), "acct");
        storage.Suffix.ShouldBe("core.windows.net");
        u.Fill(T("Storage.Suffix"), "core.windows.net");

        // Connected with the key listKeys gives, then a container chosen from the list shows its blobs.
        u.Click(u.Find<Avalonia.Controls.Button>(T("Storage.Connect")));
        await Until(() => !storage.IsBusy && storage.Containers.Count == 2, "the containers");
        storage.AccountKey.ShouldBe(Key);
        u.Pick(T("Backup.Container"), "c2");
        await Until(() => !storage.IsBusy && storage.Items.Count == 1, "the blobs of c2");
        blobs.Requests.Last().ShouldContain("/c2?");
        storage.Items.Single().Name.ShouldBe("x.bak");
    }

    /// <summary>The blob service of every account (two containers, one blob each); the rest goes to the Azure stub.</summary>
    private sealed class Blobs(HttpMessageHandler arm) : DelegatingHandler(arm)
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.Host.Contains(".blob.", StringComparison.Ordinal))
            {
                return base.SendAsync(request, cancellationToken);
            }

            Requests.Add(request.RequestUri.PathAndQuery);
            return Task.FromResult(request.RequestUri.Query.Contains("restype=container", StringComparison.Ordinal)
                ? Xml("<EnumerationResults><Blobs><Blob><Name>x.bak</Name><Properties><Last-Modified>Sun, 06 Dec 2026 10:30:00 GMT</Last-Modified><Content-Length>3</Content-Length></Properties></Blob></Blobs></EnumerationResults>")
                : Xml("<EnumerationResults><Containers><Container><Name>c1</Name></Container><Container><Name>c2</Name></Container></Containers></EnumerationResults>"));
        }
    }

    private sealed class Scripted(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }
}
