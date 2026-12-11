using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Microsoft.Extensions.Logging;

namespace Dude.App.ViewModels;

/// <summary>How much is loaded per schema (levels picked by size or set by the user) and refreshing only what changed.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>Schemas with at most this many objects load in full when levels are picked automatically.</summary>
    internal const int SmallSchema = 300;

    /// <summary>Schemas with more objects than this load names only when levels are picked automatically.</summary>
    internal const int HugeSchema = 3000;

    internal static IntrospectionLevel ToSdk(ExplorerLevel level) => level switch
    {
        ExplorerLevel.NamesOnly => IntrospectionLevel.NamesOnly,
        ExplorerLevel.Full => IntrospectionLevel.Full,
        _ => IntrospectionLevel.NoSources,
    };

    /// <summary>The level picked from a schema's size: small or default schemas in full, huge ones by name only.</summary>
    internal static IntrospectionLevel AutoLevel(DbObject schema, string defaultSchema)
    {
        var objects = schema.Descendants().Count() - 1;
        return objects <= SmallSchema || schema.Name == defaultSchema ? IntrospectionLevel.Full
            : objects > HugeSchema ? IntrospectionLevel.NamesOnly
            : IntrospectionLevel.NoSources;
    }

    /// <summary>
    /// Loads a database's metadata. With levels picked by size or set per schema, names come first, then each group of
    /// schemas is loaded again at its own level.
    /// </summary>
    internal async Task<DbObject> InspectAsync(ISchemaInspector inspector, DataSource source)
    {
        var scope = ScopeFor(source);
        var overrides = Options.SchemaLevels.Where(l => l.DataSourceId == source.Id).ToList();
        var bundled = Options.BundledCatalogs.Where(BundledCatalogs.Names.Contains).ToHashSet(StringComparer.Ordinal);
        if (!Options.AutoLevel && overrides.Count == 0 && (bundled.Count == 0 || !scope.IncludeSystem))
        {
            return WithBundled(await inspector.InspectAsync(scope).ConfigureAwait(true), bundled);
        }

        var model = await inspector.InspectAsync(scope with { Level = IntrospectionLevel.NamesOnly }).ConfigureAwait(true);
        var defaultSchema = source.DefaultSchema is { Length: > 0 } named ? named : "public";
        var levels = model.ChildrenOf(ObjectKind.Schema).ToLookup(s =>
            overrides.FirstOrDefault(o => o.Schema == s.Name) is { } chosen ? ToSdk(chosen.Level)
            : Options.AutoLevel ? AutoLevel(s, defaultSchema)
            : scope.Level, s => s.Name);
        foreach (var group in levels.Where(g => g.Key != IntrospectionLevel.NamesOnly && g.Any(s => !bundled.Contains(s))))
        {
            var loaded = await inspector.InspectAsync(scope with { Schemas = [.. group.Where(s => !bundled.Contains(s))], Level = group.Key }).ConfigureAwait(true);
            foreach (var schema in loaded.ChildrenOf(ObjectKind.Schema).ToList())
            {
                model.Replace(schema);
            }
        }

        return WithBundled(model, bundled);
    }

    /// <summary>Puts the bundled metadata of the chosen catalogs in place of what was read (or next to it, hidden, when system objects are not shown).</summary>
    private static DbObject WithBundled(DbObject model, HashSet<string> bundled)
    {
        foreach (var name in bundled)
        {
            model.Replace(BundledCatalogs.Schema(name)!);
        }

        return model;
    }

    /// <summary>The bundled catalogs for the View options menu, each checked when used.</summary>
    public IReadOnlyList<ToggleChoice> BundledChoices
    {
        get
        {
            _bundledChoices ??= [.. BundledCatalogs.Names.Select(n => new ToggleChoice(n, ToggleBundledCatalogCommand, n, translate: false))];
            foreach (var choice in _bundledChoices)
            {
                choice.IsChecked = Options.BundledCatalogs.Contains(choice.Parameter);
            }

            return _bundledChoices;
        }
    }

    private List<ToggleChoice>? _bundledChoices;

    /// <summary>Takes a catalog from the bundled metadata, or from the server again; the data sources load again.</summary>
    [RelayCommand]
    public void ToggleBundledCatalog(string name) => SetOption(
        o =>
        {
            if (!o.BundledCatalogs.Remove(name))
            {
                o.BundledCatalogs.Add(name);
            }
        },
        reload: true);

    /// <summary>The level set directly on a schema, if any.</summary>
    internal ExplorerLevel? SchemaLevelOf(DataSource source, string schema) =>
        Options.SchemaLevels.FirstOrDefault(l => l.DataSourceId == source.Id && l.Schema == schema)?.Level;

    /// <summary>Sets (or with "Inherit", clears) the level of the selected schema and loads its data source again.</summary>
    [RelayCommand]
    public async Task SetSchemaLevel(string? level)
    {
        if (Selected is not ObjectNode { Model.Kind: ObjectKind.Schema } node)
        {
            return;
        }

        var id = node.Source.Source.Id;
        var name = node.Model.Name;
        Options.SchemaLevels.RemoveAll(l => l.DataSourceId == id && l.Schema == name);
        if (Enum.TryParse<ExplorerLevel>(level, out var chosen))
        {
            Options.SchemaLevels.Add(new SchemaLevel(id, name, chosen));
        }

        Services.Settings.Save();
        await node.Source.RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>Picks levels by size, or not.</summary>
    public bool AutoLevels
    {
        get => Option(o => o.AutoLevel);
        set => SetOption(o => o.AutoLevel = value, reload: true);
    }

    /// <summary>Shows each schema's level next to it.</summary>
    public bool ShowLevels
    {
        get => Option(o => o.ShowLevels);
        set => SetOption(o => o.ShowLevels = value);
    }

    /// <summary>Refresh reloads everything instead of only what changed (an expert option).</summary>
    public bool FullReloads
    {
        get => Option(o => o.FullReloads);
        set => SetOption(o => o.FullReloads = value);
    }

    // ---- Incremental refresh --------------------------------------------------------------------

    private const string RelationTokens =
        "SELECT n.nspname, c.relname, c.relkind::text, c.xmin::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
        "WHERE c.relkind IN ('r', 'p', 'v', 'm', 'f', 'S')";

    /// <summary>SQL Server's: each table, view and sequence with the time its definition last changed.</summary>
    private const string SqlServerRelationTokens =
        "SELECT s.name, o.name, RTRIM(o.type), CONVERT(varchar(30), o.modify_date, 126) FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id " +
        "WHERE o.type IN ('U', 'V', 'SO')";

    internal static ObjectKind KindOf(string relkind) => relkind switch
    {
        "v" or "V" => ObjectKind.View,
        "SO" => ObjectKind.Sequence,
        "m" => ObjectKind.MaterializedView,
        "f" => ObjectKind.ForeignTable,
        "S" => ObjectKind.Sequence,
        _ => ObjectKind.Table,
    };

    /// <summary>Each relation of the loaded schemas with a token that changes whenever its definition changes.</summary>
    internal static async Task<Dictionary<(string Schema, string Name, ObjectKind Kind), string>> TokensAsync(IDbSession session, DbObject model, string driverId = "postgresql")
    {
        var schemas = model.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var tokens = new Dictionary<(string, string, ObjectKind), string>();
        foreach (var row in await ObjectSql.QueryAsync(session, driverId == "sqlserver" ? SqlServerRelationTokens : RelationTokens).ConfigureAwait(true))
        {
            var schema = (string)row[0]!;
            if (schemas.Contains(schema))
            {
                tokens[(schema, (string)row[1]!, KindOf((string)row[2]!))] = (string)row[3]!;
            }
        }

        return tokens;
    }

    /// <summary>
    /// Refreshes a data source: only the tables, views and sequences that changed since the last load (new, altered,
    /// dropped), unless "always reload everything" is on or nothing was loaded yet.
    /// </summary>
    internal async Task RefreshDataSourceAsync(DataSourceNode node)
    {
        if (Options.FullReloads || node.Model is null || node.Tokens is null)
        {
            await node.RefreshAsync().ConfigureAwait(true);
            return;
        }

        var connection = await MetadataConnectionAsync(node.Source).ConfigureAwait(true);
        var model = node.Model;
        var now = await TokensAsync(connection.Session, model, node.Source.DriverId).ConfigureAwait(true);
        var before = node.Tokens;
        var inspector = (ISchemaInspector)connection.Session;
        var changed = 0;
        foreach (var key in before.Keys.Where(k => !now.ContainsKey(k)))
        {
            if (model.Find(ObjectKind.Schema, key.Schema)?.Find(key.Kind, key.Name) is { } gone)
            {
                gone.Parent!.Remove(gone);
                changed++;
            }
        }

        foreach (var (key, token) in now.Where(p => !before.TryGetValue(p.Key, out var old) || old != p.Value))
        {
            var schema = model.Find(ObjectKind.Schema, key.Schema)!;
            var probe = new DbObject(ObjectKind.Schema, key.Schema).Add(new DbObject(key.Kind, key.Name));
            if (await inspector.InspectObjectAsync(probe).ConfigureAwait(true) is { } fresh)
            {
                schema.Replace(fresh);
                changed++;
            }
        }

        node.Tokens = now;
        node.Adopt(Snapshot(model));
        ApplyVirtual(node);
        if (node.IsSqlServer && Options.ShowPolicyHealth)
        {
            await node.ReadPolicyHealthAsync(connection.Session).ConfigureAwait(true); // the health state changes with each evaluation
        }

        node.Regroup();
        MarkOpenObjects();
        Services.LoggerFactory.CreateLogger("Explorer").LogInformation("Explorer refreshed {DataSource}: {Changed} objects changed", node.Source.Name, changed);
    }

    /// <summary>A new root holding the refreshed objects, so that whoever kept the old metadata sees it changed.</summary>
    internal static DbObject Snapshot(DbObject model)
    {
        var root = new DbObject(model.Kind, model.Name)
        {
            Subtype = model.Subtype,
            Id = model.Id,
            Owner = model.Owner,
            IsSystem = model.IsSystem,
            Comment = model.Comment,
            Source = model.Source,
            Level = model.Level,
            RefreshedAt = DateTimeOffset.Now,
        };
        foreach (var (key, value) in model.Properties)
        {
            root.Properties[key] = value;
        }

        foreach (var child in model.Children.ToList())
        {
            root.Add(child);
        }

        return root;
    }

    // ---- Outdated sources -----------------------------------------------------------------------

    /// <summary>The object as the tree holds it now (it may have been reloaded since <paramref name="target"/> was taken).</summary>
    internal static (DataSourceNode Source, string? Database, DbObject Model) Current(
        (DataSourceNode Source, string? Database, DbObject Model) target, ObjectKind kind, IReadOnlyList<string> path)
    {
        var root = target.Database is null ? target.Source.Model : target.Source.LoadedDatabases.GetValueOrDefault(target.Database);
        var now = root?.Descendants().FirstOrDefault(o => o.Kind == kind && o.Path.SequenceEqual(path));
        return target with { Model = now ?? target.Model };
    }

    /// <summary>
    /// When the tree holds a source (view query, routine body) that the server no longer has, says so and returns the
    /// object as it is now; otherwise the object itself.
    /// </summary>
    internal async Task<DbObject> CheckOutdatedAsync(ISchemaInspector inspector, DbObject model)
    {
        if (model.Source is null || model.Kind is not (ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.Function or ObjectKind.Procedure))
        {
            return model;
        }

        if (await inspector.InspectObjectAsync(model).ConfigureAwait(true) is { } fresh && fresh.Source != model.Source)
        {
            Notify(Loc.Instance["Explorer.ShowDdl"], Loc.Instance.Format("Explorer.OutdatedDdl", model.Name), NotificationSeverity.Warning);
            model.Ancestor(ObjectKind.Schema)?.Replace(fresh);

            return fresh;
        }

        return model;
    }

    private static string Letter(IntrospectionLevel level) => level switch
    {
        IntrospectionLevel.NamesOnly => "N",
        IntrospectionLevel.Full => "F",
        _ => "S",
    };

    /// <summary>The pill shown next to a schema: its level letter, with a dot when set on the schema itself.</summary>
    internal string? LevelPill(ObjectNode node) =>
        Options.ShowLevels && node.Model.Kind == ObjectKind.Schema
            ? Letter(node.Model.Level) + (SchemaLevelOf(node.Source.Source, node.Model.Name) is null ? string.Empty : "•")
            : null;
}
