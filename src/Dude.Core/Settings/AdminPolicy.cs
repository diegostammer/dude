using System.Text.Json.Nodes;

namespace Dude.Core.Settings;

/// <summary>Something an administrator can forbid in <c>policy.json</c> ("restrictions": ["export", …]).</summary>
public enum Restriction
{
    /// <summary>Exporting rows to files.</summary>
    Export,

    /// <summary>Importing rows from files or the clipboard.</summary>
    Import,

    /// <summary>Copying rows to the clipboard.</summary>
    Copy,

    /// <summary>Changing rows in the data editor.</summary>
    DataEditing,

    /// <summary>Running SQL from consoles and scripts.</summary>
    ScriptExecution,

    /// <summary>Saving passwords (they are asked on every connection instead).</summary>
    SavePasswords,

    /// <summary>Creating, changing and deleting data sources.</summary>
    DataSourceEditing,
}

/// <summary>Why an export target is refused (see <see cref="AdminPolicy.CheckExport"/>).</summary>
public enum ExportRefusal
{
    Folder,
    Link,
    Device,
    OutsideAllowedFolders,
}

/// <summary>
/// The administrator's restrictions, read from <c>policy.json</c> next to the enforced settings:
/// <c>"restrictions"</c> lists forbidden actions and <c>"exportDirectories"</c> confines exported files to folders.
/// The user cannot change either: they live only in the administrator's file.
/// </summary>
public sealed class AdminPolicy
{
    /// <summary>No restrictions (no policy file, or one without them).</summary>
    public static AdminPolicy None { get; } = new([], []);

    public AdminPolicy(IEnumerable<Restriction> blocked, IEnumerable<string> exportDirectories)
    {
        Blocked = blocked.ToHashSet();
        ExportDirectories = [.. exportDirectories.Where(d => !string.IsNullOrWhiteSpace(d)).Select(Path.GetFullPath)];
    }

    public IReadOnlySet<Restriction> Blocked { get; }

    /// <summary>Folders exports must be written into; empty allows any folder.</summary>
    public IReadOnlyList<string> ExportDirectories { get; }

    public bool Allows(Restriction restriction) => !Blocked.Contains(restriction);

    /// <summary>
    /// <paramref name="restriction"/> is allowed by the administrator and by the data source's own restrictions
    /// (its "no data edits" and "no import" switches).
    /// </summary>
    public bool Allows(Restriction restriction, Connections.DataSource source) => Allows(restriction) && !ForbiddenBy(source, restriction);

    /// <summary>The data source's own restrictions forbid <paramref name="restriction"/>.</summary>
    public static bool ForbiddenBy(Connections.DataSource source, Restriction restriction)
    {
        ArgumentNullException.ThrowIfNull(source);
        return restriction switch
        {
            Restriction.DataEditing => source.Restrictions.NoDataEdits,
            Restriction.Import => source.Restrictions.NoImport,
            _ => false,
        };
    }

    /// <summary>The name used in <c>policy.json</c> ("export", "dataEditing", …).</summary>
    public static string Name(Restriction restriction)
    {
        var name = restriction.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>
    /// Reads the restrictions of a policy document. Unknown names are reported in <paramref name="problems"/> and
    /// ignored; a value that is not a list of names is reported and treated as empty.
    /// </summary>
    public static AdminPolicy From(JsonObject? policy, ICollection<string>? problems = null)
    {
        if (policy is null)
        {
            return None;
        }

        var blocked = new List<Restriction>();
        foreach (var name in Strings(policy["restrictions"], "restrictions", problems))
        {
            if (Enum.GetValues<Restriction>().Cast<Restriction?>().FirstOrDefault(r => string.Equals(Name(r!.Value), name, StringComparison.OrdinalIgnoreCase)) is { } match)
            {
                blocked.Add(match);
            }
            else
            {
                problems?.Add($"Unknown restriction '{name}' in the administrator's policy.");
            }
        }

        return new AdminPolicy(blocked, Strings(policy["exportDirectories"], "exportDirectories", problems));
    }

    private static List<string> Strings(JsonNode? node, string name, ICollection<string>? problems)
    {
        if (node is null)
        {
            return [];
        }

        if (node is JsonArray array && array.All(i => i is JsonValue v && v.TryGetValue<string>(out _)))
        {
            return [.. array.Select(i => i!.GetValue<string>())];
        }

        problems?.Add($"\"{name}\" in the administrator's policy must be a list of names.");
        return [];
    }

    /// <summary>
    /// Why a file may not be written as an export, or null when it may: it must lie inside one of
    /// <see cref="ExportDirectories"/> (when any are set) after symbolic links are followed, and it must not be a
    /// folder, a device or a symbolic link itself (a link could point anywhere).
    /// </summary>
    public ExportRefusal? CheckExport(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        var full = Path.GetFullPath(file);
        if (Directory.Exists(full))
        {
            return ExportRefusal.Folder;
        }

        if (new FileInfo(full) is { Exists: true, LinkTarget: not null })
        {
            return ExportRefusal.Link;
        }

        if (DevicePrefixes.Any(p => full.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return ExportRefusal.Device;
        }

        // Exact case: on a case-sensitive file system "/Exports" is not "/exports".
        var real = Resolve(full);
        return ExportDirectories.Count == 0 || ExportDirectories.Select(Resolve).Any(dir => real.StartsWith(dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            ? null
            : ExportRefusal.OutsideAllowedFolders;
    }

    // Unix device files and Windows device paths (NUL, CON, … become \\.\NUL).
    private static readonly string[] DevicePrefixes = ["/dev/", @"\\.\"];

    /// <summary>The path with every symbolic link in its existing folders followed.</summary>
    internal static string Resolve(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            var target = Directory.Exists(current) ? new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true) : null;
            if (target is not null)
            {
                current = target.FullName;
            }
        }

        return current;
    }
}
