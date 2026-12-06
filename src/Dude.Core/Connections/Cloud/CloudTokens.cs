using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using Dude.Core.Platform;

namespace Dude.Core.Connections.Cloud;

/// <summary>
/// Cloud sign-in for databases: AWS IAM authentication tokens (RDS, Aurora), Microsoft Entra ID tokens (Azure Database
/// for PostgreSQL) and Google access tokens (Cloud SQL and AlloyDB IAM users). Access tokens are reused until shortly
/// before they expire.
/// </summary>
public sealed class CloudTokens(IPlatform platform, ICommandRunner commands)
{
    /// <summary>The scope of Azure Database for PostgreSQL tokens.</summary>
    public const string AzureScope = "https://ossrdbms-aad.database.windows.net/.default";

    /// <summary>The scope a Google service account asks for to sign in to Cloud SQL.</summary>
    public const string GoogleScope = "https://www.googleapis.com/auth/sqlservice.login";

    /// <summary>The scope of Azure SQL tokens (SQL Server data sources signing in with Azure's credential chain).</summary>
    public const string AzureSqlScope = "https://database.windows.net/.default";

    private readonly Dictionary<string, (string Token, DateTimeOffset Expires)> _cache = new(StringComparer.Ordinal);

    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Sends the HTTP requests (AWS STS and IAM Identity Center, Google's token endpoint); tests replace it.</summary>
    public HttpMessageHandler Handler { get; set; } = new HttpClientHandler();

    /// <summary>The Azure credential for a data source's settings (by default Azure's own chain: environment, managed identity, CLI, …).</summary>
    public Func<CloudSignIn, TokenCredential> AzureCredential { get; set; } = settings => new DefaultAzureCredential(new DefaultAzureCredentialOptions
    {
        TenantId = settings.AzureTenantId,
        ManagedIdentityClientId = settings.AzureClientId,
        ExcludeInteractiveBrowserCredential = !settings.AzureBrowser,
    });

    /// <summary>
    /// A token of an account linked in DUDE (account id, tenant or null, driver id): set by the application to its
    /// linked accounts. Data sources that name an account sign in with it.
    /// </summary>
    public Func<Guid, string?, string, CancellationToken, Task<string>>? AccountToken { get; set; }

    /// <summary>
    /// The token to send as the password of <paramref name="source"/> for the cloud password source <paramref name="how"/>.
    /// <paramref name="secret"/> reads the secret store (the AWS secret key); <paramref name="askCode"/> asks for an MFA code.
    /// </summary>
    public async Task<string> TokenAsync(DataSource source, PasswordSource how, string? user, Func<string, string?> secret,
        Func<string, CancellationToken, Task<string?>> askCode, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(secret);
        var settings = source.Cloud;
        using var http = new HttpClient(Handler, disposeHandler: false);
        return await GuardAsync(source.Name, async () =>
        {
            switch (how)
            {
                case PasswordSource.AwsIam:
                    var region = Region(source);
                    var credentials = await AwsCredentialsAsync(settings, source.Name, () => secret(source.AwsSecretKey), region, askCode, http, cancellationToken).ConfigureAwait(false);
                    return AwsSigner.RdsToken(credentials, region ?? throw new ConnectionException($"{source.Name}: the AWS region is not known; set it in the data source."),
                        source.Host, source.Port ?? DefaultPort(source.DriverId), user ?? throw new ConnectionException($"{source.Name}: an IAM token needs a user name."), Clock.GetUtcNow());
                case PasswordSource.AzureEntra when settings.AzureAccountId is { } account && AccountToken is { } linked:
                    return await linked(account, settings.AzureTenantId, source.DriverId, cancellationToken).ConfigureAwait(false);
                case PasswordSource.AzureEntra:
                    return await AzureTokenAsync(settings, source.DriverId == "sqlserver" ? AzureSqlScope : AzureScope, $"azure|{source.Id}", cancellationToken).ConfigureAwait(false);
                default:
                    return await GoogleTokenAsync(GoogleFile(settings), GoogleScope, http, cancellationToken).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>The port an IAM token is signed for when the data source names none: the driver's default.</summary>
    internal static int DefaultPort(string driverId) => driverId == "mysql" ? 3306 : 5432;

    /// <summary>The AWS credentials <paramref name="settings"/> name (keys, a profile or the default chain), with their role assumed.</summary>
    internal async Task<AwsCredentials> AwsCredentialsAsync(CloudSignIn settings, string name, Func<string?> secret, string? region,
        Func<string, CancellationToken, Task<string?>> askCode, HttpClient http, CancellationToken cancellationToken)
    {
        var aws = new AwsProfiles(platform, commands, http, Clock) { AskCode = askCode };
        var credentials = settings.AwsCredentials switch
        {
            AwsCredentialSource.Keys => new AwsCredentials(
                settings.AwsAccessKeyId ?? throw new ConnectionException($"{name}: no AWS access key id is set."),
                secret() ?? throw new ConnectionException($"{name}: no AWS secret access key is saved.")),
            AwsCredentialSource.Profile => await aws.ProfileAsync(settings.AwsProfile ?? "default", region, cancellationToken).ConfigureAwait(false),
            _ => await aws.DefaultAsync(region, cancellationToken).ConfigureAwait(false),
        };
        return string.IsNullOrWhiteSpace(settings.AwsRoleArn)
            ? credentials
            : await aws.AssumeRoleAsync(credentials, settings.AwsRoleArn, null, region, null, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A Microsoft Entra access token for <paramref name="scope"/>, reused until shortly before it expires.</summary>
    internal Task<string> AzureTokenAsync(CloudSignIn settings, string scope, string cacheKey, CancellationToken cancellationToken) =>
        CachedAsync($"{cacheKey}|{scope}|{JsonSerializer.Serialize(settings)}", async () =>
        {
            var token = await AzureCredential(settings).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false);
            return (token.Token, token.ExpiresOn);
        });

    /// <summary>A Google access token for <paramref name="scope"/> from a credentials file, reused until shortly before it expires.</summary>
    internal Task<string> GoogleTokenAsync(string file, string scope, HttpClient http, CancellationToken cancellationToken) =>
        CachedAsync($"google|{file}|{scope}", () => GoogleAsync(file, scope, http, cancellationToken));

    /// <summary>Runs a cloud call, turning sign-in and format failures into messages for the user.</summary>
    internal static async Task<T> GuardAsync<T>(string name, Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (CredentialUnavailableException e)
        {
            throw new ConnectionException($"{name}: no Azure sign-in is available (sign in with \"az login\", or allow browser sign-in): {e.Message}", e);
        }
        catch (CloudServices.CloudServiceException e)
        {
            throw new ConnectionException($"{name}: {e.Message}", e);
        }
        catch (AuthenticationFailedException e)
        {
            throw new ConnectionException($"{name}: Microsoft Entra sign-in failed: {e.Message}", e);
        }
        catch (Exception e) when (e is JsonException or IOException or FormatException or CryptographicException or KeyNotFoundException or InvalidOperationException or System.Xml.XmlException)
        {
            throw new ConnectionException($"{name}: cloud sign-in failed: {e.Message}", e);
        }
    }

    /// <summary>An environment variable of the platform DUDE runs on.</summary>
    internal string? Environment(string name) => platform.GetEnvironmentVariable(name);

    /// <summary>Forgets cached access tokens (after signing out, or to sign in again).</summary>
    public void Forget() => _cache.Clear();

    /// <summary>The AWS region: the data source's, AWS_REGION / AWS_DEFAULT_REGION, else the one in an RDS host name.</summary>
    public string? Region(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!string.IsNullOrWhiteSpace(source.Cloud.AwsRegion))
        {
            return source.Cloud.AwsRegion.Trim();
        }

        if ((platform.GetEnvironmentVariable("AWS_REGION") ?? platform.GetEnvironmentVariable("AWS_DEFAULT_REGION")) is { Length: > 0 } fromEnvironment)
        {
            return fromEnvironment;
        }

        var parts = source.Host.Split('.');
        var rds = Array.IndexOf(parts, "rds");
        return rds > 0 ? parts[rds - 1] : null;
    }

    /// <summary>The Google credentials file: the data source's, GOOGLE_APPLICATION_CREDENTIALS, or gcloud's application default credentials.</summary>
    public string GoogleFile(CloudSignIn settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!string.IsNullOrWhiteSpace(settings.GoogleCredentialsFile))
        {
            var file = settings.GoogleCredentialsFile.Trim();
            return file.StartsWith('~') ? platform.HomeDirectory + file[1..] : file;
        }

        return platform.GetEnvironmentVariable("GOOGLE_APPLICATION_CREDENTIALS") is { Length: > 0 } variable
            ? variable
            : platform.Os == OsFamily.Windows
                ? Path.Combine(platform.GetEnvironmentVariable("APPDATA") ?? platform.HomeDirectory, "gcloud", "application_default_credentials.json")
                : Path.Combine(platform.HomeDirectory, ".config", "gcloud", "application_default_credentials.json");
    }

    private async Task<string> CachedAsync(string key, Func<Task<(string Token, DateTimeOffset Expires)>> fetch)
    {
        if (_cache.TryGetValue(key, out var cached) && cached.Expires - Clock.GetUtcNow() > TimeSpan.FromMinutes(5))
        {
            return cached.Token;
        }

        var fresh = await fetch().ConfigureAwait(false);
        _cache[key] = fresh;
        return fresh.Token;
    }

    /// <summary>An access token from a Google credentials file: a user's refresh token, or a service account's key.</summary>
    private async Task<(string Token, DateTimeOffset Expires)> GoogleAsync(string file, string scope, HttpClient http, CancellationToken cancellationToken)
    {
        if (!File.Exists(file))
        {
            throw new ConnectionException($"No Google credentials at {file}: run \"gcloud auth application-default login\", or choose a key file.");
        }

        var json = JsonNode.Parse(await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false))!;
        var tokenUri = (string?)json["token_uri"] ?? "https://oauth2.googleapis.com/token";
        var now = Clock.GetUtcNow();
        Dictionary<string, string> form = (string?)json["type"] switch
        {
            "authorized_user" => new()
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = Required(json, "client_id"),
                ["client_secret"] = Required(json, "client_secret"),
                ["refresh_token"] = Required(json, "refresh_token"),
            },
            "service_account" => new()
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = Jwt(Required(json, "client_email"), Required(json, "private_key"), tokenUri, scope, now),
            },
            var type => throw new ConnectionException($"Google credentials of type \"{type}\" are not supported: use a user's or a service account's credentials, or the password command \"gcloud sql generate-login-token\"."),
        };
        using var content = new FormUrlEncodedContent(form);
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(new Uri(tokenUri), content, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ConnectionException($"Google's token service cannot be reached: {e.Message}", e);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ConnectionException($"Google refused the sign-in ({(int)response.StatusCode}): {text}");
            }

            var answer = JsonNode.Parse(text)!;
            return (Required(answer, "access_token"), now.AddSeconds((int?)answer["expires_in"] ?? 3600));
        }
    }

    private static string Required(JsonNode json, string name) => (string?)json[name] ?? throw new ConnectionException($"The Google credentials have no {name}.");

    /// <summary>A service account's signed JWT asking for a Cloud SQL sign-in token.</summary>
    private static string Jwt(string email, string privateKey, string audience, string scope, DateTimeOffset now)
    {
        static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new JsonObject
        {
            ["iss"] = email,
            ["scope"] = scope,
            ["aud"] = audience,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddHours(1).ToUnixTimeSeconds(),
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKey);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(header + "." + claims), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return header + "." + claims + "." + Base64Url(signature);
    }
}
