using System.Net;
using System.Security.Cryptography;
using System.Text;
using Azure.Core;
using Azure.Identity;
using Dude.Core.Connections;
using Dude.Core.Connections.Cloud;
using Dude.Core.Secrets;

namespace Dude.Core.Tests;

/// <summary>AWS Signature Version 4, AWS profiles, and the cloud tokens used as database passwords.</summary>
public class CloudSignInTests
{
    private static readonly DateTimeOffset Moment = new(2026, 11, 20, 10, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Answers HTTP requests from a script and records them.</summary>
    private sealed class Http(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return answer(request, body);
        }

        public static HttpResponseMessage Reply(string text, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(text) };
    }

    private sealed class Credential(Func<AccessToken> token) : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(token());
        }
    }

    private sealed class Commands(CommandResult result) : ICommandRunner
    {
        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default) => Task.FromResult(result);

        public IRunningCommand Start(string command, Action<string> onOutput) => throw new NotSupportedException();
    }

    private const string StsAnswer = """
        <AssumeRoleResponse><AssumeRoleResult><Credentials><AccessKeyId>ASIAROLE</AccessKeyId><SecretAccessKey>role</SecretAccessKey>
        <SessionToken>tok</SessionToken></Credentials></AssumeRoleResult></AssumeRoleResponse>
        """;

    [Fact]
    [Feature("CONN-0319")]
    public void Signatures_match_the_published_aws_examples()
    {
        // AWS's presigned URL example for S3, and its header-signing example for IAM ListUsers.
        AwsSigner.Presign(new AwsCredentials("AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"), "us-east-1", "s3", "GET", "examplebucket.s3.amazonaws.com", "/test.txt",
                new Dictionary<string, string>(), 86400, new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero), "UNSIGNED-PAYLOAD")
            .ShouldEndWith("X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404");
        var headers = AwsSigner.SignHeaders(new AwsCredentials("AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY"), "us-east-1", "iam", "GET", "/",
            new Dictionary<string, string> { ["Action"] = "ListUsers", ["Version"] = "2010-05-08" },
            new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded; charset=utf-8", ["host"] = "iam.amazonaws.com" },
            AwsSigner.EmptyPayload, new DateTimeOffset(2015, 8, 30, 12, 36, 0, TimeSpan.Zero));
        headers["Authorization"].ShouldBe("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/iam/aws4_request, SignedHeaders=content-type;host;x-amz-date, Signature=5d672d79c15b13162d9279b0855cfba6789a8edb4c82c400e06b5924a6f2b5d7");
        headers["x-amz-date"].ShouldBe("20150830T123600Z");

        // Temporary credentials sign their session token too.
        var session = new AwsCredentials("ASIA", "s", "token+/=");
        AwsSigner.SignHeaders(session, "eu-west-1", "sts", "POST", "/", new Dictionary<string, string>(), new Dictionary<string, string> { ["host"] = "sts" }, AwsSigner.Hash("x"), Moment)
            ["x-amz-security-token"].ShouldBe("token+/=");
        var token = AwsSigner.RdsToken(session, "eu-west-1", "db.cluster-x.eu-west-1.rds.amazonaws.com", 5432, "ada", Moment);
        token.ShouldStartWith("db.cluster-x.eu-west-1.rds.amazonaws.com:5432/?Action=connect&DBUser=ada&X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=ASIA%2F20261120%2Feu-west-1%2Frds-db%2Faws4_request");
        token.ShouldContain("X-Amz-Expires=900");
        token.ShouldContain("X-Amz-Security-Token=token%2B%2F%3D");
        AwsSigner.Encode("a b~é").ShouldBe("a%20b~%C3%A9");
        Should.Throw<ArgumentNullException>(() => AwsSigner.Encode(null!));
        Should.Throw<ArgumentNullException>(() => AwsSigner.RdsToken(null!, "r", "h", 1, "u", Moment));
        Should.Throw<ArgumentNullException>(() => AwsSigner.Presign(null!, "r", "s", "GET", "h", "/", new Dictionary<string, string>(), 1, Moment, "x"));
        Should.Throw<ArgumentNullException>(() => AwsSigner.Presign(session, "r", "s", "GET", "h", "/", null!, 1, Moment, "x"));
        Should.Throw<ArgumentNullException>(() => AwsSigner.SignHeaders(null!, "r", "s", "GET", "/", new Dictionary<string, string>(), new Dictionary<string, string>(), "x", Moment));
        Should.Throw<ArgumentNullException>(() => AwsSigner.SignHeaders(session, "r", "s", "GET", "/", new Dictionary<string, string>(), null!, "x", Moment));
    }

    [Fact]
    [Feature("CONN-0085", "CONN-0180", "CONN-0319")]
    public async Task Aws_profiles_give_keys_roles_with_mfa_identity_center_and_credential_processes()
    {
        using var dir = new TempDir();
        var platform = new FakePlatform { HomeDirectory = dir.Path };
        Directory.CreateDirectory(dir.Combine(".aws", "sso", "cache"));
        File.WriteAllText(dir.Combine(".aws", "config"), """
            # comment
            [default]
            region = eu-west-1
            [profile role]
            role_arn = arn:aws:iam::1:role/r
            source_profile = base
            mfa_serial = arn:aws:iam::1:mfa/ada
            role_session_name = me
            [profile role-from-env]
            role_arn = arn:aws:iam::1:role/r
            endpoint_url = https://sts.example/
            [profile loop]
            role_arn = arn:aws:iam::1:role/r
            source_profile = loop
            [profile sso]
            sso_session = corp
            sso_account_id = 111
            sso_role_name = Reader
            [sso-session corp]
            sso_start_url = https://corp.awsapps.com/start
            sso_region = eu-west-1
            [profile sso-old]
            sso_start_url = https://old.awsapps.com/start
            sso_region = us-east-1
            sso_account_id = 222
            sso_role_name = Admin
            [profile sso-no-url]
            sso_account_id = 1
            sso_role_name = R
            [profile sso-lost]
            sso_session = gone
            sso_account_id = 1
            sso_role_name = R
            [profile sso-no-region]
            sso_start_url = https://x
            sso_account_id = 1
            sso_role_name = R
            [profile process]
            credential_process = get-creds
            [profile empty]
            output = json
            """);
        File.WriteAllText(dir.Combine(".aws", "credentials"), "[base]\naws_access_key_id = AKIABASE\naws_secret_access_key = base\n[default]\naws_access_key_id = AKIADEF\naws_secret_access_key = def\naws_session_token = s\n[default]\nignored line\n");
        string Cache(string key) => dir.Combine(".aws", "sso", "cache", Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
        File.WriteAllText(Cache("corp"), """{"accessToken":"sso-token","expiresAt":"2026-11-20T11:00:00Z"}""");
        File.WriteAllText(Cache("https://old.awsapps.com/start"), """{"accessToken":"old","expiresAt":"2026-11-20T10:00:00Z"}""");
        var http = new Http((request, body) => request.RequestUri!.AbsolutePath.Contains("federation", StringComparison.Ordinal)
            ? Http.Reply("""{"roleCredentials":{"accessKeyId":"ASIASSO","secretAccessKey":"sso","sessionToken":"t"}}""")
            : body.Contains("RoleSessionName=me", StringComparison.Ordinal) ? Http.Reply(StsAnswer) : Http.Reply("<Error>denied</Error>", HttpStatusCode.Forbidden));
        var codes = new Queue<string?>(["123456", null]);
        using var client = new HttpClient(http);
        var aws = new AwsProfiles(platform, new Commands(new CommandResult(0, """{"Version":1,"AccessKeyId":"AKIAPROC","SecretAccessKey":"proc"}""", string.Empty)), client, new Clock(Moment))
        {
            AskCode = (_, _) => Task.FromResult(codes.Dequeue()),
        };
        aws.ProfileNames.ShouldBe(["base", "default", "empty", "loop", "process", "role", "role-from-env", "sso", "sso-lost", "sso-no-region", "sso-no-url", "sso-old"]);
        aws.Profile("default")["region"].ShouldBe("eu-west-1");

        (await aws.DefaultAsync(null, Ct)).ShouldBe(new AwsCredentials("AKIADEF", "def", "s"));
        platform.Environment["AWS_ACCESS_KEY_ID"] = "AKIAENV";
        platform.Environment["AWS_SECRET_ACCESS_KEY"] = "env";
        (await aws.DefaultAsync(null, Ct)).ShouldBe(new AwsCredentials("AKIAENV", "env"));
        platform.Environment["AWS_PROFILE"] = "base";
        platform.Environment["AWS_ACCESS_KEY_ID"] = string.Empty;
        (await aws.DefaultAsync(null, Ct)).ShouldBe(new AwsCredentials("AKIABASE", "base"));
        platform.Environment.Remove("AWS_ACCESS_KEY_ID");
        (await aws.DefaultAsync(null, Ct)).AccessKeyId.ShouldBe("AKIABASE");
        platform.Environment["AWS_ACCESS_KEY_ID"] = "AKIAENV";
        platform.Environment["AWS_SECRET_ACCESS_KEY"] = string.Empty;
        (await aws.DefaultAsync(null, Ct)).AccessKeyId.ShouldBe("AKIABASE");

        // A role with an MFA code; without a code, nothing is asked of STS.
        (await aws.ProfileAsync("role", "eu-west-1", Ct)).ShouldBe(new AwsCredentials("ASIAROLE", "role", "tok"));
        var sts = http.Requests.Single();
        sts.Request.RequestUri!.ToString().ShouldBe("https://sts.eu-west-1.amazonaws.com/");
        sts.Body.ShouldContain("TokenCode=123456");
        sts.Request.Headers.GetValues("Authorization").Single().ShouldContain("Credential=AKIABASE/20261120/eu-west-1/sts/aws4_request");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("role", null, Ct))).Message.ShouldContain("No MFA code");
        var asksNothing = new AwsProfiles(platform, new Commands(new CommandResult(0, string.Empty, string.Empty)), client, new Clock(Moment));
        (await Should.ThrowAsync<ConnectionException>(() => asksNothing.ProfileAsync("role", null, Ct))).Message.ShouldContain("No MFA code", customMessage: "nobody to ask by default");

        // A role from the default chain (here the base profile) with its own STS endpoint, which refuses.
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("role-from-env", null, Ct))).Message.ShouldContain("refused the request (403)");
        http.Requests[^1].Request.RequestUri!.ToString().ShouldBe("https://sts.example/");
        platform.Environment["AWS_ENDPOINT_URL"] = "https://all.example/";
        await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("role-from-env", null, Ct));
        http.Requests[^1].Request.RequestUri!.ToString().ShouldBe("https://all.example/");
        platform.Environment.Remove("AWS_ENDPOINT_URL");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("loop", null, Ct))).Message.ShouldContain("refers to itself");

        // IAM Identity Center from the "aws sso login" cache: a session, an expired legacy sign-in, missing settings.
        (await aws.ProfileAsync("sso", null, Ct)).ShouldBe(new AwsCredentials("ASIASSO", "sso", "t"));
        var federation = http.Requests[^1].Request;
        federation.RequestUri!.ToString().ShouldBe("https://portal.sso.eu-west-1.amazonaws.com/federation/credentials?account_id=111&role_name=Reader");
        federation.Headers.GetValues("x-amz-sso_bearer_token").Single().ShouldBe("sso-token");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("sso-old", null, Ct))).Message.ShouldContain("expired");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("sso-no-url", null, Ct))).Message.ShouldContain("sso_start_url");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("sso-no-region", null, Ct))).Message.ShouldContain("sso_region");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("sso-lost", null, Ct))).Message.ShouldContain("sso_start_url", Case.Sensitive, "a session section that is not there has no settings");
        File.Delete(Cache("corp"));
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("sso", null, Ct))).Message.ShouldContain("aws sso login");
        platform.Environment["AWS_ENDPOINT_URL_SSO"] = "https://portal.example/";
        File.WriteAllText(Cache("corp"), """{"accessToken":"sso-token","expiresAt":"2026-11-20T11:00:00Z"}""");
        await aws.ProfileAsync("sso", null, Ct);
        http.Requests[^1].Request.RequestUri!.Host.ShouldBe("portal.example");

        (await aws.ProfileAsync("process", null, Ct)).ShouldBe(new AwsCredentials("AKIAPROC", "proc"));
        var failing = new AwsProfiles(platform, new Commands(new CommandResult(1, string.Empty, "expired")), client, new Clock(Moment));
        (await Should.ThrowAsync<ConnectionException>(() => failing.ProfileAsync("process", null, Ct))).Message.ShouldContain("credential process of AWS profile process failed (exit code 1). expired");
        var withToken = new AwsProfiles(platform, new Commands(new CommandResult(0, """{"AccessKeyId":"ASIAPROC","SecretAccessKey":"proc","SessionToken":"st"}""", string.Empty)), client, new Clock(Moment));
        (await withToken.ProfileAsync("process", null, Ct)).ShouldBe(new AwsCredentials("ASIAPROC", "proc", "st"));
        var noKey = new AwsProfiles(platform, new Commands(new CommandResult(0, "{}", string.Empty)), client, new Clock(Moment));
        (await Should.ThrowAsync<ConnectionException>(() => noKey.ProfileAsync("process", null, Ct))).Message.ShouldContain("no AccessKeyId");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("empty", null, Ct))).Message.ShouldContain("no keys, role");
        (await Should.ThrowAsync<ConnectionException>(() => aws.ProfileAsync("missing", null, Ct))).Message.ShouldContain("no AWS profile named missing");

        // Unreachable services and the explicit file locations.
        var down = new AwsProfiles(platform, new Commands(new CommandResult(0, string.Empty, string.Empty)), new HttpClient(new Http((_, _) => throw new HttpRequestException("offline"))), new Clock(Moment));
        (await Should.ThrowAsync<ConnectionException>(() => down.AssumeRoleAsync(new AwsCredentials("a", "b"), "arn", null, null, "s", null, Ct))).Message.ShouldContain("AWS STS cannot be reached: offline");
        platform.Environment["AWS_CONFIG_FILE"] = dir.Combine("nowhere");
        platform.Environment["AWS_SHARED_CREDENTIALS_FILE"] = dir.Combine("nowhere");
        aws.ProfileNames.ShouldBeEmpty();
        await Should.ThrowAsync<ArgumentNullException>(() => aws.AssumeRoleAsync(null!, "arn", null, null, null, null, Ct));
    }

    private static (CloudTokens Tokens, FakePlatform Platform, Clock Clock, Http Http, TempDir Dir) Tokens(Func<HttpRequestMessage, string, HttpResponseMessage>? answer = null)
    {
        var dir = new TempDir();
        var platform = new FakePlatform { HomeDirectory = dir.Path };
        var clock = new Clock(Moment);
        var http = new Http(answer ?? ((_, _) => Http.Reply(StsAnswer)));
        return (new CloudTokens(platform, new Commands(new CommandResult(0, string.Empty, string.Empty))) { Clock = clock, Handler = http }, platform, clock, http, dir);
    }

    private static Func<string, CancellationToken, Task<string?>> NoCode => (_, _) => Task.FromResult<string?>(null);

    [Fact]
    [Feature("CONN-0319", "CONN-0085", "CONN-0328")]
    public async Task Aws_tokens_come_from_keys_profiles_or_the_default_chain_with_an_optional_role()
    {
        var (tokens, platform, _, http, dir) = Tokens();
        using (dir)
        {
            var source = new DataSource { Name = "rds", Host = "db.abc.eu-central-1.rds.amazonaws.com", Port = 5433, Cloud = new CloudSignIn { AwsCredentials = AwsCredentialSource.Keys, AwsAccessKeyId = "AKIAKEY" } };
            var token = await tokens.TokenAsync(source, PasswordSource.AwsIam, "ada", _ => "secret", NoCode, Ct);
            token.ShouldBe(AwsSigner.RdsToken(new AwsCredentials("AKIAKEY", "secret"), "eu-central-1", source.Host, 5433, "ada", Moment));
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source with { Cloud = source.Cloud with { AwsAccessKeyId = null } }, PasswordSource.AwsIam, "ada", _ => "s", NoCode, Ct))).Message.ShouldContain("no AWS access key id");
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source, PasswordSource.AwsIam, "ada", _ => null, NoCode, Ct))).Message.ShouldContain("no AWS secret access key");
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source, PasswordSource.AwsIam, null, _ => "s", NoCode, Ct))).Message.ShouldContain("needs a user name");
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source with { Host = "localhost" }, PasswordSource.AwsIam, "ada", _ => "s", NoCode, Ct))).Message.ShouldContain("region is not known");

            // A role named in the data source is assumed in its region.
            var withRole = source with { Port = null, Cloud = source.Cloud with { AwsRoleArn = "arn:aws:iam::1:role/db", AwsRegion = " us-west-2 " } };
            (await tokens.TokenAsync(withRole, PasswordSource.AwsIam, "ada", _ => "secret", NoCode, Ct))
                .ShouldBe(AwsSigner.RdsToken(new AwsCredentials("ASIAROLE", "role", "tok"), "us-west-2", source.Host, 5432, "ada", Moment));
            http.Requests.Single().Request.RequestUri!.Host.ShouldBe("sts.us-west-2.amazonaws.com");
            (await tokens.TokenAsync(source with { Port = null, DriverId = "mysql" }, PasswordSource.AwsIam, "ada", _ => "secret", NoCode, Ct))
                .ShouldBe(AwsSigner.RdsToken(new AwsCredentials("AKIAKEY", "secret"), "eu-central-1", source.Host, 3306, "ada", Moment), "MySQL's port when none is set");

            // Profiles and the default chain read ~/.aws; the region may come from the environment.
            Directory.CreateDirectory(dir.Combine(".aws"));
            File.WriteAllText(dir.Combine(".aws", "credentials"), "[default]\naws_access_key_id = AKIADEF\naws_secret_access_key = d\n[dev]\naws_access_key_id = AKIADEV\naws_secret_access_key = v\n");
            platform.Environment["AWS_DEFAULT_REGION"] = "ap-south-1";
            var local = source with { Host = "localhost", Cloud = new CloudSignIn { AwsCredentials = AwsCredentialSource.Profile, AwsProfile = "dev" } };
            (await tokens.TokenAsync(local, PasswordSource.AwsIam, "ada", _ => null, NoCode, Ct)).ShouldContain("X-Amz-Credential=AKIADEV%2F20261120%2Fap-south-1");
            (await tokens.TokenAsync(local with { Cloud = new CloudSignIn { AwsCredentials = AwsCredentialSource.Profile } }, PasswordSource.AwsIam, "ada", _ => null, NoCode, Ct)).ShouldContain("AKIADEF");
            platform.Environment["AWS_REGION"] = "sa-east-1";
            (await tokens.TokenAsync(local with { Cloud = new CloudSignIn() }, PasswordSource.AwsIam, "ada", _ => null, NoCode, Ct)).ShouldContain("AKIADEF%2F20261120%2Fsa-east-1");
            tokens.Region(new DataSource { Host = "rds" }).ShouldBe("sa-east-1");
            platform.Environment.Clear();
            tokens.Region(new DataSource { Host = "rds.amazonaws.com" }).ShouldBeNull();
            Should.Throw<ArgumentNullException>(() => tokens.Region(null!));
            await Should.ThrowAsync<ArgumentNullException>(() => tokens.TokenAsync(null!, PasswordSource.AwsIam, "u", _ => null, NoCode, Ct));
            await Should.ThrowAsync<ArgumentNullException>(() => tokens.TokenAsync(source, PasswordSource.AwsIam, "u", null!, NoCode, Ct));
        }
    }

    [Fact]
    [Feature("CONN-0319", "CONN-0180")]
    public async Task Azure_tokens_come_from_the_credential_and_are_reused_until_they_expire()
    {
        var (tokens, _, clock, _, dir) = Tokens();
        using (dir)
        {
            var expires = Moment.AddHours(1);
            var credential = new Credential(() => new AccessToken("entra-" + expires.ToUnixTimeSeconds(), expires));
            CloudSignIn? asked = null;
            tokens.AzureCredential = settings =>
            {
                asked = settings;
                return credential;
            };
            var source = new DataSource { Name = "az", Cloud = new CloudSignIn { AzureTenantId = "t" } };
            var first = await tokens.TokenAsync(source, PasswordSource.AzureEntra, "u", _ => null, NoCode, Ct);
            (await tokens.TokenAsync(source, PasswordSource.AzureEntra, "u", _ => null, NoCode, Ct)).ShouldBe(first);
            credential.Calls.ShouldBe(1);
            asked!.AzureTenantId.ShouldBe("t");
            clock.Now = Moment.AddMinutes(56);
            expires = Moment.AddHours(2);
            (await tokens.TokenAsync(source, PasswordSource.AzureEntra, "u", _ => null, NoCode, Ct)).ShouldNotBe(first);
            tokens.Forget();
            await tokens.TokenAsync(source, PasswordSource.AzureEntra, "u", _ => null, NoCode, Ct);
            credential.Calls.ShouldBe(3);

            tokens.AzureCredential = _ => new Credential(() => throw new CredentialUnavailableException("no az login"));
            tokens.Forget();
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source, PasswordSource.AzureEntra, "u", _ => null, NoCode, Ct))).Message.ShouldContain("no Azure sign-in is available");
            tokens.AzureCredential = _ => new Credential(() => throw new AuthenticationFailedException("bad secret"));
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source, PasswordSource.AzureEntra, "u", _ => null, NoCode, Ct))).Message.ShouldContain("Microsoft Entra sign-in failed: bad secret");

            // The real default: Azure's own chain, built from the data source's settings (no sign-in is attempted here).
            new CloudTokens(new FakePlatform(), new Commands(new CommandResult(0, string.Empty, string.Empty))).AzureCredential(new CloudSignIn { AzureBrowser = true })
                .ShouldBeOfType<DefaultAzureCredential>();
        }
    }

    [Fact]
    [Feature("CONN-0319")]
    public async Task Google_tokens_come_from_user_or_service_account_credentials()
    {
        var (tokens, platform, _, http, dir) = Tokens((request, body) => body.Contains("refresh_token=bad", StringComparison.Ordinal)
            ? Http.Reply("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest)
            : Http.Reply(body.Contains("jwt-bearer", StringComparison.Ordinal) ? """{"access_token":"ya29.sa"}""" : """{"access_token":"ya29.user","expires_in":3599}"""));
        using (dir)
        {
            var user = dir.Combine("user.json");
            File.WriteAllText(user, """{"type":"authorized_user","client_id":"c","client_secret":"s","refresh_token":"r"}""");
            var source = new DataSource { Name = "gcp", Cloud = new CloudSignIn { GoogleCredentialsFile = user } };
            (await tokens.TokenAsync(source, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct)).ShouldBe("ya29.user");
            http.Requests.Single().Request.RequestUri!.ToString().ShouldBe("https://oauth2.googleapis.com/token");

            using var rsa = RSA.Create(2048);
            var account = dir.Combine("sa.json");
            File.WriteAllText(account, System.Text.Json.JsonSerializer.Serialize(new { type = "service_account", client_email = "sa@p.iam.gserviceaccount.com", private_key = rsa.ExportPkcs8PrivateKeyPem(), token_uri = "https://token.example/t" }));
            (await tokens.TokenAsync(source with { Cloud = new CloudSignIn { GoogleCredentialsFile = account } }, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct)).ShouldBe("ya29.sa");
            var jwt = System.Web.HttpUtility.ParseQueryString(http.Requests[^1].Body)["assertion"]!.Split('.');
            static byte[] Decode(string part) => Convert.FromBase64String(part.Replace('-', '+').Replace('_', '/') + new string('=', (4 - (part.Length % 4)) % 4));
            Encoding.UTF8.GetString(Decode(jwt[1])).ShouldContain(CloudTokens.GoogleScope);
            rsa.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), Decode(jwt[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).ShouldBeTrue();

            var bad = dir.Combine("bad.json");
            File.WriteAllText(bad, """{"type":"authorized_user","client_id":"c","client_secret":"s","refresh_token":"bad"}""");
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source with { Cloud = new CloudSignIn { GoogleCredentialsFile = bad } }, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct)))
                .Message.ShouldContain("Google refused the sign-in (400)");
            var external = dir.Combine("external.json");
            File.WriteAllText(external, """{"type":"external_account"}""");
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source with { Cloud = new CloudSignIn { GoogleCredentialsFile = external } }, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct)))
                .Message.ShouldContain("\"external_account\" are not supported");
            var incomplete = dir.Combine("incomplete.json");
            File.WriteAllText(incomplete, """{"type":"authorized_user"}""");
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source with { Cloud = new CloudSignIn { GoogleCredentialsFile = incomplete } }, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct)))
                .Message.ShouldContain("no client_id");
            var broken = dir.Combine("broken.json");
            File.WriteAllText(broken, "{not json");
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source with { Cloud = new CloudSignIn { GoogleCredentialsFile = broken } }, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct)))
                .Message.ShouldContain("cloud sign-in failed");

            // Where the credentials file is looked for.
            (await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(new DataSource { Name = "adc" }, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct)))
                .Message.ShouldContain("gcloud auth application-default login");
            tokens.GoogleFile(new CloudSignIn { GoogleCredentialsFile = "~/k.json" }).ShouldBe(dir.Path + "/k.json");
            tokens.GoogleFile(new CloudSignIn()).ShouldBe(Path.Combine(dir.Path, ".config", "gcloud", "application_default_credentials.json"));
            platform.Os = Platform.OsFamily.Windows;
            tokens.GoogleFile(new CloudSignIn()).ShouldBe(Path.Combine(dir.Path, "gcloud", "application_default_credentials.json"));
            platform.Environment["APPDATA"] = "/appdata";
            tokens.GoogleFile(new CloudSignIn()).ShouldBe(Path.Combine("/appdata", "gcloud", "application_default_credentials.json"));
            platform.Environment["GOOGLE_APPLICATION_CREDENTIALS"] = "/keys/adc.json";
            tokens.GoogleFile(new CloudSignIn()).ShouldBe("/keys/adc.json");
            Should.Throw<ArgumentNullException>(() => tokens.GoogleFile(null!));

            var offline = new CloudTokens(platform, new Commands(new CommandResult(0, string.Empty, string.Empty))) { Handler = new Http((_, _) => throw new HttpRequestException("offline")) };
            (await Should.ThrowAsync<ConnectionException>(() => offline.TokenAsync(source, PasswordSource.GoogleCloud, "u", _ => null, NoCode, Ct))).Message.ShouldContain("cannot be reached: offline");
        }
    }

    [Fact]
    [Feature("CONN-0319", "CONN-0180")]
    public async Task The_credential_resolver_asks_the_cloud_for_tokens_and_for_mfa_codes()
    {
        var platform = new FakePlatform();
        var saved = new SessionSecretStore();
        var asked = new List<PasswordRequest>();
        var resolver = new CredentialResolver(saved, new SessionSecretStore(), platform, new ShellCommandRunner(platform), (request, _) =>
        {
            asked.Add(request);
            return Task.FromResult<PasswordAnswer?>(new PasswordAnswer("246810", true));
        }, new CloudTokens(platform, new ShellCommandRunner(platform)) { AzureCredential = _ => new Credential(() => new AccessToken("entra", DateTimeOffset.UtcNow.AddHours(1))) });
        var source = new DataSource { Name = "s", PasswordStorage = PasswordStorage.Forever };
        var variables = new ConnectionVariables(platform, source);
        (await resolver.ResolveAsync(source, PasswordSource.AzureEntra, "u", variables, Ct)).ShouldBe("entra");

        // An MFA code is asked through the password prompt, never to be saved.
        var codes = new CredentialResolver(saved, new SessionSecretStore(), platform, new ShellCommandRunner(platform), (request, _) =>
        {
            asked.Add(request);
            return Task.FromResult<PasswordAnswer?>(new PasswordAnswer("246810", true));
        });
        (await Should.ThrowAsync<ConnectionException>(() => codes.ResolveAsync(source, PasswordSource.GoogleCloud, "u", variables, Ct))).Message.ShouldContain("cloud sign-in is not available");

        // An AWS role that needs MFA: the resolver asks for the code while it signs in.
        using var dir = new TempDir();
        var home = new FakePlatform { HomeDirectory = dir.Path };
        Directory.CreateDirectory(dir.Combine(".aws"));
        File.WriteAllText(dir.Combine(".aws", "config"), "[profile role]\nrole_arn = arn:aws:iam::1:role/r\nsource_profile = base\nmfa_serial = arn:aws:iam::1:mfa/ada\n");
        File.WriteAllText(dir.Combine(".aws", "credentials"), "[base]\naws_access_key_id = AKIABASE\naws_secret_access_key = base\n");
        var aws = new CloudTokens(home, new Commands(new CommandResult(0, string.Empty, string.Empty))) { Handler = new Http((_, _) => Http.Reply(StsAnswer)), Clock = new Clock(Moment) };
        var mfaAsked = new List<PasswordRequest>();
        var withMfa = new CredentialResolver(saved, new SessionSecretStore(), home, new ShellCommandRunner(home), (request, _) =>
        {
            mfaAsked.Add(request);
            return Task.FromResult<PasswordAnswer?>(new PasswordAnswer("135790", false));
        }, aws);
        var rds = new DataSource { Name = "rds", Host = "db.example", Port = 5432, Cloud = new CloudSignIn { AwsCredentials = AwsCredentialSource.Profile, AwsProfile = "role", AwsRegion = "eu-west-1" } };
        (await withMfa.ResolveAsync(rds, PasswordSource.AwsIam, "u", new ConnectionVariables(home, rds), Ct)).ShouldStartWith("db.example:5432/?");
        mfaAsked.ShouldHaveSingleItem().Source.PasswordStorage.ShouldBe(PasswordStorage.Never, "a code is never saved");
        var mfa = typeof(CredentialResolver).GetMethod("AskCodeAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        (await (Task<string?>)mfa.Invoke(codes, [source, "u", "MFA code for x", Ct])!).ShouldBe("246810");
        asked.Single().CanSave.ShouldBeFalse();
        saved.Keys.ShouldBeEmpty();
        var silent = new CredentialResolver(saved, new SessionSecretStore(), platform, new ShellCommandRunner(platform));
        (await (Task<string?>)mfa.Invoke(silent, [source, "u", "MFA", Ct])!).ShouldBeNull();
        var cancelled = new CredentialResolver(saved, new SessionSecretStore(), platform, new ShellCommandRunner(platform), (_, _) => Task.FromResult<PasswordAnswer?>(null));
        (await (Task<string?>)mfa.Invoke(cancelled, [source, "u", "MFA", Ct])!).ShouldBeNull();
    }

    [Fact]
    public void Ini_files_are_read_section_by_section()
    {
        using var dir = new TempDir();
        var file = dir.Combine("x.ini");
        Ini.Read(file).ShouldBeEmpty();
        File.WriteAllText(file, "orphan = 1\n[a]\nk = v = w\n; note\n# note\n=nokey\n[a]\nj = 2\n");
        var sections = Ini.Read(file);
        sections.Keys.ShouldBe(["a"]);
        sections["a"].ShouldBe(new Dictionary<string, string> { ["k"] = "v = w", ["j"] = "2" });
    }
}
