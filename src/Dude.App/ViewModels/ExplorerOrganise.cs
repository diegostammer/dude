using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>A virtual folder in the tree: groups databases or objects of one container without changing the database.</summary>
public sealed class VirtualFolderNode(DataSourceNode source, string container, string path, bool hidden) : ExplorerNode
{
    public DataSourceNode Source => source;

    /// <summary>The container it groups in ("@databases" or "db.schema").</summary>
    public string Container => container;

    /// <summary>Full folder path ("a/b").</summary>
    public string Path => path;

    public bool IsHidden => hidden;

    public override string Label => path.Contains('/', StringComparison.Ordinal) ? path[(path.LastIndexOf('/') + 1)..] : path;

    public override string Icon => "FolderOpen";

    public override string? Detail => Children.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A filter of a set, as edited in the filter manager.</summary>
public sealed partial class FilterRow(ObjectFilter filter, string? sourceName = null) : ObservableObject
{
    public ObjectFilter Filter { get; } = filter;

    public string Kind => Filter.Kind ?? Loc.Instance["Search.AllKinds"];

    public string Include => Filter.Include ?? string.Empty;

    public string Exclude => Filter.Exclude ?? string.Empty;

    /// <summary>Where it applies: a schema or database, a data source, or everywhere.</summary>
    public string Scope => Filter.Container ?? sourceName ?? Loc.Instance["Filters.Everywhere"];
}

/// <summary>Object filters, labels and virtual folders of the explorer.</summary>
public sealed partial class ExplorerToolViewModel
{
    // ---- Filters ---------------------------------------------------------------------------------

