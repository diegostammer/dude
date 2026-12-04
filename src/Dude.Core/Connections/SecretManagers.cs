using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Dude.Core.Platform;

namespace Dude.Core.Connections;

/// <summary>A cloud or self-hosted secret manager a password can come from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SecretProvider>))]
public enum SecretProvider
{
    /// <summary>AWS Secrets Manager, through the <c>aws</c> command-line tool.</summary>
    AwsSecretsManager,

    /// <summary>AWS Systems Manager Parameter Store (SecureString parameters), through <c>aws</c>.</summary>
    AwsParameterStore,

    /// <summary>Azure Key Vault, through the <c>az</c> command-line tool.</summary>
    AzureKeyVault,

    /// <summary>Google Cloud Secret Manager, through the <c>gcloud</c> command-line tool.</summary>
    GoogleSecretManager,

    /// <summary>HashiCorp Vault (KV version 1 or 2), through its HTTP API with a token.</summary>
    HashiCorpVault,
}

/// <summary>Which secret holds a data source's password (for <see cref="PasswordSource.SecretManager"/>).</summary>
public sealed record SecretReference
{
    public SecretProvider Provider { get; init; }

    /// <summary>The secret's name, ARN or path (for Vault: the API path after /v1/, such as "secret/data/orders").</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>When the secret is a JSON object: the key holding the password (empty uses "password" or the only key).</summary>
    public string? Field { get; init; }

    /// <summary>
    /// Where the secret lives: the AWS region, the Azure vault name, the Google Cloud project, or the Vault address
    /// (empty uses the tool's default, or VAULT_ADDR for Vault).
    /// </summary>
    public string? Location { get; init; }
}

/// <summary>
/// Reads passwords from secret managers: AWS, Azure and Google Cloud through their own command-line tools (which keep
/// the user's sign-in), HashiCorp Vault over HTTP with the token from VAULT_TOKEN or ~/.vault-token. Names are
/// checked against a strict character set before they reach a shell.
/// </summary>
public sealed partial class SecretManagers(ICommandRunner commands, IPlatform platform, HttpMessageHandler? http = null)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    [GeneratedRegex(@"^[A-Za-z0-9/_+=.@:\-]+$")]
    private static partial Regex SafeName();

    [GeneratedRegex(@"^https?://[A-Za-z0-9.\-\[\]:]+(:\d+)?/?$")]
    private static partial Regex VaultAddress();

    /// <summary>The command that reads the secret (null for Vault, which is read over HTTP).</summary>
    public static string? CommandFor(SecretReference secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var name = Checked(secret.Name, "secret name");
        var location = string.IsNullOrWhiteSpace(secret.Location) ? null : Checked(secret.Location, "location");
        return secret.Provider switch
        {
            SecretProvider.AwsSecretsManager => $"aws secretsmanager get-secret-value --secret-id {name} --query SecretString --output text" + (location is null ? string.Empty : $" --region {location}"),
            SecretProvider.AwsParameterStore => $"aws ssm get-parameter --name {name} --with-decryption --query Parameter.Value --output text" + (location is null ? string.Empty : $" --region {location}"),
            SecretProvider.AzureKeyVault => $"az keyvault secret show --vault-name {location ?? throw new ConnectionException("Azure Key Vault needs the vault name.")} --name {name} --query value --output tsv",
            SecretProvider.GoogleSecretManager => $"gcloud secrets versions access latest --secret={name}" + (location is null ? string.Empty : $" --project={location}"),
            _ => null,
        };
    }

    /// <summary>Reads the password; throws <see cref="ConnectionException"/> with a readable message when it cannot.</summary>
    public async Task<string> GetAsync(SecretReference secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var raw = CommandFor(secret) is { } command
            ? await FromCommandAsync(secret, command, cancellationToken).ConfigureAwait(false)
            : await FromVaultAsync(secret, cancellationToken).ConfigureAwait(false);
        return Pick(raw, secret);
    }

    private async Task<string> FromCommandAsync(SecretReference secret, string command, CancellationToken cancellationToken)
    {
        CommandResult result;
        try
        {
            result = await commands.RunAsync(command, Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new ConnectionException($"{secret.Provider}: reading {secret.Name} timed out.", e);
        }

        if (!result.Succeeded)
        {
            throw new ConnectionException($"{secret.Provider}: reading {secret.Name} failed (exit code {result.ExitCode}). {result.Error}".TrimEnd());
        }

        return result.Output.TrimEnd('\r', '\n');
    }

    private async Task<string> FromVaultAsync(SecretReference secret, CancellationToken cancellationToken)
    {
        var address = (string.IsNullOrWhiteSpace(secret.Location) ? platform.GetEnvironmentVariable("VAULT_ADDR") : secret.Location)?.Trim();
        if (address is null || !VaultAddress().IsMatch(address))
        {
            throw new ConnectionException("HashiCorp Vault: set the Vault address (such as https://vault.example.com:8200) or VAULT_ADDR.");
        }

        var tokenFile = Path.Combine(platform.HomeDirectory, ".vault-token");
        var token = platform.GetEnvironmentVariable("VAULT_TOKEN")
            ?? (File.Exists(tokenFile) ? File.ReadAllText(tokenFile).Trim() : null)
            ?? throw new ConnectionException("HashiCorp Vault: no token (set VAULT_TOKEN or sign in with \"vault login\").");
        using var client = http is null ? new HttpClient() : new HttpClient(http, disposeHandler: false);
        client.Timeout = Timeout;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address.TrimEnd('/') + "/v1/" + secret.Name.TrimStart('/')));
        request.Headers.Add("X-Vault-Token", token);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ConnectionException($"HashiCorp Vault: {e.Message}", e);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new ConnectionException($"HashiCorp Vault: reading {secret.Name} failed ({(int)response.StatusCode} {response.ReasonPhrase}).");
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var data = document.RootElement.GetProperty("data");

            // KV version 2 nests the values under data.data (with data.metadata beside it); version 1 does not.
            var values = data.TryGetProperty("data", out var inner) && inner.ValueKind == JsonValueKind.Object && data.TryGetProperty("metadata", out _) ? inner : data;
            return values.GetRawText();
        }
    }

    /// <summary>The password out of the secret's text: the whole text, or one field of a JSON object.</summary>
    internal static string Pick(string raw, SecretReference secret)
    {
        var text = raw.Trim();
        if (!text.StartsWith('{'))
        {
            return string.IsNullOrEmpty(secret.Field) ? raw : throw new ConnectionException($"{secret.Name} is not a JSON object, so it has no field {secret.Field}.");
        }

        using var document = JsonDocument.Parse(text);
        var fields = document.RootElement.EnumerateObject().ToList();
        var wanted = string.IsNullOrEmpty(secret.Field) ? "password" : secret.Field;
        var match = fields.FirstOrDefault(f => f.Name == wanted);
        if (match.Value.ValueKind == JsonValueKind.Undefined && string.IsNullOrEmpty(secret.Field) && fields.Count == 1)
        {
            match = fields[0];
        }

        return match.Value.ValueKind switch
        {
            JsonValueKind.String => match.Value.GetString()!,
            JsonValueKind.Undefined => throw new ConnectionException($"{secret.Name} has no field {wanted}."),
            _ => match.Value.GetRawText(),
        };
    }

    private static string Checked(string value, string what)
    {
        var trimmed = value.Trim();
        return SafeName().IsMatch(trimmed)
            ? trimmed
            : throw new ConnectionException($"The {what} \"{value}\" may only contain letters, digits and / _ + = . @ : -");
    }
}
