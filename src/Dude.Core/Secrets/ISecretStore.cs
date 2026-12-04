namespace Dude.Core.Secrets;

/// <summary>Stores small secrets (passwords, tokens, key passphrases) by key.</summary>
public interface ISecretStore
{
    /// <summary>False when secrets are never persisted (the user chose "do not save").</summary>
    bool Persists { get; }

    string? Get(string key);

    void Set(string key, string secret);

    bool Delete(string key);

    IReadOnlyCollection<string> Keys { get; }
}

/// <summary>Keeps secrets only in memory for the session ("do not save passwords").</summary>
public sealed class SessionSecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public bool Persists => false;

    public IReadOnlyCollection<string> Keys => _secrets.Keys;

    public string? Get(string key) => _secrets.GetValueOrDefault(key);

    public void Set(string key, string secret) => _secrets[key] = secret;

    public bool Delete(string key) => _secrets.Remove(key);
}

/// <summary>
/// A secret store that keeps nothing new while <paramref name="allowed"/> says no (the administrator forbids saving
/// passwords): Set does nothing and <see cref="Persists"/> is false. Reading and deleting still work.
/// </summary>
public sealed class RestrictedSecretStore(ISecretStore inner, Func<bool> allowed) : ISecretStore
{
    public ISecretStore Inner { get; } = inner;

    public bool Persists => allowed() && Inner.Persists;

    public IReadOnlyCollection<string> Keys => Inner.Keys;

    public string? Get(string key) => Inner.Get(key);

    public void Set(string key, string secret)
    {
        if (allowed())
        {
            Inner.Set(key, secret);
        }
    }

    public bool Delete(string key) => Inner.Delete(key);
}
