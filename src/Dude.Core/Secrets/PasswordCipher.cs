using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Dude.Core.Secrets;

/// <summary>
/// Encrypts data with a password (Argon2id key derivation + AES-256-GCM), for exports that carry secrets.
/// Layout: magic "DUDEPWC1" | salt(16) | nonce(12) | tag(16) | ciphertext.
/// </summary>
public static class PasswordCipher
{
    private static readonly byte[] Magic = "DUDEPWC1"u8.ToArray();

    /// <summary>True when <paramref name="data"/> starts like a package made by <see cref="Encrypt"/>.</summary>
    public static bool IsEncrypted(ReadOnlySpan<byte> data) => data.StartsWith(Magic);

    public static byte[] Encrypt(byte[] plain, string password)
    {
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        var key = Derive(password, salt);
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plain, cipher, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        return [.. Magic, .. salt, .. nonce, .. tag, .. cipher];
    }

    public static byte[] Decrypt(byte[] data, string password)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrEmpty(password);
        var header = Magic.Length + 16 + 12 + 16;
        if (data.Length < header || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new CryptographicException("Not a DUDE encrypted package.");
        }

        var salt = data[Magic.Length..(Magic.Length + 16)];
        var nonce = data[(Magic.Length + 16)..(Magic.Length + 28)];
        var tag = data[(Magic.Length + 28)..header];
        var cipher = data[header..];
        var plain = new byte[cipher.Length];
        var key = Derive(password, salt);
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        catch (AuthenticationTagMismatchException e)
        {
            throw new CryptographicException("Wrong password or damaged package.", e);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        return plain;
    }

    private static byte[] Derive(string password, byte[] salt)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = MasterPasswordKeyProtector.MemoryKiB,
            Iterations = MasterPasswordKeyProtector.Iterations,
            DegreeOfParallelism = MasterPasswordKeyProtector.Parallelism,
        };
        return argon.GetBytes(32);
    }
}
