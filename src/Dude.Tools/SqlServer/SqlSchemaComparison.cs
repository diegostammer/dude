using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Compare;

namespace Dude.Tools.SqlServer;

/// <summary>What a side of a SQL Server schema comparison is.</summary>
public enum SqlEndpointKind
{
    /// <summary>A database of a server.</summary>
    Database,

    /// <summary>A .dacpac file.</summary>
    Dacpac,

    /// <summary>A SQL project (.sqlproj).</summary>
    Project,
}

/// <summary>A side of a SQL Server schema comparison: a database (by connection string), a .dacpac or a project file.</summary>
public sealed record SqlEndpoint(SqlEndpointKind Kind, string Location)
{
    /// <summary>The database of a database side; null for files.</summary>
    public string? Database => Kind == SqlEndpointKind.Database ? new SqlConnectionStringBuilder(Location).InitialCatalog : null;

    /// <summary>What the side reads as: "server/database", or the file's name.</summary>
    public string Display => Kind == SqlEndpointKind.Database
        ? $"{new SqlConnectionStringBuilder(Location).DataSource}/{Database}"
        : Path.GetFileName(Location);
}

/// <summary>What applying a difference does to the target.</summary>
public enum SqlChange
{
    /// <summary>The object is created in the target.</summary>
    Add,

    /// <summary>The object is changed in the target.</summary>
    Change,

    /// <summary>The object is dropped from the target.</summary>
    Delete,
}

/// <summary>A difference of a comparison: the object (name, type, schema), what applying it does and its two definitions.</summary>
public sealed record SqlDifference(int Index, string Name, string Type, string Schema, SqlChange Change, string SourceScript, string TargetScript)
{
    /// <summary>The difference is applied (it can be excluded).</summary>
    public bool Included { get; internal set; } = true;

    /// <summary>The difference can be excluded on its own.</summary>
    public bool Excludable { get; init; } = true;
}

/// <summary>A script that makes the target like the source, and the warnings of rows it may lose.</summary>
public sealed record SqlCompareScript(string Script, IReadOnlyList<DeployAlert> Alerts);

/// <summary>
/// A SQL Server schema comparison with DacFx: a source and a target (databases, dacpacs or projects), options (switches
/// and object types left out), the differences with each one included or excluded, the script that applies the included
/// ones with its data-loss warnings, applying them to the target (a database, or the project's files), and .scmp files
/// that keep the sides, options and exclusions (connection strings are saved without passwords).
/// </summary>
public sealed class SqlSchemaComparison
{
    public const string Extension = ".scmp";

    private SchemaComparisonResult? _result;
    private readonly List<SchemaDifference> _differences = [];
    private readonly List<SchemaComparisonExcludedObjectId> _excludedSource = [];
    private readonly List<SchemaComparisonExcludedObjectId> _excludedTarget = [];

    /// <summary>Server-level objects and storage a comparison leaves out unless the user puts them back.</summary>
    public static IReadOnlyList<string> ServerLevelTypes { get; } =
    [
        "Audits", "Credentials", "CryptographicProviders", "DatabaseAuditSpecifications", "DatabaseOptions", "Endpoints", "ErrorMessages", "EventNotifications",
        "EventSessions", "Filegroups", "Files", "LinkedServerLogins", "LinkedServers", "Logins", "Routes", "ServerAuditSpecifications", "ServerRoleMembership",
        "ServerRoles", "ServerTriggers",
    ];

    public SqlSchemaComparison(SqlEndpoint source, SqlEndpoint target)
    {
        Source = source;
        Target = target;
        Options.ExcludedTypes.UnionWith(ServerLevelTypes);
    }

    public SqlEndpoint Source { get; set; }

    public SqlEndpoint Target { get; set; }

    public SqlDeployOptions Options { get; set; } = new();

    /// <summary>The differences of the last comparison, objects in type and name order.</summary>
    public IReadOnlyList<SqlDifference> Differences { get; private set; } = [];

    /// <summary>Errors of the last comparison (a side that could not be read).</summary>
    public IReadOnlyList<string> Errors { get; private set; } = [];

