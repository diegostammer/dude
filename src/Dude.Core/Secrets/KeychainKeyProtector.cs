using System.Security.Cryptography;

namespace Dude.Core.Secrets;

/// <summary>
/// macOS: the data key lives in the login Keychain. <c>security add-generic-password -w</c> without a value
/// reads the password interactively from standard input, so the key never appears on the command line.
/// </summary>
public sealed class KeychainKeyProtector(IProcessRunner runner) : IKeyProtector
{
    internal const string Service = "DUDE";
    internal const string Account = "vault-key";

    public string Name => "macOS Keychain";

    public bool IsAvailable => runner.Run("/usr/bin/security", ["help"]) is not null;

    public byte[]? LoadKey()
    {
        var result = runner.Run("/usr/bin/security", ["find-generic-password", "-s", Service, "-a", Account, "-w"]);
        return result is { ExitCode: 0, Output.Length: > 0 } ok ? Convert.FromBase64String(ok.Output.Trim()) : null;
    }

    public void StoreKey(byte[] key)
    {
        var secret = Convert.ToBase64String(key);
        // "-w" as the last option makes security prompt for the password (twice) on stdin.
        var result = runner.Run(
            "/usr/bin/security",
            ["add-generic-password", "-U", "-s", Service, "-a", Account, "-w"],
            $"{secret}\n{secret}\n");
        if (result is not { ExitCode: 0 })
        {
            throw new CryptographicException("Could not store the vault key in the macOS Keychain.");
        }
    }

    public void DeleteKey() => runner.Run("/usr/bin/security", ["delete-generic-password", "-s", Service, "-a", Account]);
}