    /// <summary>True when <paramref name="name"/> matches one of the comma-separated LIKE masks (% any text, _ one character).</summary>
    internal static bool MatchesMask(string masks, string name) =>
        masks.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(mask =>
            Regex.IsMatch(name, "^" + Regex.Escape(mask).Replace("%", ".*", StringComparison.Ordinal).Replace("_", ".", StringComparison.Ordinal) + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

    /// <summary>Whether the active filter set lets an object show: every filter that applies to it must keep it.</summary>
    internal bool FiltersPass(DataSourceNode source, DbObject model)
    {
        if (Options.FilterSets.FirstOrDefault(s => s.Name == Options.ActiveFilterSet) is not { } set)
        {
            return true;
        }

        var container = model.Parent is { } parent ? string.Join('.', parent.Path) : string.Empty;
        foreach (var filter in set.Filters.Where(f => (f.Kind is null || f.Kind == model.Kind.ToString())
            && (f.DataSourceId is null || f.DataSourceId == source.Source.Id)
            && (f.Container is null || container == f.Container || container.StartsWith(f.Container + ".", StringComparison.Ordinal))))
        {
            if ((filter.Include is { Length: > 0 } include && !MatchesMask(include, model.Name))
                || (filter.Exclude is { Length: > 0 } exclude && MatchesMask(exclude, model.Name)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The filter sets for the View options menu, the active one checked (and "No filters").</summary>
    public IReadOnlyList<ToggleChoice> FilterSetChoices
    {
        get
        {
            // The same choices while the sets stay the same: a menu whose items are replaced does not close when clicked.
            if (_filterSetChoices is null || !_filterSetChoices.Skip(1).Select(c => c.Parameter).SequenceEqual(Options.FilterSets.Select(s => s.Name)))
            {
                _filterSetChoices = [new ToggleChoice("Filters.None", UseFilterSetCommand, string.Empty), .. Options.FilterSets.Select(s => new ToggleChoice(s.Name, UseFilterSetCommand, s.Name, translate: false))];
            }

            foreach (var choice in _filterSetChoices)
            {
                choice.IsChecked = choice.Parameter == (Options.ActiveFilterSet ?? string.Empty);
            }

            return _filterSetChoices;
        }
    }

    private List<ToggleChoice>? _filterSetChoices;

    /// <summary>Switches to a filter set ("" for none).</summary>
    [RelayCommand]
    public void UseFilterSet(string? name) => SetOption(o => o.ActiveFilterSet = string.IsNullOrEmpty(name) ? null : name);

    /// <summary>Raised to open the filter manager.</summary>
    public event EventHandler? ManageFiltersRequested;

    [RelayCommand]
    public void ManageFilters() => ManageFiltersRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The selected row is a container objects can be filtered in (a schema or a database).</summary>
    public bool CanFilterHere => Selected is ObjectNode { Model.Kind: ObjectKind.Schema } or DatabaseNode;

    /// <summary>Asks for names to keep (and to hide) in the selected schema or database, and adds it to the active filter set.</summary>
    [RelayCommand]
    public async Task FilterHere()
    {
        var container = Selected switch
        {
            ObjectNode { Model.Kind: ObjectKind.Schema } schema => (schema.Source, string.Join('.', schema.Model.Path)),
            DatabaseNode database => (database.Source, database.Info.Name),
            _ => ((DataSourceNode Source, string Path)?)null,
        };
        if (container is not { } target || await Ask(Loc.Instance["Filters.Include"], string.Empty).ConfigureAwait(true) is not { } include)
        {
            return;
        }

        var exclude = await Ask(Loc.Instance["Filters.Exclude"], string.Empty).ConfigureAwait(true) ?? string.Empty;
        var filter = new ObjectFilter(null, include.Length == 0 ? null : include, exclude.Length == 0 ? null : exclude) { DataSourceId = target.Source.Source.Id, Container = target.Path };
        AddFilter(Options.ActiveFilterSet ?? Loc.Instance["Filters.DefaultSet"], filter);
    }

    /// <summary>Adds a filter to a set (made when new) and uses that set.</summary>
    internal void AddFilter(string set, ObjectFilter filter) => SetOption(o =>
    {
        var existing = o.FilterSets.FirstOrDefault(s => s.Name == set);
        o.FilterSets.RemoveAll(s => s.Name == set);
        o.FilterSets.Add(new FilterSet(set, [.. existing?.Filters ?? [], filter]));
        o.ActiveFilterSet = set;
    });

    // ---- Labels ----------------------------------------------------------------------------------

    /// <summary>The label the user gave an object, if any.</summary>
    internal string? LabelOf(DataSourceNode source, string? database, DbObject model) =>
        Options.Labels.FirstOrDefault(l => l.DataSourceId == source.Source.Id && l.Database == database && l.Kind == model.Kind.ToString() && l.Path.SequenceEqual(model.Path))?.Label;

    public bool HasLabel => Selected is ObjectNode node && LabelOf(node.Source, node.Database, node.Model) is not null;

    /// <summary>Gives the selected object a label of the user's own (an empty one removes it).</summary>
    [RelayCommand]
    public async Task SetLabel()
    {
        if (Selected is not ObjectNode node || await Ask(Loc.Instance["Explorer.SetLabel"], node.Label).ConfigureAwait(true) is not { } label)
        {
            return;
        }

        SetOption(o =>
        {
            o.Labels.RemoveAll(l => l.DataSourceId == node.Source.Source.Id && l.Database == node.Database && l.Kind == node.Model.Kind.ToString() && l.Path.SequenceEqual(node.Model.Path));
            if (label.Trim().Length > 0 && label.Trim() != node.Model.Name)
            {
                o.Labels.Add(new ObjectLabel(node.Source.Source.Id, node.Database, [.. node.Model.Path], node.Model.Kind.ToString(), label.Trim()));
            }
        });
    }

    [RelayCommand]
    public void RemoveLabel()
    {
        if (Selected is ObjectNode node)
        {
            SetOption(o => o.Labels.RemoveAll(l => l.DataSourceId == node.Source.Source.Id && l.Database == node.Database && l.Path.SequenceEqual(node.Model.Path)));
        }
    }

    // ---- Virtual folders -------------------------------------------------------------------------

    internal const string DatabasesContainer = "@databases";

    /// <summary>The container and member name of a row that can go in a virtual folder.</summary>
    private static (DataSourceNode Source, string Container, string Name)? Groupable(ExplorerNode? node) => node switch
    {
        DatabaseNode d => (d.Source, DatabasesContainer, d.Info.Name),
        ObjectNode { Model.Parent: { } parent } o when o.Model.Kind is not ObjectKind.Column => (o.Source, string.Join('.', parent.Path), o.Model.Name),
        _ => null,
    };

    public bool CanGroup => Groupable(Selected) is not null;

    public bool IsVirtualFolderSelected => Selected is VirtualFolderNode;

    /// <summary>Puts the selected database or object in a virtual folder (asked, with the container's folders suggested); empty takes it out.</summary>
    [RelayCommand]
    public async Task MoveToVirtualFolder()
    {
        if (Groupable(Selected) is not { } item)
        {
            return;
        }

        var folders = Options.VirtualFolders.Where(f => f.DataSourceId == item.Source.Source.Id && f.Container == item.Container).Select(f => f.Name).ToList();
        IEnumerable<string> Suggest(string text) => folders.Where(f => f.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (await Ask(Loc.Instance["Explorer.VirtualFolder"], string.Empty, Suggest).ConfigureAwait(true) is not { } name)
        {
            return;
        }

        var path = DataSourceStore.NormalizeFolder(name);
        SetOption(o =>
        {
            var id = item.Source.Source.Id;
            for (var i = 0; i < o.VirtualFolders.Count; i++)
            {
                var f = o.VirtualFolders[i];
                if (f.DataSourceId == id && f.Container == item.Container && f.Members.Contains(item.Name))
                {
                    o.VirtualFolders[i] = f with { Members = [.. f.Members.Where(m => m != item.Name)] };
                }
            }

            if (path.Length > 0)
            {
                var existing = o.VirtualFolders.FirstOrDefault(f => f.DataSourceId == id && f.Container == item.Container && f.Name == path);
                o.VirtualFolders.Remove(existing!);
                o.VirtualFolders.Add((existing ?? new VirtualFolder(id, item.Container, path, [])) with { Members = [.. existing?.Members ?? [], item.Name] });
            }

            o.VirtualFolders.RemoveAll(f => f.Members.Count == 0);
        });
    }

    private void ChangeFolder(VirtualFolderNode node, Func<VirtualFolder, VirtualFolder?> change) => SetOption(o =>
    {
        foreach (var folder in o.VirtualFolders.Where(f => f.DataSourceId == node.Source.Source.Id && f.Container == node.Container
            && (f.Name == node.Path || f.Name.StartsWith(node.Path + "/", StringComparison.Ordinal))).ToList())
        {
            var index = o.VirtualFolders.IndexOf(folder);
            if (change(folder) is { } changed)
            {
                o.VirtualFolders[index] = changed;
            }
            else
            {
                o.VirtualFolders.RemoveAt(index);
            }
        }
    });

    [RelayCommand]
    public async Task RenameVirtualFolder()
    {
        if (Selected is VirtualFolderNode node && await Ask(Loc.Instance["Explorer.RenameFolder"], node.Label).ConfigureAwait(true) is { Length: > 0 } name)
        {
            var parent = node.Path.Contains('/', StringComparison.Ordinal) ? node.Path[..node.Path.LastIndexOf('/')] + "/" : string.Empty;
            var renamed = DataSourceStore.NormalizeFolder(parent + name.Replace('/', ' '));
            ChangeFolder(node, f => f with { Name = renamed + f.Name[node.Path.Length..] });
        }
    }

    /// <summary>Removes the virtual folder; its members go back to their place.</summary>
    [RelayCommand]
    public void RemoveVirtualFolder()
    {
        if (Selected is VirtualFolderNode node)
        {
            ChangeFolder(node, _ => null);
        }
    }

    /// <summary>Hides the folder and its members (shown again with "Show hidden"), or shows a hidden one.</summary>
    [RelayCommand]
    public void ToggleVirtualFolderHidden()
    {
        if (Selected is VirtualFolderNode node)
        {
            ChangeFolder(node, f => f with { Hidden = !node.IsHidden });
        }
    }

    public bool FlattenVirtualFolders
    {
        get => Option(o => o.FlattenVirtualFolders);
        set => SetOption(o => o.FlattenVirtualFolders = value);
    }

    /// <summary>Puts the members of a container's virtual folders into folder rows (nested by "/"), folders first.</summary>
    internal IReadOnlyList<ExplorerNode> VirtualFolders(DataSourceNode source, string container, IReadOnlyList<ExplorerNode> nodes)
    {
        var folders = Options.VirtualFolders.Where(f => f.DataSourceId == source.Source.Id && f.Container == container).ToList();
        if (folders.Count == 0 || Options.FlattenVirtualFolders)
        {
            return nodes;
        }

        static string NameOf(ExplorerNode node) => node switch
        {
            DatabaseNode d => d.Info.Name,
            ObjectNode o => o.Model.Name,
            _ => node.Label,
        };

        var byPath = new Dictionary<string, VirtualFolderNode>(StringComparer.Ordinal);
        var top = new List<ExplorerNode>();
        VirtualFolderNode FolderFor(string path, bool hidden)
        {
            if (byPath.TryGetValue(path, out var existing))
            {
                return existing;
            }

            var folder = new VirtualFolderNode(source, container, path, hidden);
            byPath[path] = folder;
            if (path.Contains('/', StringComparison.Ordinal))
            {
                FolderFor(path[..path.LastIndexOf('/')], hidden).Children.Add(folder);
            }
            else
            {
                top.Add(folder);
            }

            return folder;
        }

        var rest = new List<ExplorerNode>();
        foreach (var node in nodes)
        {
            if (folders.FirstOrDefault(f => f.Members.Contains(NameOf(node))) is { } folder)
            {
                if (!folder.Hidden || Options.ShowHidden)
                {
                    FolderFor(folder.Name, folder.Hidden).Children.Add(node);
                }
            }
            else
            {
                rest.Add(node);
            }
        }

        return [.. top.OrderBy(f => f.Label, NaturalComparer.Instance), .. rest];
    }
}

/// <summary>
/// The object filter manager: named sets of filters (names to keep and to hide, with % and _ wildcards), each for one
/// kind or every kind, everywhere or in one data source; one set is used at a time.
/// </summary>
public sealed partial class FilterSetsViewModel : DudeDocument
{
    public const string KindName = "filters";

    private readonly ExplorerToolViewModel _explorer;

    public FilterSetsViewModel(ExplorerToolViewModel explorer, string? id = null)
        : base(KindName, id ?? KindName, Loc.Instance["Filters.Title"], "Filters.Title")
    {
        _explorer = explorer;
        Scopes = [Loc.Instance["Filters.Everywhere"], .. explorer.Services.DataSources.All.Select(s => s.Name)];
        Scope = Scopes[0];
        Refresh();
    }

    private ExplorerSettings Options => _explorer.Options;

    public ObservableCollection<string> Sets { get; } = [];

    public ObservableCollection<FilterRow> Filters { get; } = [];

    /// <summary>"All kinds" and each object kind.</summary>
    public static IReadOnlyList<string> Kinds { get; } = [Loc.Instance["Search.AllKinds"], .. Enum.GetNames<ObjectKind>()];

    public IReadOnlyList<string> Scopes { get; }

    [ObservableProperty]
    public partial string? SelectedSet { get; set; }

    [ObservableProperty]
    public partial FilterRow? SelectedFilter { get; set; }

    [ObservableProperty]
    public partial string FilterKind { get; set; } = Kinds[0];

    [ObservableProperty]
    public partial string Include { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Exclude { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Scope { get; set; }

    /// <summary>The set in use, for display.</summary>
    public string Active => Options.ActiveFilterSet ?? Loc.Instance["Filters.None"];

    /// <summary>Asks for a name; null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskName { get; set; }

    partial void OnSelectedSetChanged(string? value) => ShowFilters();

    private void Refresh()
    {
        var selected = SelectedSet;
        Sets.Clear();
        foreach (var set in Options.FilterSets)
        {
            Sets.Add(set.Name);
        }

        SelectedSet = Sets.Contains(selected!) ? selected : Sets.FirstOrDefault();
        ShowFilters();
        OnPropertyChanged(nameof(Active));
    }

    private void ShowFilters()
    {
        Filters.Clear();
        foreach (var filter in Options.FilterSets.FirstOrDefault(s => s.Name == SelectedSet)?.Filters ?? [])
        {
            Filters.Add(new FilterRow(filter, _explorer.Services.DataSources.All.FirstOrDefault(s => s.Id == filter.DataSourceId)?.Name));
        }
    }

    private void Changed(Action<ExplorerSettings> change)
    {
        change(Options);
        _explorer.Services.Settings.Save();
        _explorer.ApplyOptions();
        Refresh();
    }

    [RelayCommand]
    public async Task NewSet()
    {
        if (AskName is not null && await AskName(Loc.Instance["Filters.NewSet"], string.Empty).ConfigureAwait(true) is { Length: > 0 } name
            && Options.FilterSets.All(s => s.Name != name.Trim()))
        {
            Changed(o => o.FilterSets.Add(new FilterSet(name.Trim(), [])));
            SelectedSet = name.Trim();
        }
    }

    [RelayCommand]
    public void DeleteSet()
    {
        if (SelectedSet is { } name)
        {
            Changed(o =>
            {
                o.FilterSets.RemoveAll(s => s.Name == name);
                if (o.ActiveFilterSet == name)
                {
                    o.ActiveFilterSet = null;
                }
            });
        }
    }

    /// <summary>Uses the selected set in the explorer.</summary>
    [RelayCommand]
    public void UseSet() => Changed(o => o.ActiveFilterSet = SelectedSet);

    [RelayCommand]
    public void UseNone() => Changed(o => o.ActiveFilterSet = null);

    /// <summary>Adds the filter being edited to the selected set.</summary>
    [RelayCommand]
    public void AddFilter()
    {
        if (SelectedSet is not { } name || (Include.Trim().Length == 0 && Exclude.Trim().Length == 0))
        {
            return;
        }

        var source = _explorer.Services.DataSources.All.FirstOrDefault(s => s.Name == Scope);
        var filter = new ObjectFilter(FilterKind == Kinds[0] ? null : FilterKind, Include.Trim().Length == 0 ? null : Include.Trim(), Exclude.Trim().Length == 0 ? null : Exclude.Trim())
        {
            DataSourceId = source?.Id,
        };
        Changed(o =>
        {
            var index = o.FilterSets.FindIndex(s => s.Name == name);
            o.FilterSets[index] = o.FilterSets[index] with { Filters = [.. o.FilterSets[index].Filters, filter] };
        });
        Include = string.Empty;
        Exclude = string.Empty;
    }

    [RelayCommand]
    public void RemoveFilter()
    {
        if (SelectedSet is { } name && SelectedFilter is { } row)
        {
            Changed(o =>
            {
                var index = o.FilterSets.FindIndex(s => s.Name == name);
                o.FilterSets[index] = o.FilterSets[index] with { Filters = [.. o.FilterSets[index].Filters.Where(f => f != row.Filter)] };
            });
        }
    }
}
