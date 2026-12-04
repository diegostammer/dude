using System.Security.Cryptography;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Core.Settings;

namespace Dude.App.Services;

/// <summary>Where saved passwords are right now.</summary>
public enum VaultState
{
    /// <summary>The vault needs a master password (or could not be opened); passwords saved meanwhile wait in memory.</summary>
    Locked,

    /// <summary>The encrypted vault is open: saved passwords persist.</summary>
    Open,

    /// <summary>The user chose not to save passwords: they are kept in memory until DUDE exits.</summary>
    NotSaving,
}

/// <summary>
/// The secret store behind "save password forever": the encrypted vault (<see cref="SecretVault"/>) whose key is kept
/// by the OS keychain or derived from a master password, following Settings → Security → password storage. Until the
/// vault opens, secrets are kept in memory and written to the vault as soon as it opens, so nothing typed is lost.
/// </summary>
public sealed class PasswordVault : ISecretStore
{
    private readonly AppPaths _paths;
    private readonly Func<PasswordStorage> _storage;
    private readonly SessionSecretStore _pending = new();
    private readonly object _lock = new();
    private SecretVault? _vault;
    private PasswordStorage _openedWith;

    public PasswordVault(AppPaths paths, IPlatform platform, Func<PasswordStorage> storage)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _storage = storage;
        Protectors = (kind, password) => KeyProtectors.For(kind, platform, paths, new ProcessRunner(), password);
    }

    /// <summary>The key protector for a storage choice and master password (tests replace it with a test keychain).</summary>
    public Func<PasswordStorage, string?, IKeyProtector?> Protectors
    {
        get => _protectors;
        set
        {
            _protectors = value;
            _keychain = null;
        }
    }

    private Func<PasswordStorage, string?, IKeyProtector?> _protectors = null!;
    private bool? _keychain;

    public VaultState State { get; private set; } = VaultState.Locked;

    /// <summary>A master-password question is open (only one is asked at a time).</summary>
    internal bool Asking { get; set; }

    /// <summary>Why the vault could not be opened, when it could not.</summary>
    public string? Problem { get; private set; }

    /// <summary>The vault file exists (there are saved passwords to unlock).</summary>
    public bool Exists => File.Exists(_paths.VaultFile);

    /// <summary>
    /// Opening needs a master password: the user chose one, or chose the OS keychain on a system without a usable
    /// one (then a master password protects the vault instead).
    /// </summary>
    public bool NeedsMasterPassword => _storage() == PasswordStorage.MasterPassword
        || (_storage() == PasswordStorage.OsKeychain && !(_keychain ??= Protectors(PasswordStorage.OsKeychain, null) is not null));

    /// <summary>Raised when <see cref="State"/> changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised when a secret is saved while the vault waits for a new master password (none has been chosen yet).</summary>
    public event EventHandler? MasterPasswordNeeded;

    public bool Persists => State != VaultState.NotSaving;

    public IReadOnlyCollection<string> Keys
    {
        get
        {
            lock (_lock)
            {
                return [.. (_vault?.Keys ?? []).Union(_pending.Keys)];
            }
        }
    }

    public string? Get(string key)
    {
        lock (_lock)
        {
            return _vault?.Get(key) ?? _pending.Get(key);
        }
    }

    public void Set(string key, string secret)
    {
        bool ask;
        lock (_lock)
        {
            if (_vault is not null)
            {
                _vault.Set(key, secret);
                return;
            }

            _pending.Set(key, secret);
            ask = State == VaultState.Locked && Problem is null;
        }

        if (ask && !Exists && NeedsMasterPassword)
        {
            MasterPasswordNeeded?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool Delete(string key)
    {
        lock (_lock)
        {
            var inVault = _vault?.Delete(key) ?? false;
            return _pending.Delete(key) | inVault;
        }
    }

    /// <summary>
    /// Opens the vault when no password is needed (OS keychain, or "do not save"). Returns false when it stays
    /// locked: a master password is needed, or the vault could not be opened (<see cref="Problem"/>).
    /// </summary>
    public bool TryOpen()
    {
        var storage = _storage();
        if (storage == PasswordStorage.DoNotSave)
        {
            Close(VaultState.NotSaving);
            return true;
        }

        return !NeedsMasterPassword && Open(Protectors(storage, null)!, storage);
    }

    /// <summary>Opens (or creates) the vault with a master password; false when the password is wrong.</summary>
    public bool Unlock(string masterPassword)
    {
        ArgumentException.ThrowIfNullOrEmpty(masterPassword);
        return Open(Protectors(PasswordStorage.MasterPassword, masterPassword)!, PasswordStorage.MasterPassword);
    }

    /// <summary>Closes the vault: saved passwords cannot be read until it is unlocked again.</summary>
    public void Lock()
    {
        lock (_lock)
        {
            _pending.Keys.ToList().ForEach(k => _pending.Delete(k));
        }

        Close(VaultState.Locked);
    }

    /// <summary>Deletes the vault and its key: every saved password is lost. Then opens a fresh one when possible.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _vault = null;
            _pending.Keys.ToList().ForEach(k => _pending.Delete(k));
        }

        File.Delete(_paths.VaultFile);
        foreach (var protector in new[] { Protectors(PasswordStorage.OsKeychain, null), Protectors(PasswordStorage.MasterPassword, null) }.OfType<IKeyProtector>())
        {
            protector.DeleteKey();
        }

        Problem = null;
        Close(VaultState.Locked);
        TryOpen();
    }

    /// <summary>
    /// Follows a change of the password-storage setting: the open vault's secrets move to a vault protected the new
    /// way (or stay in memory only, for "do not save"). A locked vault is just opened the new way when possible.
    /// </summary>
    public void StorageChanged()
    {
        var storage = _storage();
        if (State == VaultState.Open && storage == _openedWith)
        {
            return;
        }

        if (State == VaultState.Open)
        {
            lock (_lock)
            {
                foreach (var key in _vault!.Keys.ToList())
                {
                    _pending.Set(key, _vault.Get(key)!);
                }

                _vault = null;
            }

            File.Delete(_paths.VaultFile);
            Protectors(_openedWith, null)?.DeleteKey();
            Close(VaultState.Locked);
        }

        if (!TryOpen() && Keys.Count > 0 && Problem is null && !Exists)
        {
            MasterPasswordNeeded?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool Open(IKeyProtector protector, PasswordStorage storage)
    {
        SecretVault vault;
        try
        {
            vault = SecretVault.Open(_paths.VaultFile, protector);
        }
        catch (CryptographicException e) when (storage == PasswordStorage.MasterPassword && e.Message.StartsWith("Wrong", StringComparison.Ordinal))
        {
            return false;
        }
        catch (Exception e) when (e is CryptographicException or InvalidOperationException or IOException)
        {
            Problem = e.Message;
            Close(VaultState.Locked);
            return false;
        }

        lock (_lock)
        {
            foreach (var key in _pending.Keys.ToList())
            {
                vault.Set(key, _pending.Get(key)!);
                _pending.Delete(key);
            }

            _vault = vault;
            _openedWith = storage;
        }

        Problem = null;
        SetState(VaultState.Open);
        return true;
    }

    private void Close(VaultState state)
    {
        lock (_lock)
        {
            _vault = null;
        }

        SetState(state);
    }

    private void SetState(VaultState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
