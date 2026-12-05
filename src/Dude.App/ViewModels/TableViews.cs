using System.Text.Json;
using System.Text.Json.Serialization;
using Dude.Tools.Grid;

namespace Dude.App.ViewModels;

/// <summary>How a column is shown in a saved view.</summary>
public sealed record ColumnView(string Name, bool Visible, bool Pinned, DisplayFormat Format, bool Heatmap);

/// <summary>A named way to look at a table: its filter, order, page size and columns.</summary>
public sealed record TableView(string Name, string Where, string OrderBy, int PageSize, IReadOnlyList<ColumnView> Columns);

/// <summary>Saved views per table, in a JSON file (keyed by data source and table).</summary>
public sealed class TableViewStore(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private Dictionary<string, List<TableView>> Read()
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, List<TableView>>>(File.ReadAllText(file), Json) ?? [] : [];
        }
        catch (JsonException)
        {
            return []; // a damaged file starts over rather than failing the editor
        }
    }

    public IReadOnlyList<TableView> Views(string key) => Read().GetValueOrDefault(key) ?? [];

    /// <summary>Adds a view, or replaces the view of that name.</summary>
    public void Save(string key, TableView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var all = Read();
        var views = all.TryGetValue(key, out var list) ? list : all[key] = [];
        views.RemoveAll(v => v.Name == view.Name);
        views.Add(view);
        Write(all);
    }

    public void Delete(string key, string name)
    {
        var all = Read();
        if (all.TryGetValue(key, out var views) && views.RemoveAll(v => v.Name == name) > 0)
        {
            Write(all);
        }
    }

    private void Write(Dictionary<string, List<TableView>> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(all, Json));
    }
}
