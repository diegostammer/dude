using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dude.Core.Platform;
using Dude.Core.Settings;
using Konscious.Security.Cryptography;

namespace Dude.Core.Secrets;

/// <summary>
/// Wraps the data key with a key derived from a master password (Argon2id + AES-GCM).
/// The wrapped key file is useless without the password.
/// </summary>
public sealed class MasterPasswordKeyProtector(string keyFile, string password) : IKeyProtector
{
    internal sealed record WrappedKey(string Salt, string Nonce, string Tag, string Cipher, int Memory, int Iterations, int Parallelism);

    // OWASP-recommended Argon2id baseline (memory in KiB).
    internal const int MemoryKiB = 19 * 1024;
    internal const int Iterations = 2;
    internal const int Parallelism = 1;

    public string Name => "Master password";

    public bool IsAvailable => !string.IsNullOrEmpty(password);

    public byte[]? LoadKey()
    {
        if (!File.Exists(keyFile))
        {
            return null;
        }

        var wrapped = JsonSerializer.Deserialize<WrappedKey>(File.ReadAllText(keyFile))
            ?? throw new CryptographicException("Master key file is empty.");
        var kek = Derive(password, Convert.FromBase64String(wrapped.Salt), wrapped.Memory, wrapped.Iterations, wrapped.Parallelism);
        var cipher = Convert.FromBase64String(wrapped.Cipher);
        var key = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(kek, 16);
            aes.Decrypt(Convert.FromBase64String(wrapped.Nonce), cipher, Convert.FromBase64String(wrapped.Tag), key);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new CryptographicException("Wrong master password.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }

        return key;
    }

    public void StoreKey(byte[] key)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var kek = Derive(password, salt, MemoryKiB, Iterations, Parallelism);
        var cipher = new byte[key.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(kek, 16))
        {
            aes.Encrypt(nonce, key, cipher, tag);
        }

        CryptographicOperations.ZeroMemory(kek);
        var json = JsonSerializer.Serialize(new WrappedKey(
            Convert.ToBase64String(salt), Convert.ToBase64String(nonce), Convert.ToBase64String(tag),
            Convert.ToBase64String(cipher), MemoryKiB, Iterations, Parallelism));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keyFile))!);
        File.WriteAllText(keyFile, json);
        SecretVault.RestrictToOwner(keyFile);
    }

    public void DeleteKey() => File.Delete(keyFile);

    private static byte[] Derive(string password, byte[] salt, int memory, int iterations, int parallelism)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memory,
            Iterations = iterations,
            DegreeOfParallelism = parallelism,
        };
        return argon.GetBytes(32);
    }
}

/// <summary>Windows: the data key is encrypted with DPAPI for the current user.</summary>
[SupportedOSPlatform("windows")]
[ExcludeFromCodeCoverage(Justification = "Windows-only; exercised by the Windows CI job (SecretTests.Dpapi_protects_the_key_on_windows).")]
public sealed class DpapiKeyProtector(string keyFile) : IKeyProtector
{
    private static readonly byte[] Entropy = "DUDE vault key"u8.ToArray();

    public string Name => "Windows DPAPI";

    public bool IsAvailable => OperatingSystem.IsWindows();

    public byte[]? LoadKey() => File.Exists(keyFile)
        ? ProtectedData.Unprotect(File.ReadAllBytes(keyFile), Entropy, DataProtectionScope.CurrentUser)
        : null;

    public void StoreKey(byte[] key)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keyFile))!);
        File.WriteAllBytes(keyFile, ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser));
    }

    public void DeleteKey() => File.Delete(keyFile);
}

/// <summary>Runs an external program; abstracted so protectors that shell out can be tested.</summary>
public interface IProcessRunner
{
    /// <summary>Runs <paramref name="fileName"/> with <paramref name="arguments"/>, writing <paramref name="stdin"/>
    /// to standard input. Returns the exit code and standard output, or null when the program is missing.</summary>
    (int ExitCode, string Output)? Run(string fileName, IReadOnlyList<string> arguments, string? stdin = null);
}

public sealed class ProcessRunner : IProcessRunner
{
    public (int ExitCode, string Output)? Run(string fileName, IReadOnlyList<string> arguments, string? stdin = null)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in arguments)
        {
            info.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(info)!;
            if (stdin is not null)
            {
                process.StandardInput.Write(stdin);
            }

            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Linux: the data key lives in the Secret Service (GNOME Keyring, KWallet) through <c>secret-tool</c>.
/// The key is passed on standard input, never on the command line.
/// </summary>
public sealed class SecretServiceKeyProtector(IProcessRunner runner) : IKeyProtector
{
    internal static readonly string[] Attributes = ["application", "dude", "item", "vault-key"];

    public string Name => "Secret Service";

    public bool IsAvailable => runner.Run("secret-tool", ["--version"]) is { ExitCode: 0 };

    public byte[]? LoadKey()
    {
        var result = runner.Run("secret-tool", ["lookup", .. Attributes]);
        return result is { ExitCode: 0, Output.Length: > 0 } ok ? Convert.FromBase64String(ok.Output.Trim()) : null;
    }

    public void StoreKey(byte[] key)
    {
        var result = runner.Run("secret-tool", ["store", "--label=DUDE vault key", .. Attributes], Convert.ToBase64String(key));
        if (result is not { ExitCode: 0 })
        {
            throw new CryptographicException("Could not store the vault key in the Secret Service.");
        }
    }

    public void DeleteKey() => runner.Run("secret-tool", ["clear", .. Attributes]);
}

/// <summary>Chooses the key protector for the user's password-storage preference on this OS.</summary>
public static class KeyProtectors
{
    /// <summary>
    /// Returns the protector for <paramref name="storage"/>, or null for <see cref="PasswordStorage.DoNotSave"/>.
    /// For <see cref="PasswordStorage.OsKeychain"/> on an OS without a usable keychain, returns null as well:
    /// the caller then asks for a master password.
    /// </summary>
    public static IKeyProtector? For(PasswordStorage storage, IPlatform platform, AppPaths paths, IProcessRunner runner, string? masterPassword = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(paths);
        var keyFile = Path.Combine(paths.Config, "secrets.key");
        switch (storage)
        {
            case PasswordStorage.MasterPassword:
                return new MasterPasswordKeyProtector(keyFile, masterPassword ?? string.Empty);
            case PasswordStorage.OsKeychain:
                var os = platform.Os switch
                {
                    OsFamily.Windows => WindowsProtector(keyFile),
                    OsFamily.MacOS => new KeychainKeyProtector(runner),
                    _ => new SecretServiceKeyProtector(runner),
                };
                return os is { IsAvailable: true } ? os : null;
            default:
                return null;
        }
    }

    [ExcludeFromCodeCoverage(Justification = "Windows-only branch; exercised by the Windows CI job.")]
    private static IKeyProtector? WindowsProtector(string keyFile) =>
        OperatingSystem.IsWindows() ? new DpapiKeyProtector(keyFile) : null;
}
