using Dude.Core.Connections;
using Dude.Core.Platform;

namespace Dude.App.Tests;

/// <summary>This machine, said to be Windows: what DUDE offers only there shows (paths, files and processes stay real).</summary>
public sealed class WindowsHost : IPlatform
{
    public OsFamily Os => OsFamily.Windows;

    public string AppDirectory => AppContext.BaseDirectory;

    public string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public bool FileExists(string path) => File.Exists(path);
}

/// <summary>This machine, said to be Linux: what DUDE offers only on Windows stays hidden, even when the tests run on Windows.</summary>
public sealed class LinuxHost : IPlatform
{
    public OsFamily Os => OsFamily.Linux;

    public string AppDirectory => AppContext.BaseDirectory;

    public string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public bool FileExists(string path) => File.Exists(path);
}

/// <summary>The client aliases a Windows registry would hold (name and value, both registry views in turn).</summary>
public sealed class FakeAliasRegistry(params (string Name, string Value)[] values) : IClientAliasReader
{
    public IReadOnlyList<KeyValuePair<string, string>> Read() => [.. values.Select(v => new KeyValuePair<string, string>(v.Name, v.Value))];
}

/// <summary>WMI as a test sets it up: the state of services by computer and name; a computer listed as broken fails.</summary>
public sealed class FakeServices : IServiceStatusReader
{
    public Dictionary<(string Computer, string Service), ServiceStatus> States { get; } = [];

    public HashSet<string> Broken { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Computer, string Service)> Asked { get; } = [];

    public Task<ServiceStatus?> ReadAsync(string computer, string service, CancellationToken cancellationToken = default)
    {
        Asked.Add((computer, service));
        return Broken.Contains(computer)
            ? Task.FromException<ServiceStatus?>(new UnauthorizedAccessException("Access is denied."))
            : Task.FromResult(States.GetValueOrDefault((computer, service)));
    }
}

/// <summary>Folders a test makes up (a share's), each listing real files; any other folder is the machine's own.</summary>
public sealed class FakeFolders : IFileSystem
{
    public Dictionary<string, IReadOnlyList<string>> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Files(string folder, string pattern) => Folders.TryGetValue(folder, out var files) ? files : new HostFileSystem().Files(folder, pattern);
}
