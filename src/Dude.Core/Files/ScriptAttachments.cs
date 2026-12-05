using System.Text.Json;

namespace Dude.Core.Files;

/// <summary>
/// Which data source each SQL file is attached to, remembered by the file's full path so a file reopened later (or
/// moved by DUDE) runs on the same data source.
/// </summary>
public sealed class ScriptAttachments(string file)
{
    private Dictionary<string, Guid>? _map;

    public string File { get; } = file;

    private Dictionary<string, Guid> Map => _map ??= System.IO.File.Exists(File)
        ? JsonSerializer.Deserialize<Dictionary<string, Guid>>(System.IO.File.ReadAllText(File)) ?? []
        : [];

    public Guid? Get(string path) => Map.TryGetValue(Path.GetFullPath(path), out var id) ? id : null;

    /// <summary>Attaches <paramref name="path"/> to a data source, or forgets it with null.</summary>
    public void Set(string path, Guid? dataSource)
    {
        var key = Path.GetFullPath(path);
        if (dataSource is { } id)
        {
            Map[key] = id;
        }
        else
        {
            Map.Remove(key);
        }

        Save();
    }

    /// <summary>A file was renamed or moved: its attachment follows it.</summary>
    public void Move(string from, string to)
    {
        if (Get(from) is { } id)
        {
            Map.Remove(Path.GetFullPath(from));
            Set(to, id);
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File))!);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(Map));
    }
}
