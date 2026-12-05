namespace Dude.Core.Connections;

/// <summary>
/// What a failed connection most likely needs, read from its error: a wrong password, a pg_hba.conf rule, a missing
/// database, TLS/SSL trouble, an unknown host, a refused or timed-out connection, or a client/server mismatch.
/// </summary>
public static class ConnectionAdvice
{
    public const string Password = "password";
    public const string Hba = "hba";
    public const string Database = "database";
    public const string Tls = "tls";
    public const string Host = "host";
    public const string Refused = "refused";
    public const string Timeout = "timeout";
    public const string Compatibility = "compatibility";
    public const string General = "general";

    /// <summary>Advice ids for an error (its whole chain of causes), most specific first; <see cref="General"/> when nothing matches.</summary>
    public static IReadOnlyList<string> For(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var text = new System.Text.StringBuilder();
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            text.Append(e.GetType().Name).Append(' ').Append(e.Message).Append('\n');
        }

        return For(text.ToString());
    }

    /// <summary>Advice ids for an error message.</summary>
    public static IReadOnlyList<string> For(string error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var text = error.ToLowerInvariant();
        bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.Ordinal));
        var advice = new List<string>();
        void Add(bool condition, string id)
        {
            if (condition)
            {
                advice.Add(id);
            }
        }

        Add(Has("28p01", "password authentication failed", "no password supplied", "authentication failed"), Password);
        Add(Has("no pg_hba.conf entry", "28000"), Hba);
        Add(Has("3d000") || (Has("database") && Has("does not exist")), Database);
        Add(Has("ssl", "tls", "certificate", "authenticationexception"), Tls);
        Add(Has("name or service not known", "no such host", "nodename nor servname", "hostnotfound", "temporary failure in name resolution"), Host);
        Add(Has("connection refused", "actively refused", "connectionrefused"), Refused);
        Add(Has("timeout", "timed out"), Timeout);
        Add(Has("protocol", "not supported", "unsupported"), Compatibility);
        return advice.Count == 0 ? [General] : advice;
    }
}
