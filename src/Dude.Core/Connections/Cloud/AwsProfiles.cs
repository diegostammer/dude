using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Dude.Core.Platform;

namespace Dude.Core.Connections.Cloud;

/// <summary>
/// Finds AWS credentials the way the AWS tools do: environment variables, ~/.aws/credentials and ~/.aws/config profiles
/// with static keys, a credential process, IAM Identity Center (from the "aws sso login" cache) or a role to assume
/// (with an MFA code when the profile names an MFA device).
/// </summary>
public sealed class AwsProfiles(IPlatform platform, ICommandRunner commands, HttpClient http, TimeProvider clock)
{
    /// <summary>Asks the user for a one-time code (the prompt text); null cancels.</summary>
    public Func<string, CancellationToken, Task<string?>> AskCode { get; init; } = (_, _) => Task.FromResult<string?>(null);

    private string Home => platform.HomeDirectory;

    public string CredentialsFile => platform.GetEnvironmentVariable("AWS_SHARED_CREDENTIALS_FILE") ?? Path.Combine(Home, ".aws", "credentials");

    public string ConfigFile => platform.GetEnvironmentVariable("AWS_CONFIG_FILE") ?? Path.Combine(Home, ".aws", "config");

    /// <summary>The profile names of the config and credentials files.</summary>
    public IReadOnlyList<string> ProfileNames =>
    [
        .. Ini.Read(ConfigFile).Keys.Where(k => k == "default" || k.StartsWith("profile ", StringComparison.Ordinal)).Select(k => k == "default" ? k : k[8..].Trim())
            .Concat(Ini.Read(CredentialsFile).Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
    ];

    /// <summary>The settings of a profile: its config section, overridden by its credentials section.</summary>
    public IReadOnlyDictionary<string, string> Profile(string name)
    {
        var config = Ini.Read(ConfigFile);
        var section = new Dictionary<string, string>(config.GetValueOrDefault(name == "default" ? "default" : "profile " + name) ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in Ini.Read(CredentialsFile).GetValueOrDefault(name) ?? [])
        {
            section[key] = value;
        }

        return section;
    }

    /// <summary>The default chain: AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY, else the AWS_PROFILE (or "default") profile.</summary>
    public Task<AwsCredentials> DefaultAsync(string? region, CancellationToken cancellationToken) =>
        platform.GetEnvironmentVariable("AWS_ACCESS_KEY_ID") is { Length: > 0 } key && platform.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY") is { Length: > 0 } secret
            ? Task.FromResult(new AwsCredentials(key, secret, platform.GetEnvironmentVariable("AWS_SESSION_TOKEN")))
            : ProfileAsync(platform.GetEnvironmentVariable("AWS_PROFILE") ?? "default", region, cancellationToken);

    /// <summary>The credentials of a named profile.</summary>
    public async Task<AwsCredentials> ProfileAsync(string name, string? region, CancellationToken cancellationToken, int depth = 0)
    {
        if (depth > 5)
        {
            throw new ConnectionException($"The AWS profile {name} refers to itself through source_profile.");
        }

        var profile = Profile(name);
        if (profile.Count == 0)
        {
            throw new ConnectionException($"There is no AWS profile named {name} in {ConfigFile} or {CredentialsFile}.");
        }

        if (profile.TryGetValue("role_arn", out var role))
        {
            var source = profile.TryGetValue("source_profile", out var sourceProfile)
                ? await ProfileAsync(sourceProfile, region, cancellationToken, depth + 1).ConfigureAwait(false)
                : await DefaultAsync(region, cancellationToken).ConfigureAwait(false);
            return await AssumeRoleAsync(source, role, profile.GetValueOrDefault("mfa_serial"), region ?? profile.GetValueOrDefault("region"),
                profile.GetValueOrDefault("role_session_name"), profile.GetValueOrDefault("endpoint_url"), cancellationToken).ConfigureAwait(false);
        }

        if (profile.TryGetValue("sso_account_id", out var account) && profile.TryGetValue("sso_role_name", out var ssoRole))
        {
            return await SsoAsync(profile, account, ssoRole, cancellationToken).ConfigureAwait(false);
        }

        if (profile.TryGetValue("credential_process", out var process))
        {
            var result = await commands.RunAsync(process, TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new ConnectionException($"The credential process of AWS profile {name} failed (exit code {result.ExitCode}). {result.Error}".TrimEnd());
            }

            using var json = JsonDocument.Parse(result.Output);
            return new AwsCredentials(Text(json.RootElement, "AccessKeyId"), Text(json.RootElement, "SecretAccessKey"),
                json.RootElement.TryGetProperty("SessionToken", out var token) ? token.GetString() : null);
        }

        if (profile.TryGetValue("aws_access_key_id", out var id) && profile.TryGetValue("aws_secret_access_key", out var key))
        {
            return new AwsCredentials(id, key, profile.GetValueOrDefault("aws_session_token"));
        }

        throw new ConnectionException($"The AWS profile {name} has no keys, role, IAM Identity Center account or credential process.");
    }

    /// <summary>Temporary credentials of a role, from AWS STS (asking for an MFA code when <paramref name="mfaSerial"/> is set).</summary>
    public async Task<AwsCredentials> AssumeRoleAsync(AwsCredentials source, string roleArn, string? mfaSerial, string? region, string? sessionName, string? endpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        region ??= "us-east-1";
        var form = new Dictionary<string, string>
        {
            ["Action"] = "AssumeRole",
            ["Version"] = "2011-06-15",
            ["RoleArn"] = roleArn,
            ["RoleSessionName"] = sessionName ?? "dude-" + clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        };
        if (mfaSerial is not null)
        {
            form["SerialNumber"] = mfaSerial;
            form["TokenCode"] = await AskCode($"MFA code for {mfaSerial}", cancellationToken).ConfigureAwait(false)
                ?? throw new ConnectionException("No MFA code was given.");
        }

        var url = new Uri(platform.GetEnvironmentVariable("AWS_ENDPOINT_URL_STS") ?? platform.GetEnvironmentVariable("AWS_ENDPOINT_URL") ?? endpoint ?? $"https://sts.{region}.amazonaws.com/");
        var body = string.Join('&', form.Select(p => $"{AwsSigner.Encode(p.Key)}={AwsSigner.Encode(p.Value)}"));
        const string type = "application/x-www-form-urlencoded; charset=utf-8";
        var headers = AwsSigner.SignHeaders(source, region, "sts", "POST", url.AbsolutePath, new Dictionary<string, string>(),
            new Dictionary<string, string> { ["host"] = url.Authority, ["content-type"] = type }, AwsSigner.Hash(body), clock.GetUtcNow());
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        var xml = XDocument.Parse(await SendAsync(request, "AWS STS", cancellationToken).ConfigureAwait(false));
        string Element(string name) => xml.Descendants().First(e => e.Name.LocalName == name).Value;
        return new AwsCredentials(Element("AccessKeyId"), Element("SecretAccessKey"), Element("SessionToken"));
    }

    /// <summary>Credentials of an IAM Identity Center (SSO) account and role, with the token "aws sso login" cached.</summary>
    private async Task<AwsCredentials> SsoAsync(IReadOnlyDictionary<string, string> profile, string account, string role, CancellationToken cancellationToken)
    {
        var session = profile.GetValueOrDefault("sso_session");
        var settings = session is null ? profile : Ini.Read(ConfigFile).GetValueOrDefault("sso-session " + session) ?? [];
        var startUrl = settings.GetValueOrDefault("sso_start_url") ?? throw new ConnectionException("The AWS profile has no sso_start_url.");
        var region = settings.GetValueOrDefault("sso_region") ?? throw new ConnectionException("The AWS profile has no sso_region.");
        var cache = Path.Combine(Home, ".aws", "sso", "cache", Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(session ?? startUrl))) + ".json");
        if (!File.Exists(cache))
        {
            throw new ConnectionException($"Not signed in to IAM Identity Center: run \"aws sso login\" first.");
        }

