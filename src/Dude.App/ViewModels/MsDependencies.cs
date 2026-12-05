using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>An object a SQL Server object depends on, or that depends on it: its schema, name and kind (sys.objects type_desc).</summary>
public sealed record MsDependency(string Schema, string Name, string Type)
{
    public string Label => $"{Schema}.{Name}";

    public string Kind => Type.Replace('_', ' ').ToLowerInvariant();
}

/// <summary>
/// SQL Server object dependencies: what references an object (views, routines, triggers through
/// sys.sql_expression_dependencies, tables through foreign keys) or what it references.
/// </summary>
public static class MsDependencies
{
    /// <summary>The query listing the objects that depend on schema.name (<paramref name="dependents"/>) or that it depends on.</summary>
    public static string Query(string schema, string name, bool dependents)
    {
        var target = $"OBJECT_ID({MsSql.S(MsSql.Q(schema) + "." + MsSql.Q(name))})";
        var (expression, keys) = dependents
            ? ("d.referencing_id", $"SELECT fk.parent_object_id FROM sys.foreign_keys fk WHERE fk.referenced_object_id = {target} AND fk.parent_object_id <> fk.referenced_object_id")
            : ("d.referenced_id", $"SELECT fk.referenced_object_id FROM sys.foreign_keys fk WHERE fk.parent_object_id = {target} AND fk.parent_object_id <> fk.referenced_object_id");
        var filter = dependents ? "d.referenced_id" : "d.referencing_id";
        return $"""
            SELECT DISTINCT OBJECT_SCHEMA_NAME(o.object_id), o.name, o.type_desc
            FROM sys.objects o
            WHERE o.object_id IN (SELECT {expression} FROM sys.sql_expression_dependencies d WHERE {filter} = {target} AND {expression} IS NOT NULL
                                  UNION {keys})
              AND o.object_id <> {target}
            ORDER BY 1, 2
            """;
    }

    /// <summary>The objects that depend on schema.name, or that it depends on.</summary>
    public static async Task<IReadOnlyList<MsDependency>> ReadAsync(Sdk.Sessions.IDbSession session, string schema, string name, bool dependents) =>
        [.. (await ObjectSql.QueryAsync(session, Query(schema, name, dependents)).ConfigureAwait(true)).Select(r => new MsDependency((string)r[0]!, (string)r[1]!, (string)r[2]!))];
}

/// <summary>A row of the dependency tree: a heading, or an object whose own dependencies (same direction) load when it opens.</summary>
public sealed partial class MsDependencyNode : ObservableObject
{
    private readonly Func<MsDependencyNode, Task>? _load;
    private bool _loaded;

    public MsDependencyNode(string label, MsDependency? item, Func<MsDependencyNode, Task>? load)
    {
        Label = label;
        Item = item;
        _load = load;
        if (load is not null)
        {
            Children.Add(new MsDependencyNode(Loc.Instance["Explorer.Loading"], null, null));
        }
    }

    public string Label { get; }

    public MsDependency? Item { get; }

    public string Detail => Item?.Kind ?? string.Empty;

    public ObservableCollection<MsDependencyNode> Children { get; } = [];

    [ObservableProperty] public partial bool IsExpanded { get; set; }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !_loaded && _load is not null)
        {
            _loaded = true;
            _ = _load(this);
        }
    }
}

/// <summary>The dependencies of a SQL Server object: the objects that depend on it and the ones it depends on, each opening further.</summary>
public sealed partial class MsDependenciesViewModel : AdminDocument
{
    public const string KindName = "mssql-dependencies";

    public MsDependenciesViewModel(AppServices services, DataSource source, string schema, string name, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{source.Database}:{schema}.{name}", Loc.Instance.Format("Deps.Title", $"{schema}.{name}"))
    {
        Schema = schema;
        Name = name;
    }

    public string Schema { get; }

    /// <summary>The database, schema and name an id names, or null when it names none.</summary>
    public static (string Database, string Schema, string Name)? TargetOf(string id) =>
        id.Split(':', 4) is [_, _, var database, var target] && target.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot
            ? (database, target[..dot], target[(dot + 1)..]) : null;

    public string Name { get; }

    public override string ObjectKey => Id;

    public ObservableCollection<MsDependencyNode> Roots { get; } = [];

    protected override Task LoadAsync()
    {
        Roots.Clear();
        var label = $"{Schema}.{Name}";
        Roots.Add(new MsDependencyNode(Loc.Instance.Format("Deps.DependOn", label), null, node => FillAsync(node, Schema, Name, dependents: true)) { IsExpanded = true });
        Roots.Add(new MsDependencyNode(Loc.Instance.Format("Deps.DependsOn", label), null, node => FillAsync(node, Schema, Name, dependents: false)) { IsExpanded = true });
        return Task.CompletedTask;
    }

    /// <summary>Loads a row's children: none says so; an error shows in the status line.</summary>
    private async Task FillAsync(MsDependencyNode node, string schema, string name, bool dependents)
    {
        try
        {
            var found = await MsDependencies.ReadAsync(await SessionAsync().ConfigureAwait(true), schema, name, dependents).ConfigureAwait(true);
            node.Children.Clear();
            foreach (var item in found)
            {
                node.Children.Add(new MsDependencyNode(item.Label, item, child => FillAsync(child, item.Schema, item.Name, dependents)));
            }

            if (found.Count == 0)
            {
                node.Children.Add(new MsDependencyNode(Loc.Instance["Deps.None"], null, null));
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            node.Children.Clear();
            Status = e.Message;
            StatusIsError = true;
        }
    }
}
