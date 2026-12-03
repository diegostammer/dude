using System.Text.RegularExpressions;
using Dude.Core.Settings;

namespace Dude.Core.Connections;

/// <summary>
/// The global proxy setting as a database connection sees it. Only the manual mode applies to database connections:
/// "System" proxy settings describe web proxies (environment variables, PAC files), which usually refuse tunnels to
/// database ports, so with "System" (and "None") databases are reached directly. A manual proxy is used as an HTTP
/// CONNECT proxy by every data source that has no proxy and no tunnel command of its own, except for hosts on the
/// bypass list.
/// </summary>
public static class GlobalProxy
{
    /// <summary>Key of the global proxy's password in the secret store.</summary>
    public const string SecretKey = "settings:proxy:password";

    /// <summary>The proxy for <paramref name="host"/>, or null to connect directly.</summary>
    public static Connections.ProxySettings? For(Settings.ProxySettings settings, string host)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        if (settings.Mode != ProxyMode.Manual || string.IsNullOrWhiteSpace(settings.Host) || Bypassed(settings.Bypass, host))
        {
            return null;
        }

        return new Connections.ProxySettings
        {
            Kind = ProxyKind.Http,
            Host = settings.Host.Trim(),
            Port = settings.Port,
            User = string.IsNullOrWhiteSpace(settings.User) ? null : settings.User.Trim(),
        };
    }

    /// <summary>True when <paramref name="host"/> matches a bypass entry ("*" and "?" wildcards, any case).</summary>
    public static bool Bypassed(IEnumerable<string> patterns, string host)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(host);
        return patterns.Where(p => !string.IsNullOrWhiteSpace(p)).Any(pattern =>
        {
            var regex = "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$";
            return Regex.IsMatch(host.Trim(), regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        });
    }
}