        using var cached = JsonDocument.Parse(await File.ReadAllTextAsync(cache, cancellationToken).ConfigureAwait(false));
        var expires = DateTimeOffset.Parse(Text(cached.RootElement, "expiresAt"), CultureInfo.InvariantCulture);
        if (expires <= clock.GetUtcNow())
        {
            throw new ConnectionException("The IAM Identity Center sign-in has expired: run \"aws sso login\" again.");
        }

        var endpoint = platform.GetEnvironmentVariable("AWS_ENDPOINT_URL_SSO") ?? $"https://portal.sso.{region}.amazonaws.com";
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{endpoint.TrimEnd('/')}/federation/credentials?account_id={AwsSigner.Encode(account)}&role_name={AwsSigner.Encode(role)}");
        request.Headers.TryAddWithoutValidation("x-amz-sso_bearer_token", Text(cached.RootElement, "accessToken"));
        using var json = JsonDocument.Parse(await SendAsync(request, "IAM Identity Center", cancellationToken).ConfigureAwait(false));
        var credentials = json.RootElement.GetProperty("roleCredentials");
        return new AwsCredentials(Text(credentials, "accessKeyId"), Text(credentials, "secretAccessKey"), Text(credentials, "sessionToken"));
    }

    private async Task<string> SendAsync(HttpRequestMessage request, string service, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ConnectionException($"{service} cannot be reached: {e.Message}", e);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? text : throw new ConnectionException($"{service} refused the request ({(int)response.StatusCode}): {text}");
        }
    }

    internal static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.GetString() is { } text ? text : throw new ConnectionException($"The answer has no {name}.");
}

/// <summary>Reads INI files of the AWS kind: [section] headers and key = value lines; # and ; start comments.</summary>
public static class Ini
{
    public static Dictionary<string, Dictionary<string, string>> Read(string file)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        if (!File.Exists(file))
        {
            return sections;
        }

        Dictionary<string, string>? current = null;
        foreach (var raw in File.ReadAllLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                current = sections.TryGetValue(name, out var existing) ? existing : sections[name] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else if (current is not null && line.IndexOf('=', StringComparison.Ordinal) is var equals and > 0 && !line.StartsWith('#') && !line.StartsWith(';'))
            {
                current[line[..equals].Trim()] = line[(equals + 1)..].Trim();
            }
        }

        return sections;
    }
}
