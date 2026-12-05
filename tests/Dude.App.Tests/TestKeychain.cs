using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>
/// Stands in for the OS keychain in UI tests: the vault key lives in a file of the test's own configuration folder,
/// so a later harness on the same folder (a restart) finds it again. Master passwords use the real protector.
/// </summary>
public sealed class TestKeychain(string file) : IKeyProtector
{
    public string Name => "Test keychain";

    public bool IsAvailable => true;

    public byte[]? LoadKey() => File.Exists(file) ? File.ReadAllBytes(file) : null;

    public void StoreKey(byte[] key) => File.WriteAllBytes(file, key);

    public void DeleteKey() => File.Delete(file);

    /// <summary>The protectors of a test: this keychain (unless <paramref name="keychain"/> is false), real master passwords.</summary>
    public static Func<PasswordStorage, string?, IKeyProtector?> Protectors(AppPaths paths, bool keychain = true) => (storage, password) => storage switch
    {
        PasswordStorage.OsKeychain => keychain ? new TestKeychain(Path.Combine(paths.Config, "test-keychain.key")) : null,
        PasswordStorage.MasterPassword => new MasterPasswordKeyProtector(Path.Combine(paths.Config, "secrets.key"), password ?? string.Empty),
        _ => null,
    };
}
