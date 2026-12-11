using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>Virtual foreign keys, columns and views of the explorer: defined in DUDE, kept per data source, shown with the real ones.</summary>
public sealed partial class ExplorerToolViewModel
{
    private readonly Dictionary<Guid, VirtualObjectSet> _virtual = [];

    /// <summary>The file a data source's virtual objects are kept in (chosen, or under DUDE's data folder).</summary>
    internal string VirtualFileOf(DataSource source) =>
        Options.VirtualObjectFiles.FirstOrDefault(f => f.DataSourceId == source.Id)?.Path
        ?? Path.Combine(Services.Paths.Data, "virtual", $"{source.Id:N}.xml");

    /// <summary>A data source's virtual objects (read from its file the first time).</summary>
    internal VirtualObjectSet VirtualSetOf(DataSource source)
    {
        if (!_virtual.TryGetValue(source.Id, out var set))
        {
            set = VirtualObjectSet.Load(VirtualFileOf(source));
            _virtual[source.Id] = set;
        }

        return set;
    }

    /// <summary>Adds the data source's virtual objects to its loaded metadata.</summary>
    internal void ApplyVirtual(DataSourceNode node)
    {
        if (node.Model is { } model)
        {
            VirtualObjects.Apply(model, VirtualSetOf(node.Source));
        }
    }

    /// <summary>Saves a changed set and shows it in the tree.</summary>
    internal void VirtualChanged(DataSourceNode node)
    {
        VirtualSetOf(node.Source).Save(VirtualFileOf(node.Source));
        ApplyVirtual(node);
        node.Regroup();
    }

    private ObjectNode? SelectedTableLike => Selected is ObjectNode { Model.Kind: ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView, Database: null, IsVirtual: false } node ? node : null;

    public bool CanAddVirtual => SelectedTableLike is not null;

    public bool CanAddVirtualView => Selected is DataSourceNode { Model: not null } or ObjectNode { Model.Kind: ObjectKind.Schema, Database: null };

    public bool IsVirtualSelected => Selected is ObjectNode { IsVirtual: true };

    public bool HasVirtualColumns => SelectedTableLike?.Model.ChildrenOf(ObjectKind.Column).Any(c => c.Properties.ContainsKey(VirtualObjects.Marker)) == true;

    /// <summary>The "Virtual objects" submenu has something for the selected row.</summary>
    public bool HasVirtualMenu => (CanAddVirtual || CanAddVirtualView || IsVirtualSelected) && Selected is not DataSourceNode;

    public bool CanGoToReferenced => Selected is ObjectNode { Model.Key.ReferencedTable: not null };

    [GeneratedRegex(@"^\s*(?<cols>[\w\s,]+?)\s*->\s*(?:(?<schema>\w+)\.)?(?<table>\w+)\s*\((?<ref>[\w\s,]+)\)\s*$")]
    private static partial Regex KeyPattern();

