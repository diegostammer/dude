using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>A row of the details pane: a node of the explorer with the properties its columns can show.</summary>
public sealed record DetailRow(ExplorerNode Node, string Name, string Kind, string Path, string Owner, long? Rows, long? Size, string Created, string Modified, string Comment)
{
    /// <summary>The row for an explorer node (an object's properties; a folder or a data source by its label).</summary>
    public static DetailRow Of(ExplorerNode node, string path = "")
    {
        ArgumentNullException.ThrowIfNull(node);
        var model = node is ObjectNode o ? o.Model : null;
        string Property(string key) => model?.Properties.GetValueOrDefault(key) ?? string.Empty;
        var kind = model is null ? node.GetType().Name.Replace("Node", string.Empty, StringComparison.Ordinal) : model.Subtype ?? model.Kind.ToString();
        return new DetailRow(node, node.Label, kind, path, model?.Owner ?? string.Empty, model?.RowEstimate, model?.SizeBytes, Property("created"), Property("modified"), model?.Comment ?? string.Empty);
    }
}

/// <summary>A property column the details pane can show, and whether it does.</summary>
public sealed partial class DetailColumn(string key) : ObservableObject
{
    /// <summary>The property's name (Kind, Owner, Rows, Size, Created, Modified, Comment).</summary>
    public string Key => key;

    public string Title => Loc.Instance["Details.Column." + key];

    [ObservableProperty] public partial bool IsShown { get; set; }
}

/// <summary>
/// The explorer's details pane: the children of a node in a sortable list with property columns of one's choice,
/// back, forward, up and sync with the tree, a search by name pattern below the node, and actions on several rows.
/// </summary>
public sealed partial class ExplorerDetailsViewModel : DudeDocument
{
    public const string KindName = "explorer-details";

    private readonly ExplorerToolViewModel _explorer;
    private readonly Stack<ExplorerNode> _back = new();
    private readonly Stack<ExplorerNode> _forward = new();

