using System.Text.Json;

namespace Dude.App.ViewModels;

/// <summary>
/// The explorer nodes each data source had open, by data source id (paths of labels below it, "shop/Tables"), kept in
/// a file so the tree opens the same way in the next session.
/// </summary>
public sealed class ExpandedNodesStore(string file)
{
    private Dictionary<string, List<string>>? _paths;

    private Dictionary<string, List<string>> All => _paths ??= Read();

    private Dictionary<string, List<string>> Read()
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (JsonException)
        {
            return []; // a damaged file forgets the open nodes
        }
    }

    /// <summary>The open nodes of a data source (none when it was never opened).</summary>
    public IReadOnlyList<string> Paths(Guid source) => All.GetValueOrDefault(source.ToString("N")) ?? [];

    /// <summary>Remembers the open nodes of a data source; unchanged sets are not written again.</summary>
    public void Save(Guid source, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var key = source.ToString("N");
        if (All.TryGetValue(key, out var known) && known.SequenceEqual(paths, StringComparer.Ordinal))
        {
            return;
        }

        All[key] = [.. paths];
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(All));
    }
}

public sealed partial class ExplorerToolViewModel
{
    private ExpandedNodesStore? _expandedNodes;

    /// <summary>The nodes each data source had open, kept across sessions.</summary>
    internal ExpandedNodesStore ExpandedNodes => _expandedNodes ??= new(Path.Combine(Services.Paths.Config, "explorer-expanded.json"));
}
