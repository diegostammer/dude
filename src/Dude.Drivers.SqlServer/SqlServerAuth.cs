using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// How a session signs in: a SQL Server login, the operating system's account (Windows integrated, or Kerberos from the
/// ticket cache on Linux and macOS), or one of the Microsoft Entra ID methods of Microsoft.Data.SqlClient.
/// </summary>
public static class SqlServerAuth
{
    /// <summary>A SQL Server login with user and password.</summary>
    public const string Sql = "sql";

    /// <summary>The signed-in operating system account: Windows (SSPI) or a Kerberos ticket (kinit) elsewhere.</summary>
    public const string Windows = "windows";

    /// <summary>Entra ID user and password (no multi-factor authentication).</summary>
    public const string EntraPassword = "entra-password";

    /// <summary>Entra ID sign-in in the browser (multi-factor authentication included); the user name is a hint.</summary>
    public const string EntraInteractive = "entra-interactive";

    /// <summary>Entra ID device code: a code to enter on another device's browser.</summary>
    public const string EntraDeviceCode = "entra-device-code";

    /// <summary>An Entra ID application: the user is its client id, the password its secret.</summary>
    public const string EntraServicePrincipal = "entra-service-principal";

    /// <summary>The Azure resource's managed identity (a user-assigned one when the user names its client id).</summary>
    public const string EntraManagedIdentity = "entra-managed-identity";

    /// <summary>The first credential that works: environment, workload identity, managed identity, developer tools.</summary>
    public const string EntraDefault = "entra-default";

    /// <summary>The signed-in Windows account of a federated or synchronized domain.</summary>
    public const string EntraIntegrated = "entra-integrated";

    /// <summary>A Kubernetes workload identity (federated token file).</summary>
    public const string EntraWorkloadIdentity = "entra-workload-identity";

    /// <summary>
    /// An Entra ID access token DUDE got itself (a Microsoft account linked in DUDE, or Azure's credential chain): the
    /// data source's password source is "Azure Entra" and the token arrives as the password.
    /// </summary>
    public const string EntraToken = "entra-token";

    public static IReadOnlyList<string> All { get; } =
    [
        Sql, Windows, EntraPassword, EntraInteractive, EntraDeviceCode, EntraServicePrincipal, EntraManagedIdentity, EntraDefault,
        EntraIntegrated, EntraWorkloadIdentity, EntraToken,
    ];

    /// <summary>The method of <paramref name="name"/>, or null for those SqlClient does not sign in with itself (SQL login, Windows, a token of DUDE's).</summary>
    internal static SqlAuthenticationMethod? Method(string name) => Methods.TryGetValue(name, out var method)
        ? method
        : throw new ArgumentException($"Unknown authentication method '{name}': expected one of {string.Join(", ", All)}.");

    private static readonly Dictionary<string, SqlAuthenticationMethod?> Methods = new()
    {
        [Sql] = null,
        [Windows] = null,
        [EntraToken] = null,
#pragma warning disable CS0618 // deprecated by Microsoft (no multi-factor authentication), still accepted by Azure SQL; offered for accounts that have no other way
        [EntraPassword] = SqlAuthenticationMethod.ActiveDirectoryPassword,
#pragma warning restore CS0618
        [EntraInteractive] = SqlAuthenticationMethod.ActiveDirectoryInteractive,
        [EntraDeviceCode] = SqlAuthenticationMethod.ActiveDirectoryDeviceCodeFlow,
        [EntraServicePrincipal] = SqlAuthenticationMethod.ActiveDirectoryServicePrincipal,
        [EntraManagedIdentity] = SqlAuthenticationMethod.ActiveDirectoryManagedIdentity,
        [EntraDefault] = SqlAuthenticationMethod.ActiveDirectoryDefault,
        [EntraIntegrated] = SqlAuthenticationMethod.ActiveDirectoryIntegrated,
        [EntraWorkloadIdentity] = SqlAuthenticationMethod.ActiveDirectoryWorkloadIdentity,
    };

    /// <summary>Methods that send the password: the others sign in without one (the user is at most an identity hint).</summary>
    internal static bool UsesPassword(string name) => name is Sql or EntraPassword or EntraServicePrincipal;

    /// <summary>
    /// Whether the method takes a user: the account, client id or managed identity id (a login hint for interactive
    /// sign-in). Device code and integrated sign-in name no user.
    /// </summary>
    internal static bool UsesUser(string name) => name is not (EntraDeviceCode or EntraIntegrated or EntraToken);
}
