using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dude.Core.CloudServices;
using Dude.Testing.Azure;

namespace Dude.Core.Tests;

/// <summary>
/// The Azure Blob Storage and S3 client: the URLs SQL Server names, requests signed with Shared Key, a SAS or AWS
/// Signature Version 4, lists read page by page, and the services' refusals (against a scripted HTTP handler; the
/// end-to-end tests run it against Azurite and MinIO).
/// </summary>
public sealed class ObjectStorageTests
{
    private const string Key = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StorageEndpoint Azure(string sas = "") => new() { Kind = StorageKind.AzureBlob, Account = " Acct ", AccountKey = Key, Sas = sas };

    private static StorageEndpoint S3(string endpoint = "https://s3.example.com:9000/") =>
        new() { Kind = StorageKind.S3, Endpoint = endpoint, Region = "eu-west-1", AccessKey = "AKID", SecretKey = "secret" };

    [Fact]
    [Feature("BKUP-0004", "CONN-0312")]
    public void Containers_and_blobs_are_named_as_sql_server_names_them()
    {
        var azure = Azure("?sv=1&sig=x") with { Suffix = " core.usgovcloudapi.net. " };
        azure.ServiceUrl.ShouldBe("https://acct.blob.core.usgovcloudapi.net");
        azure.ContainerUrl("backups").ShouldBe("https://acct.blob.core.usgovcloudapi.net/backups");
        azure.ObjectUrl("backups", "db.bak").ShouldBe("https://acct.blob.core.usgovcloudapi.net/backups/db.bak");
        azure.SasQuery.ShouldBe("sv=1&sig=x");
        var s3 = S3();
        s3.ServiceUrl.ShouldBe("https://s3.example.com:9000");
        s3.ContainerUrl("bucket").ShouldBe("s3://s3.example.com:9000/bucket");
        s3.ObjectUrl("bucket", "db.bak").ShouldBe("s3://s3.example.com:9000/bucket/db.bak");

        new AzureStorageAccount("a", "/id", "https://a.blob.core.chinacloudapi.cn/").Suffix.ShouldBe("core.chinacloudapi.cn");
        new AzureStorageAccount("a", "/id", "https://a.dfs.core.windows.net/").Suffix.ShouldBe("core.windows.net");
        new AzureStorageAccount("a", "/id", string.Empty).Suffix.ShouldBe("core.windows.net");
        new AzureStorageAccount("a", "/id", string.Empty).ToString().ShouldBe("a");
    }

