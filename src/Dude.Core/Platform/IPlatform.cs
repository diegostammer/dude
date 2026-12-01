using System.Diagnostics.CodeAnalysis;

namespace Dude.Core.Platform;

/// <summary>Operating system family DUDE runs on.</summary>
public enum OsFamily
{
    Windows,
    MacOS,
    Linux,
}

/// <summary>Abstraction over the host so path, secret and instance logic can be tested on any OS.</summary>
public interface IPlatform
{
    OsFamily Os { get; }

    /// <summary>Directory that contains the running executable.</summary>
    string AppDirectory { get; }

    string HomeDirectory { get; }

    string? GetEnvironmentVariable(string name);

    bool FileExists(string path);
}

/// <summary>The real host.</summary>
public sealed class HostPlatform : IPlatform
{
    [ExcludeFromCodeCoverage(Justification = "Each arm runs only on its own OS; the per-OS CI jobs assert it.")]
    public OsFamily Os => OperatingSystem.IsWindows() ? OsFamily.Windows
        : OperatingSystem.IsMacOS() ? OsFamily.MacOS
        : OsFamily.Linux;

    public string AppDirectory => AppContext.BaseDirectory;

    public string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public bool FileExists(string path) => File.Exists(path);
}