    public ExplorerDetailsViewModel(ExplorerToolViewModel explorer, string? id = null)
        : base(KindName, id ?? KindName, Loc.Instance["Details.Title"], "Details.Title")
    {
        _explorer = explorer;
        Columns = [.. new[] { "Kind", "Owner", "Rows", "Size", "Created", "Modified", "Comment" }.Select(k => new DetailColumn(k) { IsShown = k is "Kind" or "Rows" or "Created" })];
        foreach (var column in Columns)
        {
            column.PropertyChanged += (_, _) => ColumnsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The columns shown changed (the view lays the grid out again).</summary>
    public event EventHandler? ColumnsChanged;

    /// <summary>The node whose children are listed (null before the first sync).</summary>
    [ObservableProperty] public partial ExplorerNode? Location { get; private set; }

    /// <summary>Where the location is: its path from the data source.</summary>
    public string LocationText => Location is null ? Loc.Instance["Details.Empty"] : Location.PathBelow(null);

    public ObservableCollection<DetailRow> Rows { get; } = [];

    public ObservableCollection<DetailColumn> Columns { get; }

    /// <summary>The rows selected in the list.</summary>
    public IList<DetailRow> SelectedRows { get; set; } = [];

    /// <summary>A name pattern (* and ? wildcards, or % and _) searched below the location; empty lists its children.</summary>
    [ObservableProperty] public partial string Search { get; set; } = string.Empty;

    [ObservableProperty] public partial string? Status { get; set; }

    public bool CanGoBack => _back.Count > 0;

    public bool CanGoForward => _forward.Count > 0;

    public bool CanGoUp => Location?.Parent is not null;

    /// <summary>Lists what the tree has selected (the details follow the tree).</summary>
    [RelayCommand]
    public Task Sync() => _explorer.Selected is { } node ? GoAsync(node, remember: true) : Task.CompletedTask;

    [RelayCommand]
    public Task Back() => Step(_back, _forward);

    [RelayCommand]
    public Task Forward() => Step(_forward, _back);

    [RelayCommand]
    public Task Up() => Location?.Parent is { } parent ? GoAsync(parent, remember: true) : Task.CompletedTask;

    /// <summary>Opens a row: a node with children becomes the location; the tree selects it too.</summary>
    public Task OpenAsync(DetailRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _explorer.Selected = row.Node;
        return row.Node.HasLazyChildren || row.Node.Children.Count > 0 ? GoAsync(row.Node, remember: true) : Task.CompletedTask;
    }

    /// <summary>The DDL generator for the selected objects.</summary>
    [RelayCommand]
    public void ScriptSelected()
    {
        var objects = Objects();
        if (objects.Count > 0)
        {
            _explorer.ScriptObjects(objects);
        }
    }

    /// <summary>Drops the selected objects after one confirmation.</summary>
    [RelayCommand]
    public async Task DropSelected()
    {
        var objects = Objects();
        if (objects.Count > 0)
        {
            await _explorer.DropObjectsAsync(objects).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Lists the location again; after the tree reloaded, the node now at the same place in it.</summary>
    [RelayCommand]
    public Task RefreshAsync()
    {
        if (Location is not { } here)
        {
            return Task.CompletedTask;
        }

        var path = here.PathBelow(null);
        var now = _explorer.Roots.SelectMany(r => r.SelfAndDescendants()).FirstOrDefault(n => n.PathBelow(null) == path) ?? here;
        return GoAsync(now, remember: false);
    }

    private List<ObjectNode> Objects() => [.. SelectedRows.Select(r => r.Node).OfType<ObjectNode>()];

    partial void OnSearchChanged(string value)
    {
        Fill();
        ColumnsChanged?.Invoke(this, EventArgs.Empty); // found rows show where they are
    }

    private async Task Step(Stack<ExplorerNode> from, Stack<ExplorerNode> to)
    {
        if (from.TryPop(out var node))
        {
            to.Push(Location!);
            await GoAsync(node, remember: false).ConfigureAwait(true);
        }
    }

    private async Task GoAsync(ExplorerNode node, bool remember)
    {
        if (remember && Location is { } here && here != node)
        {
            _back.Push(here);
            _forward.Clear();
        }

        Location = node;
        if (node.HasLazyChildren && !node.IsLoaded)
        {
            await node.LoadAsync().ConfigureAwait(true);
        }

        Fill();
        OnPropertyChanged(nameof(LocationText));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
    }

    /// <summary>The location's children, or the nodes below it whose names match the search.</summary>
    private void Fill()
    {
        Rows.Clear();
        if (Location is not { } here)
        {
            return;
        }

        if (Search.Trim().Length == 0)
        {
            foreach (var child in here.Children.Where(c => c is not MessageNode))
            {
                Rows.Add(DetailRow.Of(child));
            }

            Status = Loc.Instance.Format("Details.Count", Rows.Count);
            return;
        }

        var pattern = Pattern(Search.Trim());
        foreach (var found in Below(here).Where(n => n is ObjectNode && pattern.IsMatch(n.Label)))
        {
            Rows.Add(DetailRow.Of(found, found.Parent!.PathBelow(here))); // below the location: it has a parent
        }

        Status = Loc.Instance.Format("Details.Found", Rows.Count);
    }

    /// <summary>Every node below one, opening the object folders that load on demand (the tree's model is already read).</summary>
    private static IEnumerable<ExplorerNode> Below(ExplorerNode node) => node.Children.SelectMany(c => c.SelfAndDescendants());

    /// <summary>A name pattern as a regular expression: * or % for any text, ? or _ for one character, case ignored.</summary>
    internal static Regex Pattern(string text)
    {
        var expression = Regex.Escape(text).Replace(@"\*", ".*", StringComparison.Ordinal).Replace("%", ".*", StringComparison.Ordinal)
            .Replace(@"\?", ".", StringComparison.Ordinal).Replace("_", ".", StringComparison.Ordinal);
        var whole = text.IndexOfAny(['*', '%', '?', '_']) >= 0 ? $"^{expression}$" : expression; // plain text matches anywhere
        return new Regex(whole, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    /// <summary>A size in bytes as people read it.</summary>
    public static string SizeText(long? bytes) => bytes is { } b ? Tools.Values.CellValues.Size(b) : string.Empty;

    /// <summary>A row count with group separators.</summary>
    public static string RowsText(long? rows) => rows?.ToString("N0", CultureInfo.CurrentCulture) ?? string.Empty;
}
