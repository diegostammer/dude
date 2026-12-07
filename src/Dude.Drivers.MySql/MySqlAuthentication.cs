using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql;

/// <summary>How DUDE signs in to the account (the authentication property).</summary>
public enum MySqlSignIn
{
    /// <summary>Whatever the server asks for, answered by MySqlConnector (passwords, caching_sha2, PAM, MariaDB's GSSAPI).</summary>
    Auto,

    /// <summary>MySQL Enterprise LDAP with a user and password (authentication_ldap_simple): the password goes as typed, over TLS only.</summary>
    LdapSimple,

    /// <summary>MySQL Enterprise LDAP over SASL (authentication_ldap_sasl): SCRAM-SHA-1, SCRAM-SHA-256 or GSSAPI (Kerberos).</summary>
    LdapSasl,

    /// <summary>MySQL Enterprise Kerberos (authentication_kerberos) with a ticket from the cache or from kinit.</summary>
    Kerberos,
}

/// <summary>The authentication property and the checks of the MySQL Enterprise sign-in methods.</summary>
public static class MySqlAuthentication
{
    public const string Property = "authentication";

    /// <summary>The property's values, in the order the editor offers them.</summary>
    public static IReadOnlyList<string> Choices { get; } = ["auto", "ldap_simple", "ldap_sasl", "kerberos"];

    public static MySqlSignIn MethodOf(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Property(Property)?.Trim().ToLowerInvariant() switch
        {
            null or "" or "auto" => MySqlSignIn.Auto,
            "ldap_simple" => MySqlSignIn.LdapSimple,
            "ldap_sasl" => MySqlSignIn.LdapSasl,
            "kerberos" => MySqlSignIn.Kerberos,
            var other => throw new ArgumentException($"authentication is auto, ldap_simple, ldap_sasl or kerberos, not '{other}'."),
        };
    }

    /// <summary>DUDE answers the sign-in itself, through <see cref="MySqlAuthProxy"/> (exchanges of several rounds).</summary>
    public static bool UsesProxy(MySqlSignIn method) => method is MySqlSignIn.LdapSasl or MySqlSignIn.Kerberos;

    /// <summary>
    /// LDAP simple sign-in sends the password as typed: only over TLS. Throws <see cref="CleartextRefusedException"/>
    /// before anything is sent when the data source does not require TLS.
    /// </summary>
    public static void CheckLdapSimple(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Tls.Mode < TlsMode.Require)
        {
            throw new CleartextRefusedException(
                $"LDAP sign-in (authentication_ldap_simple) sends the password of {settings.User} as typed: set TLS to require, verify-ca or verify-full.");
        }
    }
}
