using System.Security.Cryptography;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class SecretTests
{
    [Fact]
    [Feature("UIUX-0049")]
    public void Vault_stores_and_reloads_secrets_encrypted()
    {
        using var temp = new TempDir();
        var protector = new MemoryKeyProtector();
        var file = temp.Combine("cfg", "secrets.vault");
        var vault = SecretVault.Open(file, protector);
        vault.Persists.ShouldBeTrue();
        vault.ProtectorName.ShouldBe("memory");
        vault.Set("conn/1/password", "s3cr3t-value");
        vault.Set("conn/2/password", "other");

        File.ReadAllText(file).ShouldNotContain("s3cr3t-value");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(file).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var reopened = SecretVault.Open(file, protector);
        reopened.Get("conn/1/password").ShouldBe("s3cr3t-value");
        reopened.Keys.Count.ShouldBe(2);
        reopened.Delete("conn/2/password").ShouldBeTrue();
        reopened.Delete("missing").ShouldBeFalse();
        SecretVault.Open(file, protector).Get("conn/2/password").ShouldBeNull();
    }

    [Fact]
    public void Wrong_key_cannot_open_the_vault()
    {
        using var temp = new TempDir();
        var file = temp.Combine("v");
        SecretVault.Open(file, new MemoryKeyProtector()).Set("a", "b");
        Should.Throw<CryptographicException>(() =>
            SecretVault.Open(file, new MemoryKeyProtector { Key = RandomNumberGenerator.GetBytes(32) }));
    }

    [Fact]
    public void Missing_key_for_existing_vault_is_reported()
    {
        using var temp = new TempDir();
        var file = temp.Combine("v");
        SecretVault.Open(file, new MemoryKeyProtector()).Set("a", "b");
        Should.Throw<CryptographicException>(() => SecretVault.Open(file, new MemoryKeyProtector()))
            .Message.ShouldContain("key is missing");
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3 })]
    [InlineData(new byte[] { 0x58, 0x58, 0x58, 0x58, 0x58, 0x58, 0x58, 0x58, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
    public void Foreign_file_is_rejected(byte[] content)
    {
        using var temp = new TempDir();
        var file = temp.Combine("v");
        File.WriteAllBytes(file, content);
        Should.Throw<CryptographicException>(() =>
            SecretVault.Open(file, new MemoryKeyProtector { Key = new byte[32] })).Message.ShouldContain("not a DUDE vault");
    }

    [Fact]
    public void Unavailable_protector_is_rejected()
    {
        using var temp = new TempDir();
        Should.Throw<InvalidOperationException>(() => SecretVault.Open(temp.Combine("v"), new MemoryKeyProtector { Available = false }));
        Should.Throw<ArgumentNullException>(() => SecretVault.Open(temp.Combine("v"), null!));
    }

    [Fact]
    public void Reset_removes_file_and_key()
    {
        using var temp = new TempDir();
        var protector = new MemoryKeyProtector();
        var file = temp.Combine("v");
        SecretVault.Open(file, protector).Set("a", "b");
        SecretVault.Reset(file, protector);
        File.Exists(file).ShouldBeFalse();
        protector.Key.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => SecretVault.Reset(file, null!));
    }

    [Fact]
    public void Set_validates_arguments()
    {
        using var temp = new TempDir();
        var vault = SecretVault.Open(temp.Combine("v"), new MemoryKeyProtector());
        Should.Throw<ArgumentException>(() => vault.Set(string.Empty, "x"));
        Should.Throw<ArgumentNullException>(() => vault.Set("k", null!));
    }

    [Fact]
    [Feature("UIUX-0049")]
    public void Session_store_never_persists()
    {
        var store = new SessionSecretStore();
        store.Persists.ShouldBeFalse();
        store.Set("k", "v");
        store.Get("k").ShouldBe("v");
        store.Keys.ShouldBe(["k"]);
        store.Delete("k").ShouldBeTrue();
        store.Get("k").ShouldBeNull();
    }

    [Fact]
    [Feature("UIUX-0049")]
    public void Master_password_wraps_the_key()
    {
        using var temp = new TempDir();
        var keyFile = temp.Combine("secrets.key");
        var protector = new MasterPasswordKeyProtector(keyFile, "correct horse");
        protector.Name.ShouldBe("Master password");
        protector.IsAvailable.ShouldBeTrue();
        protector.LoadKey().ShouldBeNull();
        var key = RandomNumberGenerator.GetBytes(32);
        protector.StoreKey(key);
        new MasterPasswordKeyProtector(keyFile, "correct horse").LoadKey().ShouldBe(key);
        Should.Throw<CryptographicException>(() => new MasterPasswordKeyProtector(keyFile, "wrong").LoadKey())
            .Message.ShouldBe("Wrong master password.");
        protector.DeleteKey();
        File.Exists(keyFile).ShouldBeFalse();
        new MasterPasswordKeyProtector(keyFile, string.Empty).IsAvailable.ShouldBeFalse();
    }

    [Fact]
    public void Empty_master_key_file_is_rejected()
    {
        using var temp = new TempDir();
        var keyFile = temp.Combine("secrets.key");
        File.WriteAllText(keyFile, "null");
        Should.Throw<CryptographicException>(() => new MasterPasswordKeyProtector(keyFile, "p").LoadKey());
    }

    [Fact]
    public void Secret_service_passes_the_key_on_stdin_only()
    {
        var runner = new FakeRunner();
        var protector = new SecretServiceKeyProtector(runner);
        protector.Name.ShouldBe("Secret Service");
        protector.IsAvailable.ShouldBeTrue();
        var key = RandomNumberGenerator.GetBytes(32);
        protector.StoreKey(key);
        var store = runner.Calls.Last();
        store.Args.ShouldNotContain(Convert.ToBase64String(key));
        store.Stdin.ShouldBe(Convert.ToBase64String(key));

        runner.Respond = (_, args) => args[0] == "lookup" ? (0, Convert.ToBase64String(key) + "\n") : (0, string.Empty);
        protector.LoadKey().ShouldBe(key);
        protector.DeleteKey();
        runner.Calls.Last().Args[0].ShouldBe("clear");
    }

    [Fact]
    public void Secret_service_reports_failures()
    {
        var runner = new FakeRunner { Respond = (_, _) => null };
        var protector = new SecretServiceKeyProtector(runner);
        protector.IsAvailable.ShouldBeFalse();
        protector.LoadKey().ShouldBeNull();
        Should.Throw<CryptographicException>(() => protector.StoreKey(new byte[32]));
        runner.Respond = (_, _) => (1, string.Empty);
        protector.LoadKey().ShouldBeNull();
        runner.Respond = (_, _) => (0, string.Empty);
        protector.LoadKey().ShouldBeNull();
    }

    [Fact]
    public void Keychain_passes_the_key_on_stdin_only()
    {
        var runner = new FakeRunner();
        var protector = new KeychainKeyProtector(runner);
        protector.Name.ShouldBe("macOS Keychain");
        protector.IsAvailable.ShouldBeTrue();
        var key = RandomNumberGenerator.GetBytes(32);
        protector.StoreKey(key);
        var store = runner.Calls.Last();
        store.Args.ShouldNotContain(Convert.ToBase64String(key));
        store.Stdin.ShouldNotBeNull().ShouldContain(Convert.ToBase64String(key));

        runner.Respond = (_, args) => args[0] == "find-generic-password" ? (0, Convert.ToBase64String(key)) : (0, string.Empty);
        protector.LoadKey().ShouldBe(key);
        protector.DeleteKey();
        runner.Calls.Last().Args[0].ShouldBe("delete-generic-password");
    }

    [Fact]
    public void Keychain_reports_failures()
    {
        var runner = new FakeRunner { Respond = (_, _) => null };
        var protector = new KeychainKeyProtector(runner);
        protector.IsAvailable.ShouldBeFalse();
        protector.LoadKey().ShouldBeNull();
        Should.Throw<CryptographicException>(() => protector.StoreKey(new byte[32]));
    }

    [Fact]
    public void Process_runner_runs_programs_and_reports_missing_ones()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // uses Unix tools; the Windows job covers DPAPI instead
        }

        var runner = new ProcessRunner();
        runner.Run("cat", [], "hello").ShouldBe((0, "hello"));
        runner.Run("true", []).ShouldBe((0, string.Empty));
        runner.Run("echo", ["a b", "c"]).ShouldBe((0, "a b c\n"));
        runner.Run("dude-no-such-program", []).ShouldBeNull();
    }

    [Fact]
    public void Protector_factory_follows_the_storage_choice()
    {
        var paths = AppPaths.Resolve(new FakePlatform(), "/tmp/dude-factory");
        var runner = new FakeRunner();
        var linux = new FakePlatform();
        KeyProtectors.For(PasswordStorage.DoNotSave, linux, paths, runner).ShouldBeNull();
        KeyProtectors.For(PasswordStorage.MasterPassword, linux, paths, runner, "pw").ShouldBeOfType<MasterPasswordKeyProtector>();
        KeyProtectors.For(PasswordStorage.MasterPassword, linux, paths, runner).ShouldNotBeNull().IsAvailable.ShouldBeFalse();
        KeyProtectors.For(PasswordStorage.OsKeychain, linux, paths, runner).ShouldBeOfType<SecretServiceKeyProtector>();
        KeyProtectors.For(PasswordStorage.OsKeychain, new FakePlatform { Os = OsFamily.MacOS }, paths, runner).ShouldBeOfType<KeychainKeyProtector>();
        var windows = KeyProtectors.For(PasswordStorage.OsKeychain, new FakePlatform { Os = OsFamily.Windows }, paths, runner);
        if (OperatingSystem.IsWindows())
        {
            windows.ShouldBeOfType<DpapiKeyProtector>();
        }
        else
        {
            windows.ShouldBeNull();
        }

        runner.Respond = (_, _) => null;
        KeyProtectors.For(PasswordStorage.OsKeychain, linux, paths, runner).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => KeyProtectors.For(PasswordStorage.OsKeychain, null!, paths, runner));
        Should.Throw<ArgumentNullException>(() => KeyProtectors.For(PasswordStorage.OsKeychain, linux, null!, runner));
    }

    [Fact]
    public void Dpapi_protects_the_key_on_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // runs in the Windows CI job
        }

        using var temp = new TempDir();
        var protector = new DpapiKeyProtector(temp.Combine("k"));
        protector.Name.ShouldBe("Windows DPAPI");
        protector.IsAvailable.ShouldBeTrue();
        protector.LoadKey().ShouldBeNull();
        var key = RandomNumberGenerator.GetBytes(32);
        protector.StoreKey(key);
        protector.LoadKey().ShouldBe(key);
        protector.DeleteKey();
        protector.LoadKey().ShouldBeNull();
    }
}
