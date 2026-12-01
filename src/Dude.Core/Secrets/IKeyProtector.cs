namespace Dude.Core.Secrets;

/// <summary>Keeps the vault's 256-bit data key safe outside the vault file.</summary>
public interface IKeyProtector
{
    /// <summary>Short name shown in settings, e.g. "Windows DPAPI" or "Master password".</summary>
    string Name { get; }

    bool IsAvailable { get; }

    /// <summary>Returns the stored key, or null when none has been stored yet.</summary>
    byte[]? LoadKey();

    void StoreKey(byte[] key);

    void DeleteKey();
}
