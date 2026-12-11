using System.Text.Json.Serialization;

namespace Dude.Core.CloudServices;

/// <summary>Who an account belongs to: Microsoft Entra ID (Azure, Fabric, Power BI) or GitHub.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AccountKind>))]
public enum AccountKind
{
    Microsoft,
    GitHub,
}

/// <summary>How a Microsoft account signs in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SignInMethod>))]
public enum SignInMethod
{
    /// <summary>The system browser, returning to a local address (multi-factor authentication included).</summary>
    Browser,

    /// <summary>A code typed in a browser on any device.</summary>
    DeviceCode,
}

/// <summary>A Microsoft Entra directory an account can use.</summary>
public sealed record AzureTenant(string Id, string Name, string? Domain = null)
{
    public override string ToString() => Name.Length > 0 && Name != Id ? $"{Name} ({Domain ?? Id})" : Id;
}

/// <summary>
/// An account DUDE signed in with: a Microsoft Entra ID account of one cloud (its tokens live in the secret store,
/// in the token cache of that cloud) or a GitHub account (its token in the secret store). Several of each can be
/// linked; one of each kind is the active one, used by default in Azure dialogs and resource browsing.
/// </summary>
public sealed record LinkedAccount
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public AccountKind Kind { get; init; }

    /// <summary>The Azure cloud of a Microsoft account (<see cref="AzureCloud.Name"/>).</summary>
    public string Cloud { get; init; } = AzureCloud.Public;

    /// <summary>The user name (user@contoso.com, or the GitHub login).</summary>
    public string UserName { get; init; } = string.Empty;

    /// <summary>MSAL's identifier of the account ("object id.home tenant id"); empty for GitHub.</summary>
    public string HomeAccountId { get; init; } = string.Empty;

    /// <summary>The account's home directory.</summary>
    public string HomeTenantId { get; init; } = string.Empty;

    /// <summary>The directories the account can use, as listed by Azure Resource Manager when it was last refreshed.</summary>
    public List<AzureTenant> Tenants { get; init; } = [];

    /// <summary>The directory used when none is chosen (the home one by default).</summary>
    public string? DefaultTenantId { get; init; }

    /// <summary>The GitHub host of a GitHub account (github.com, or a GitHub Enterprise Server).</summary>
    public string GitHubHost { get; init; } = "github.com";

    /// <summary>When DUDE last got a token for the account.</summary>
    public DateTimeOffset? RefreshedAt { get; init; }

    /// <summary>Key of a GitHub account's token in the secret store.</summary>
    [JsonIgnore]
    public string SecretKey => $"linked-account:{Id:N}:token";

    /// <summary>The tenant to use: the chosen one, else the default, else the home directory.</summary>
    public string TenantOr(string? chosen) => chosen is { Length: > 0 } ? chosen : DefaultTenantId is { Length: > 0 } fallback ? fallback : HomeTenantId;

    public override string ToString() => Kind == AccountKind.GitHub ? $"{UserName} (GitHub)" : Cloud == AzureCloud.Public ? UserName : $"{UserName} ({Cloud})";
}

/// <summary>Linked accounts and registered clouds (Settings → Connectivity).</summary>
public sealed class AccountSettings
{
    public List<LinkedAccount> Accounts { get; set; } = [];

    /// <summary>The Microsoft account Azure dialogs and the Azure explorer start with.</summary>
    public Guid? ActiveMicrosoftAccount { get; set; }

    /// <summary>The GitHub account in use.</summary>
    public Guid? ActiveGitHubAccount { get; set; }

    /// <summary>Clouds the user registered (sovereign or private), besides the built-in ones.</summary>
    public List<AzureCloud> Clouds { get; set; } = [];

    /// <summary>The Entra ID application (public client) DUDE signs in as where a cloud names none.</summary>
    public string EntraClientId { get; set; } = string.Empty;

    /// <summary>The GitHub OAuth application (device flow enabled) DUDE signs in to GitHub as.</summary>
    public string GitHubClientId { get; set; } = string.Empty;

    /// <summary>The active account of <paramref name="kind"/>: the chosen one, else the first of its kind.</summary>
    public LinkedAccount? Active(AccountKind kind)
    {
        var id = kind == AccountKind.Microsoft ? ActiveMicrosoftAccount : ActiveGitHubAccount;
        return Accounts.FirstOrDefault(a => a.Kind == kind && a.Id == id) ?? Accounts.FirstOrDefault(a => a.Kind == kind);
    }
}
