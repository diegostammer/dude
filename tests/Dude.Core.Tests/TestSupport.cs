using Dude.Core.Platform;
using Dude.Core.Secrets;

namespace Dude.Core.Tests;

/// <summary>A temporary directory deleted at the end of the test.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dude-tests", Guid.NewGuid().ToString("N"));

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

public sealed class FakePlatform : IPlatform
{
    public OsFamily Os { get; set; } = OsFamily.Linux;

    public string AppDirectory { get; set; } = "/opt/dude";

    public string HomeDirectory { get; set; } = "/home/user";

    public Dictionary<string, string> Environment { get; } = [];

    public HashSet<string> Files { get; } = [];

    public string? GetEnvironmentVariable(string name) => Environment.GetValueOrDefault(name);

    public bool FileExists(string path) => Files.Contains(path);
}

public sealed class MemoryKeyProtector : IKeyProtector
{
    public byte[]? Key { get; set; }

    public bool Available { get; set; } = true;

    public string Name => "memory";

    public bool IsAvailable => Available;

    public byte[]? LoadKey() => Key;

    public void StoreKey(byte[] key) => Key = key;

    public void DeleteKey() => Key = null;
}

/// <summary>Records calls and returns scripted results.</summary>
public sealed class FakeRunner : IProcessRunner
{
    public List<(string File, IReadOnlyList<string> Args, string? Stdin)> Calls { get; } = [];

    public Func<string, IReadOnlyList<string>, (int, string)?> Respond { get; set; } = (_, _) => (0, string.Empty);

    public (int ExitCode, string Output)? Run(string fileName, IReadOnlyList<string> arguments, string? stdin = null)
    {
        Calls.Add((fileName, arguments, stdin));
        return Respond(fileName, arguments);
    }
}

public static class PathAssertions
{
    /// <summary>
    /// Compares paths written Unix-style in a test with what the code built, on any host: on Windows,
    /// Path.Combine uses backslashes and rooted paths gain a drive letter.
    /// </summary>
    public static void ShouldBePath(this string? actual, string expected) =>
        System.IO.Path.GetFullPath(actual.ShouldNotBeNull()).ShouldBe(System.IO.Path.GetFullPath(expected));
}