    /// <summary>Warnings of the last comparison (changes that may fail or lose rows, objects that will not be dropped).</summary>
    public IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <summary>Reads a .scmp file; database sides come back without their passwords (the caller supplies them before comparing).</summary>
    public static SqlSchemaComparison Load(string path)
    {
        var root = XDocument.Load(path).Root!;
        var (source, target) = (Endpoint(root, "SourceModelProvider"), Endpoint(root, "TargetModelProvider"));
        var comparison = new SchemaComparison(path);
        var loaded = new SqlSchemaComparison(source, target) { Options = SqlDeployOptions.From(comparison.Options) };
        loaded._excludedSource.AddRange(comparison.ExcludedSourceObjects);
        loaded._excludedTarget.AddRange(comparison.ExcludedTargetObjects);
        return loaded;
    }

    private static SqlEndpoint Endpoint(XElement root, string side)
    {
        var provider = root.Elements().FirstOrDefault(e => e.Name.LocalName == side) ?? throw new InvalidDataException($"The comparison has no {side}.");
        string? Value(string name) => provider.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
        return Value("ConnectionString") is { } connection ? new SqlEndpoint(SqlEndpointKind.Database, connection)
            : Value("ProjectFilePath") is { } project ? new SqlEndpoint(SqlEndpointKind.Project, project)
            : new SqlEndpoint(SqlEndpointKind.Dacpac, Value("DatabaseFileName") ?? throw new InvalidDataException($"The comparison's {side} is not a database, a project or a dacpac."));
    }

    /// <summary>Writes the comparison (sides, options, exclusions of the last comparison) to a .scmp file, without passwords.</summary>
    public void Save(string path)
    {
        var comparison = Create();
        if (_result is not null)
        {
            comparison.ExcludedSourceObjects.Clear();
            comparison.ExcludedTargetObjects.Clear();
            foreach (var difference in _differences.Where(d => !d.Included))
            {
                if (difference.SourceObject is { } source)
                {
                    comparison.ExcludedSourceObjects.Add(new SchemaComparisonExcludedObjectId(source.ObjectType, source.Name));
                }
                else
                {
                    comparison.ExcludedTargetObjects.Add(new SchemaComparisonExcludedObjectId(difference.TargetObject.ObjectType, difference.TargetObject.Name));
                }
            }
        }

        comparison.SaveToFile(path, overwrite: true);
        var document = XDocument.Load(path);
        foreach (var element in document.Descendants().Where(e => e.Name.LocalName == "ConnectionString"))
        {
            var builder = new SqlConnectionStringBuilder(element.Value);
            builder.Remove("Password");
            element.Value = builder.ConnectionString;
        }

        document.Save(path);
    }

