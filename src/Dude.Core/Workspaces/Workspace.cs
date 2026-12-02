using System.Text.Json;
using Dude.Core.Settings;

namespace Dude.Core.Workspaces;

/// <summary>A workspace is a folder of scripts, connections (without secrets) and layout, shareable through Git.</summary>
public sealed record Workspace(string Directory, string Name)
{
    public const string FileName = "dude-workspace.json";

    public string File => Path.Combine(Directory, FileName);
}

public enum TrustDecision
{
    Trusted,
    Untrusted,
}

/// <summary>Creates and opens workspaces, keeps the recent list and remembers which ones the user trusts.</summary>
public sealed class WorkspaceManager(SettingsStore settings)
{
    private const int MaxRecent = 15;

    private sealed record WorkspaceFile(string Name, int Version);

    public Workspace? Current { get; private set; }

    public Workspace Create(string directory, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        System.IO.Directory.CreateDirectory(directory);
        var workspace = new Workspace(Path.GetFullPath(directory), name);
        File.WriteAllText(workspace.File, JsonSerializer.Serialize(new WorkspaceFile(name, 1), SettingsStore.JsonOptions));
        Trust(workspace.Directory); // the user created it, so it is trusted
        return Open(workspace.Directory);
    }

    /// <summary>Opens a workspace folder. Throws when the folder has no workspace file.</summary>
    public Workspace Open(string directory)
    {
        var full = Path.GetFullPath(directory);
        var file = Path.Combine(full, Workspace.FileName);
        if (!File.Exists(file))
        {
            throw new FileNotFoundException("The folder is not a DUDE workspace.", file);
        }

        var data = JsonSerializer.Deserialize<WorkspaceFile>(File.ReadAllText(file), SettingsStore.JsonOptions);
        Current = new Workspace(full, data?.Name is { Length: > 0 } name ? name : Path.GetFileName(full));
        var recent = settings.Current.RecentWorkspaces;
        recent.RemoveAll(p => string.Equals(p, full, StringComparison.Ordinal));
        recent.Insert(0, full);
        if (recent.Count > MaxRecent)
        {
            recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
        }

        settings.Save();
        return Current;
    }

    /// <summary>
    /// Untrusted workspaces open read-only: their connections are not opened and their startup scripts do
    /// not run until the user trusts them.
    /// </summary>
    public TrustDecision TrustOf(string directory) =>
        settings.Current.Security.TrustedWorkspaces.Contains(Path.GetFullPath(directory), StringComparer.Ordinal)
            ? TrustDecision.Trusted
            : TrustDecision.Untrusted;

    public void Trust(string directory)
    {
        var full = Path.GetFullPath(directory);
        if (TrustOf(full) == TrustDecision.Untrusted)
        {
            settings.Current.Security.TrustedWorkspaces.Add(full);
            settings.Save();
        }
    }

    public void Distrust(string directory)
    {
        settings.Current.Security.TrustedWorkspaces.Remove(Path.GetFullPath(directory));
        settings.Save();
    }
}
