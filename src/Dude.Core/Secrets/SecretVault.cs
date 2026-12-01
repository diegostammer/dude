using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dude.Core.Secrets;

/// <summary>
/// An encrypted file of secrets. The content is a JSON dictionary encrypted with AES-256-GCM.
/// The data key never touches the vault file: an <see cref="IKeyProtector"/> keeps it.
/// </summary>
public sealed class SecretVault : ISecretStore
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] Magic = "DUDEVLT1"u8.ToArray();

    private readonly string _file;
    private readonly IKeyProtector _protector;
    private readonly Dictionary<string, string> _secrets;
    private readonly byte[] _key;

    private SecretVault(string file, IKeyProtector protector, byte[] key, Dictionary<string, string> secrets)
    {
        _file = file;
        _protector = protector;
        _key = key;
        _secrets = secrets;
    }

    public string ProtectorName => _protector.Name;

    public bool Persists => true;

    public IReadOnlyCollection<string> Keys => _secrets.Keys;

    /// <summary>
    /// Opens the vault, creating it (and a fresh data key) when neither exists.
    /// Throws <see cref="CryptographicException"/> when the key cannot decrypt the file.
    /// </summary>
    public static SecretVault Open(string file, IKeyProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (!protector.IsAvailable)
        {
            throw new InvalidOperationException($"Key protector '{protector.Name}' is not available on this system.");
        }

        var key = protector.LoadKey();
        if (key is null)
        {
            if (File.Exists(file))
            {
                throw new CryptographicException(
                    "The secrets vault exists but its key is missing. Reset the vault to continue.");
            }

            key = RandomNumberGenerator.GetBytes(KeySize);
            protector.StoreKey(key);
        }

        var secrets = File.Exists(file)
            ? Decrypt(File.ReadAllBytes(file), key)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new SecretVault(file, protector, key, secrets);
    }

    /// <summary>Deletes the vault file and its key. All stored secrets are lost.</summary>
    public static void Reset(string file, IKeyProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        File.Delete(file);
        protector.DeleteKey();
    }

    public string? Get(string key) => _secrets.GetValueOrDefault(key);

    public void Set(string key, string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(secret);
        _secrets[key] = secret;
        Persist();
    }

    public bool Delete(string key)
    {
        if (!_secrets.Remove(key))
        {
            return false;
        }

        Persist();
        return true;
    }

    private void Persist()
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(_secrets);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(_key, TagSize))
        {
            aes.Encrypt(nonce, plain, cipher, tag, Magic);
        }

        CryptographicOperations.ZeroMemory(plain);
        var payload = new byte[Magic.Length + NonceSize + TagSize + cipher.Length];
        Magic.CopyTo(payload, 0);
        nonce.CopyTo(payload, Magic.Length);
        tag.CopyTo(payload, Magic.Length + NonceSize);
        cipher.CopyTo(payload, Magic.Length + NonceSize + TagSize);
        var dir = Path.GetDirectoryName(Path.GetFullPath(_file))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(_file)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(temp, payload);
        RestrictToOwner(temp);
        File.Move(temp, _file, overwrite: true);
    }

    private static Dictionary<string, string> Decrypt(byte[] payload, byte[] key)
    {
        if (payload.Length < Magic.Length + NonceSize + TagSize || !payload.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new CryptographicException("The secrets vault file is not a DUDE vault.");
        }

        var nonce = payload.AsSpan(Magic.Length, NonceSize);
        var tag = payload.AsSpan(Magic.Length + NonceSize, TagSize);
        var cipher = payload.AsSpan(Magic.Length + NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Decrypt(nonce, cipher, tag, plain, Magic);
        }

        try
        {
            // The plaintext authenticated with our key was written by Persist, so it is always a dictionary.
            return new Dictionary<string, string>(
                JsonSerializer.Deserialize<Dictionary<string, string>>(plain)!,
                StringComparer.Ordinal);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Unix permissions do not exist on Windows; the vault test asserts the mode on Unix.")]
    internal static void RestrictToOwner(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