    /// <summary>Compares the sides with the options; differences excluded before (by name and type, or in the .scmp file) stay excluded.</summary>
    public Task CompareAsync(CancellationToken cancellationToken = default)
    {
        var excluded = Differences.Where(d => !d.Included).Select(d => (d.Name, d.Type)).ToHashSet();
        return Task.Run(() =>
        {
            _result = Create().Compare(cancellationToken);

            // The file's exclusions are now the differences' own state; later comparisons carry that state instead.
            _excludedSource.Clear();
            _excludedTarget.Clear();
            var messages = _result.GetErrors().ToList();
            Errors = [.. messages.Where(e => e.MessageType == DacMessageType.Error).Select(e => e.Message)];
            Warnings = [.. messages.Where(e => e.MessageType != DacMessageType.Error).Select(e => e.Message)];
            _differences.Clear();
            // A side DacFx could not read leaves no differences at all (null), only the errors.
            _differences.AddRange((_result.Differences ?? []).OrderBy(d => TypeOf(d), StringComparer.Ordinal).ThenBy(NameOf, StringComparer.OrdinalIgnoreCase));
            Differences = [.. _differences.Select((d, i) => new SqlDifference(i, NameOf(d), TypeOf(d), SchemaOf(d), Change(d.UpdateAction),
                Script(d.SourceObject), Script(d.TargetObject))
            {
                Included = d.Included,
                Excludable = d.IsExcludable,
            })];
            foreach (var difference in Differences.Where(d => excluded.Contains((d.Name, d.Type))))
            {
                Include(difference, false);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Includes or excludes a difference; DacFx includes what it depends on (or excludes what depends on it) too. Returns
    /// false when the difference cannot change.
    /// </summary>
    public bool Include(SqlDifference difference, bool include)
    {
        ArgumentNullException.ThrowIfNull(difference);
        var result = _result ?? throw new InvalidOperationException("Compare first.");
        var dac = _differences[difference.Index];
        var changed = include ? result.Include(dac) : result.Exclude(dac);
        foreach (var item in Differences)
        {
            item.Included = _differences[item.Index].Included;
        }

        return changed;
    }

    /// <summary>The script that applies the included differences to the target database (named <paramref name="database"/> in it).</summary>
    public Task<SqlCompareScript> ScriptAsync(string database, CancellationToken cancellationToken = default)
    {
        var result = _result ?? throw new InvalidOperationException("Compare first.");
        return Task.Run(() =>
        {
            var script = result.GenerateScript(database, cancellationToken);
            if (!script.Success)
            {
                throw new InvalidOperationException(script.Message);
            }

            // The comparison's warnings say which included changes may lose rows; the script's comments say more.
            var excluded = Differences.Where(d => !d.Included).Select(d => d.Name).ToList();
            var alerts = Warnings.Where(w => w.Contains("data loss", StringComparison.OrdinalIgnoreCase) && !excluded.Any(n => w.Contains(n, StringComparison.OrdinalIgnoreCase)))
                .Select(w => new DeployAlert("DataLoss", w)).ToList();
            alerts.AddRange(DacTasks.Preview(script.Script, null).Alerts.Where(a => !alerts.Any(b => b.Text == a.Text)));
            return new SqlCompareScript(script.Script, alerts);
        }, cancellationToken);
    }

    /// <summary>Applies the included differences to the target (a database, or the project's files); returns the errors, empty when it worked.</summary>
    public Task<IReadOnlyList<string>> ApplyAsync(CancellationToken cancellationToken = default)
    {
        var result = _result ?? throw new InvalidOperationException("Compare first.");
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            if (Target.Kind == SqlEndpointKind.Project)
            {
                var project = SqlProject.Load(Target.Location);
                var published = result.PublishChangesToProject(project.Folder, DacExtractTarget.SchemaObjectType);
                return published.Success ? [] : [published.ErrorMessage];
            }

            if (Target.Kind != SqlEndpointKind.Database)
            {
                return ["Changes can only be applied to a database or a project."];
            }

            var outcome = result.PublishChangesToDatabase(cancellationToken);
            return outcome.Success ? [] : [.. outcome.Errors.Select(e => e.Message)];
        }, cancellationToken);
    }

    private SchemaComparison Create()
    {
        var comparison = new SchemaComparison(Create(Source), Create(Target));
        Options.Apply(comparison.Options);
        foreach (var id in _excludedSource)
        {
            comparison.ExcludedSourceObjects.Add(id);
        }

        foreach (var id in _excludedTarget)
        {
            comparison.ExcludedTargetObjects.Add(id);
        }

        return comparison;
    }

    private static SchemaCompareEndpoint Create(SqlEndpoint endpoint) => endpoint.Kind switch
    {
        SqlEndpointKind.Dacpac => new SchemaCompareDacpacEndpoint(endpoint.Location),
        SqlEndpointKind.Project => Project(SqlProject.Load(endpoint.Location)),
        _ => new SchemaCompareDatabaseEndpoint(endpoint.Location),
    };

    private static SchemaCompareProjectEndpoint Project(SqlProject project) =>
        new(project.FilePath, [.. project.SqlFiles().Select(project.PathOf)], project.Platform.Dsp, DacExtractTarget.SchemaObjectType);

    /// <summary>An object's definition as DacFx scripts it (empty when the side has no such object).</summary>
    private static string Script(Microsoft.SqlServer.Dac.Model.TSqlObject? item) => item is not null && item.TryGetScript(out var script) ? script : string.Empty;

    /// <summary>The object a top-level difference is about (the source's, or the target's when only it has one).</summary>
    private static Microsoft.SqlServer.Dac.Model.TSqlObject ObjectOf(SchemaDifference difference) => difference.SourceObject ?? difference.TargetObject;

    private static string NameOf(SchemaDifference difference) => ObjectOf(difference).Name.ToString();

    private static string TypeOf(SchemaDifference difference) => ObjectOf(difference).ObjectType.Name;

    private static string SchemaOf(SchemaDifference difference) => ObjectOf(difference).Name.Parts is { Count: > 1 } parts ? parts[0] : string.Empty;

    private static SqlChange Change(SchemaUpdateAction action) => action switch
    {
        SchemaUpdateAction.Add => SqlChange.Add,
        SchemaUpdateAction.Delete => SqlChange.Delete,
        _ => SqlChange.Change,
    };
}