    [Fact]
    [Feature("BKUP-0004", "BKUP-0003", "CONN-0312")]
    public async Task Azure_requests_are_signed_with_shared_key_and_lists_are_read_page_by_page()
    {
        var handler = new Scripted(request => (request.Method.Method, request.RequestUri!.PathAndQuery) switch
        {
            ("GET", "/?comp=list") => Xml("<EnumerationResults><Containers><Container><Name>a</Name></Container></Containers><NextMarker>m1</NextMarker></EnumerationResults>"),
            ("GET", "/?comp=list&marker=m1") => Xml("<EnumerationResults><Containers><Container><Name>b</Name></Container></Containers><NextMarker /></EnumerationResults>"),
            ("GET", "/a?restype=container&comp=list") => Xml($"<EnumerationResults><Blobs>{Blob("z.bak", 5)}</Blobs><NextMarker>p2</NextMarker></EnumerationResults>"),
            ("GET", "/a?restype=container&comp=list&marker=p2") => Xml($"<EnumerationResults><Blobs>{Blob("dir/a b.bak", 7)}</Blobs></EnumerationResults>"),
            ("PUT", "/a?restype=container") => new HttpResponseMessage(HttpStatusCode.Created),
            ("PUT", "/a/dir/a%20b.bak") => new HttpResponseMessage(HttpStatusCode.Created),
            ("PUT", "/a/empty.bak") => new HttpResponseMessage(HttpStatusCode.Created),
            ("GET", "/a/z.bak") => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("hello") },
            ("DELETE", "/a/z.bak") => new HttpResponseMessage(HttpStatusCode.Accepted),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var storage = new ObjectStorage(handler, Azure()) { Clock = () => Now };
        storage.Endpoint.Account.ShouldBe(" Acct ");

        (await storage.ContainersAsync(Ct)).ShouldBe(["a", "b"]);
        var items = await storage.ItemsAsync("a", Ct);
        items.ShouldBe([new StorageItem("dir/a b.bak", 7, Now), new StorageItem("z.bak", 5, Now)]);
        await storage.CreateContainerAsync("a", Ct);
        await using (var body = new MemoryStream("content"u8.ToArray()))
        {
            await storage.UploadAsync("a", "dir/a b.bak", body, Ct);
        }

        await using (var empty = new MemoryStream())
        {
            await storage.UploadAsync("a", "empty.bak", empty, Ct);
        }

        await using (var target = new MemoryStream())
        {
            await storage.DownloadAsync("a", "z.bak", target, Ct);
            Encoding.UTF8.GetString(target.ToArray()).ShouldBe("hello");
        }

        await storage.DeleteAsync("a", "z.bak", Ct);

        var list = handler.Requests[0];
        list.RequestUri!.Host.ShouldBe("acct.blob.core.windows.net");
        list.Headers.GetValues("x-ms-version").ShouldBe([ObjectStorage.AzureVersion]);
        list.Headers.GetValues("x-ms-date").ShouldBe(["Sun, 06 Dec 2026 10:30:00 GMT"]);
        list.Headers.Authorization!.ToString().ShouldBe("SharedKey acct:" + Sign(
            "GET\n\n\n\n\n\n\n\n\n\n\n\nx-ms-date:Sun, 06 Dec 2026 10:30:00 GMT\nx-ms-version:2021-08-06\n/acct/\ncomp:list"));
        var upload = handler.Requests.Single(r => r.RequestUri!.AbsolutePath == "/a/dir/a%20b.bak");
        upload.Headers.GetValues("x-ms-blob-type").ShouldBe(["BlockBlob"]);
        upload.Headers.Authorization!.ToString().ShouldBe("SharedKey acct:" + Sign(
            "PUT\n\n\n7\n\napplication/octet-stream\n\n\n\n\n\n\nx-ms-blob-type:BlockBlob\nx-ms-date:Sun, 06 Dec 2026 10:30:00 GMT\nx-ms-version:2021-08-06\n/acct/a/dir/a%20b.bak"));
        handler.Requests.Single(r => r.RequestUri!.AbsolutePath == "/a/empty.bak").Headers.Authorization!.ToString().ShouldBe("SharedKey acct:" + Sign(
            "PUT\n\n\n\n\napplication/octet-stream\n\n\n\n\n\n\nx-ms-blob-type:BlockBlob\nx-ms-date:Sun, 06 Dec 2026 10:30:00 GMT\nx-ms-version:2021-08-06\n/acct/a/empty.bak"));
        handler.Requests.Single(r => r.Method == HttpMethod.Put && r.RequestUri!.Query.Length > 0).Headers.Contains("x-ms-blob-type").ShouldBeFalse();
    }

    [Fact]
    [Feature("BKUP-0003", "CONN-0312")]
    public async Task A_shared_access_signature_travels_in_the_query_string_instead_of_a_signature()
    {
        var handler = new Scripted(_ => Xml("<EnumerationResults><Blobs /></EnumerationResults>"));
        var storage = new ObjectStorage(handler, Azure("?sv=2021&sig=abc"));
        (await storage.ItemsAsync("a", Ct)).ShouldBeEmpty();
        (await storage.ContainersAsync(Ct)).ShouldBeEmpty();
        await storage.DeleteAsync("a", "x", Ct);
        handler.Requests[0].RequestUri!.Query.ShouldBe("?restype=container&comp=list&sv=2021&sig=abc");
        handler.Requests[0].Headers.Authorization.ShouldBeNull();
        handler.Requests[2].RequestUri!.Query.ShouldBe("?sv=2021&sig=abc");
    }

    [Fact]
    [Feature("BKUP-0004", "BKUP-0003")]
    public async Task S3_requests_are_signed_with_signature_version_4_path_style()
    {
        var handler = new Scripted(request => (request.Method.Method, request.RequestUri!.PathAndQuery) switch
        {
            ("GET", "/") => Xml("<ListAllMyBucketsResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Buckets><Bucket><Name>b1</Name></Bucket><Bucket><Name>b2</Name></Bucket></Buckets></ListAllMyBucketsResult>"),
            ("GET", "/b1?list-type=2") => Xml($"<ListBucketResult xmlns=\"x\">{S3Object("k2", 2)}<NextContinuationToken>t/1</NextContinuationToken></ListBucketResult>"),
            ("GET", "/b1?continuation-token=t%2F1&list-type=2") => Xml($"<ListBucketResult xmlns=\"x\">{S3Object("k1", 1)}</ListBucketResult>"),
            ("PUT", "/b1") => new HttpResponseMessage(HttpStatusCode.OK),
            _ => new HttpResponseMessage(HttpStatusCode.OK),
        });
        var storage = new ObjectStorage(handler, S3()) { Clock = () => Now };
        (await storage.ContainersAsync(Ct)).ShouldBe(["b1", "b2"]);
        (await storage.ItemsAsync("b1", Ct)).Select(i => (i.Name, i.Size)).ShouldBe([("k1", 1L), ("k2", 2L)]);
        await storage.CreateContainerAsync("b1", Ct);
        await using (var body = new MemoryStream("x"u8.ToArray()))
        {
            await storage.UploadAsync("b1", "k3", body, Ct);
        }

        var list = handler.Requests[0];
        list.RequestUri!.ToString().ShouldBe("https://s3.example.com:9000/");
        list.Headers.GetValues("x-amz-content-sha256").ShouldBe(["UNSIGNED-PAYLOAD"]);
        list.Headers.GetValues("x-amz-date").ShouldBe(["20261206T103000Z"]);
        list.Headers.GetValues("Authorization").Single().ShouldStartWith("AWS4-HMAC-SHA256 Credential=AKID/20261206/eu-west-1/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature=");
        handler.Requests[3].Headers.Contains("x-ms-blob-type").ShouldBeFalse();

        // On the default port the host is signed without it.
        var plain = new Scripted(_ => Xml("<ListAllMyBucketsResult><Buckets /></ListAllMyBucketsResult>"));
        (await new ObjectStorage(plain, S3("https://s3.example.com")) { Clock = () => Now }.ContainersAsync(Ct)).ShouldBeEmpty();
        plain.Requests[0].Headers.GetValues("Authorization").Single().ShouldNotBe(list.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    [Feature("BKUP-0004", "CONN-0312")]
    public async Task Refusals_carry_the_services_own_message()
    {
        async Task<CloudServiceException> Refused(HttpStatusCode status, string body) =>
            await Should.ThrowAsync<CloudServiceException>(() => new ObjectStorage(new Scripted(_ => new HttpResponseMessage(status) { Content = new StringContent(body) }), Azure()).ContainersAsync(Ct));

        var refused = await Refused(HttpStatusCode.Forbidden, "<?xml version=\"1.0\"?><Error><Code>AuthorizationFailure</Code><Message>This request is not authorized.\nRequestId:1</Message></Error>");
        refused.Message.ShouldBe("AuthorizationFailure: This request is not authorized.");
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await Refused(HttpStatusCode.NotFound, "<Error><Code>NoSuchBucket</Code></Error>")).Message.ShouldBe("NoSuchBucket");
        (await Refused(HttpStatusCode.BadGateway, "<html>bad gateway")).Message.ShouldBe("502 BadGateway");
    }

    [Fact]
    [Feature("BKUP-0004")]
    public void A_container_sas_is_signed_with_the_account_key()
    {
        var sas = ObjectStorage.ContainerSas("Acct", Key, "backups", Now, Now.AddDays(30));
        var expected = Sign("racwdl\n2026-12-06T10:30:00Z\n2027-01-05T10:30:00Z\n/blob/acct/backups\n\n\nhttps\n2021-08-06\nc\n\n\n\n\n\n\n");
        sas.ShouldBe($"sv=2021-08-06&st=2026-12-06T10%3A30%3A00Z&se=2027-01-05T10%3A30%3A00Z&sr=c&sp=racwdl&spr=https&sig={Uri.EscapeDataString(expected)}");
        ObjectStorage.ContainerSas("acct", Key, "backups", Now, Now.AddDays(1), "rl").ShouldContain("&sp=rl&");
    }

    [Fact]
    [Feature("BKUP-0004", "CONN-0312")]
    public async Task Storage_accounts_and_their_keys_are_read_through_resource_manager()
    {
        var world = new AzureWorld();
        using var _ = world;
        var ada = await world.Accounts.AddMicrosoftAsync("Stub", SignInMethod.DeviceCode, world.Show, Ct);
        var arm = world.Accounts.Arm(ada, AzureStub.Contoso);
        const string Id = "/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.Storage/storageAccounts/";
        world.Stub.Overrides.Add(("GET", "arm.stub.test", new Regex("storageAccounts$"), _ => StubAnswer.Json(200, new JsonObject
        {
            ["value"] = new JsonArray(
                new JsonObject { ["id"] = Id + "zeta", ["name"] = "zeta", ["properties"] = new JsonObject { ["primaryEndpoints"] = new JsonObject { ["blob"] = "https://zeta.blob.core.windows.net/" } } },
                new JsonObject { ["id"] = Id + "Alpha", ["name"] = "Alpha", ["properties"] = new JsonObject() },
                new JsonObject { ["id"] = Id + "beta", ["name"] = "beta" }),
        })));
        var keys = 0;
        world.Stub.Overrides.Add(("POST", "arm.stub.test", new Regex("listKeys$"), _ => keys++ switch
        {
            0 => StubAnswer.Json(200, new JsonObject { ["keys"] = new JsonArray(new JsonObject { ["value"] = "k1" }) }),
            1 => StubAnswer.Json(200, new JsonObject { ["keys"] = new JsonArray() }),
            2 => StubAnswer.Json(200, new JsonObject()),
            3 => StubAnswer.Json(200, new JsonObject { ["keys"] = new JsonArray(new JsonObject()) }),
            _ => new StubAnswer(200, string.Empty),
        }));

        var accounts = await arm.StorageAccountsAsync("sub-prod", Ct);
        accounts.Select(a => (a.Name, a.BlobEndpoint)).ShouldBe([("Alpha", string.Empty), ("beta", string.Empty), ("zeta", "https://zeta.blob.core.windows.net/")]);
        (await arm.StorageKeyAsync(accounts[2], Ct)).ShouldBe("k1");
        for (var refused = 0; refused < 4; refused++)
        {
            (await Should.ThrowAsync<CloudServiceException>(() => arm.StorageKeyAsync(accounts[0], Ct))).Message.ShouldBe("Alpha"); // no key in the answer
        }
    }

    private static string Sign(string text) => Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(Key), Encoding.UTF8.GetBytes(text)));

    private static string Blob(string name, long size) =>
        $"<Blob><Name>{name}</Name><Properties><Last-Modified>Sun, 06 Dec 2026 10:30:00 GMT</Last-Modified><Content-Length>{size}</Content-Length></Properties></Blob>";

    private static string S3Object(string key, long size) => $"<Contents><Key>{key}</Key><LastModified>2026-12-06T10:30:00.000Z</LastModified><Size>{size}</Size></Contents>";

    private static HttpResponseMessage Xml(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/xml") };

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