    private static IReadOnlyList<string> Split(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Adds a virtual foreign key to the selected table: "customer_id -> sales.customers(id)".</summary>
    [RelayCommand]
    public async Task AddVirtualForeignKey()
    {
        if (SelectedTableLike is not { } node || await Ask(Loc.Instance["Virtual.KeyPrompt"], string.Empty).ConfigureAwait(true) is not { } text)
        {
            return;
        }

        var m = KeyPattern().Match(text);
        if (!m.Success)
        {
            Notify(Loc.Instance["Virtual.Key"], Loc.Instance["Virtual.KeyFormat"], Core.Notifications.NotificationSeverity.Warning);
            return;
        }

        var schema = node.Model.Ancestor(ObjectKind.Schema)!.Name;
        var columns = Split(m.Groups["cols"].Value);
        VirtualSetOf(node.Source.Source).Keys.Add(new VirtualForeignKey($"{node.Model.Name}_{string.Join('_', columns)}_vfk", schema, node.Model.Name, columns,
            m.Groups["schema"].Success ? m.Groups["schema"].Value : schema, m.Groups["table"].Value, Split(m.Groups["ref"].Value)));
        VirtualChanged(node.Source);
    }

    /// <summary>Adds a virtual column computed by an expression to the selected table or view.</summary>
    [RelayCommand]
    public async Task AddVirtualColumn()
    {
        if (SelectedTableLike is not { } node
            || await Ask(Loc.Instance["Virtual.ColumnName"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } name
            || await Ask(Loc.Instance["Virtual.Expression"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } expression)
        {
            return;
        }

        VirtualSetOf(node.Source.Source).Columns.Add(new VirtualColumn(node.Model.Ancestor(ObjectKind.Schema)!.Name, node.Model.Name, name.Trim(), expression.Trim(), string.Empty));
        VirtualChanged(node.Source);
    }

    /// <summary>Saves a query (any statement, e.g. a process list) as a virtual view of the selected schema or data source.</summary>
    [RelayCommand]
    public async Task AddVirtualView()
    {
        var (source, schema) = Selected switch
        {
            DataSourceNode d => (d, string.Empty),
            ObjectNode o => (o.Source, o.Model.Name),
            _ => ((DataSourceNode?)null, string.Empty),
        };
        if (source is null || !CanAddVirtualView
            || await Ask(Loc.Instance["Virtual.ViewName"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } name
            || await Ask(Loc.Instance["Virtual.ViewSql"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } sql)
        {
            return;
        }

        VirtualSetOf(source.Source).Views.Add(new VirtualView(schema, name.Trim(), sql.Trim()));
        VirtualChanged(source);
    }

    /// <summary>Removes the selected virtual key, column or view.</summary>
    [RelayCommand]
    public void RemoveVirtualObject()
    {
        if (Selected is not ObjectNode { IsVirtual: true } node)
        {
            return;
        }

        var set = VirtualSetOf(node.Source.Source);
        var model = node.Model;
        var table = model.Parent!.Name;
        var schema = model.Ancestor(ObjectKind.Schema)?.Name ?? string.Empty;
        set.Keys.RemoveAll(k => k.Name == model.Name && k.Table == table && k.Schema == schema);
        set.Columns.RemoveAll(c => c.Name == model.Name && c.Table == table && c.Schema == schema);
        set.Views.RemoveAll(v => v.Name == model.Name && v.Schema == schema);
        Selected = null;
        VirtualChanged(node.Source);
    }

    /// <summary>Queries the selected table with its virtual columns computed, in a console.</summary>
    [RelayCommand]
    public void QueryWithVirtualColumns()
    {
        if (SelectedTableLike is not { } node || !HasVirtualColumns)
        {
            return;
        }

        var dialect = DialectOf(node);
        var extra = node.Model.ChildrenOf(ObjectKind.Column).Where(c => c.Properties.ContainsKey(VirtualObjects.Marker))
            .Select(c => $"({c.Column!.GeneratedExpression}) AS {dialect.QuoteIfNeeded(c.Name)}");
        RunInConsoleRequested?.Invoke(this, (node.EffectiveSource, $"SELECT *, {string.Join(", ", extra)} FROM {ObjectSql.Name(node.Model, dialect)};"));
    }

    /// <summary>Selects the table a (real or virtual) foreign key refers to.</summary>
    [RelayCommand]
    public void GoToReferenced()
    {
        if (Selected is ObjectNode { Model.Key: { ReferencedTable: { } table } key } node)
        {
            var schema = key.ReferencedSchema ?? node.Model.Ancestor(ObjectKind.Schema)?.Name;
            var database = node.Model.Ancestor(ObjectKind.Database)?.Name ?? string.Empty;
            Locate(node.Source, node.Database, schema is null ? [database, table] : [database, schema, table]);
        }
    }

    /// <summary>Raised to open the virtual foreign key rules of a data source.</summary>
    public event EventHandler<DataSourceNode>? VirtualRulesRequested;

    [RelayCommand]
    public void EditVirtualRules()
    {
        if (Selected is DataSourceNode { Model: not null } node)
        {
            VirtualRulesRequested?.Invoke(this, node);
        }
    }

    /// <summary>Asks where the selected data source's virtual objects are kept; they move to the new file.</summary>
    [RelayCommand]
    public async Task SetVirtualFile()
    {
        if (Selected is not DataSourceNode node || await Ask(Loc.Instance["Virtual.File"], VirtualFileOf(node.Source)).ConfigureAwait(true) is not { Length: > 0 } path)
        {
            return;
        }

        var set = VirtualSetOf(node.Source);
        SetOption(o =>
        {
            o.VirtualObjectFiles.RemoveAll(f => f.DataSourceId == node.Source.Id);
            o.VirtualObjectFiles.Add(new VirtualObjectsFile(node.Source.Id, path.Trim()));
        });
        set.Save(path.Trim());
    }
}

/// <summary>The virtual foreign key rules of a data source, with what each rule makes of the columns (the rule debugger).</summary>
public sealed partial class VirtualRulesViewModel : SourceDocument
{
    public const string KindName = "vrules";

    private readonly ExplorerToolViewModel _explorer;
    private readonly DataSourceNode _node;

    public VirtualRulesViewModel(AppServices services, ExplorerToolViewModel explorer, DataSourceNode node)
        : base(services, node.Source, KindName, $"{KindName}:{node.Source.Id:N}", Loc.Instance.Format("Virtual.RulesTitle", node.Source.Name))
    {
        _explorer = explorer;
        _node = node;
        Refresh();
    }

    public override string ObjectKey => Id!;

    public ObservableCollection<ForeignKeyRule> Rules { get; } = [];

    public ObservableCollection<RuleMatch> Matches { get; } = [];

    [ObservableProperty]
    public partial ForeignKeyRule? SelectedRule { get; set; }

    [ObservableProperty]
    public partial string ColumnPattern { get; set; } = @"^(\w+)_id$";

    [ObservableProperty]
    public partial string Target { get; set; } = "$1s.id";

    private void Refresh()
    {
        var set = _explorer.VirtualSetOf(_node.Source);
        Rules.Clear();
        foreach (var rule in set.Rules)
        {
            Rules.Add(rule);
        }

        Matches.Clear();
        foreach (var match in _node.Model is { } model ? set.Evaluate(model) : [])
        {
            Matches.Add(match);
        }
    }

    [RelayCommand]
    public void AddRule()
    {
        if (ColumnPattern.Trim().Length > 0 && Target.Trim().Length > 0)
        {
            _explorer.VirtualSetOf(_node.Source).Rules.Add(new ForeignKeyRule(ColumnPattern.Trim(), Target.Trim()));
            _explorer.VirtualChanged(_node);
            Refresh();
        }
    }

    [RelayCommand]
    public void RemoveRule()
    {
        if (SelectedRule is { } rule)
        {
            _explorer.VirtualSetOf(_node.Source).Rules.Remove(rule);
            _explorer.VirtualChanged(_node);
            Refresh();
        }
    }
}
