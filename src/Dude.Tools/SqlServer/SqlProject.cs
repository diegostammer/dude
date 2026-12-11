using System.Xml.Linq;

namespace Dude.Tools.SqlServer;

/// <summary>What a database reference of a project points at.</summary>
public enum SqlReferenceKind
{
    /// <summary>A .dacpac file.</summary>
    Dacpac,

    /// <summary>Another SQL project (.sqlproj).</summary>
    Project,

    /// <summary>A system database (master, msdb), from Microsoft's system dacpac packages.</summary>
    SystemDatabase,
}

/// <summary>
/// A database reference of a project: what it points at (a path, or a package id with its version) and how objects of
/// it are named: in the same database (no variable or literal), in another database (a SQLCMD variable or a literal
/// name), optionally on another server (a SQLCMD variable).
/// </summary>
public sealed record SqlReference(SqlReferenceKind Kind, string Include)
{
    public string? Version { get; init; }

    public string? DatabaseVariable { get; init; }

    public string? DatabaseLiteral { get; init; }

    public string? ServerVariable { get; init; }

    public bool SuppressMissing { get; init; }

    /// <summary>The name shown in the project tree: the file's name, or the system database's.</summary>
    public string Name => Kind == SqlReferenceKind.SystemDatabase
        ? Include[(Include.LastIndexOf('.') + 1)..].ToLowerInvariant()
        : Path.GetFileNameWithoutExtension(Include.Replace('\\', '/'));

    /// <summary>A system database reference ("master" or "msdb") for a platform; null when the platform has no package for it.</summary>
    public static SqlReference? ForSystemDatabase(SqlPlatform platform, string database)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(database);
        return platform.SystemPackage(database) is { } package
            ? new SqlReference(SqlReferenceKind.SystemDatabase, package.Id) { Version = package.Version, DatabaseLiteral = database.ToLowerInvariant() }
            : null;
    }
}

/// <summary>A SQLCMD variable of a project, with the value used when publishing does not give one.</summary>
public sealed record SqlCmdVariable(string Name, string DefaultValue);

/// <summary>A connection a project keeps: a DUDE data source and the database its queries and publishing use.</summary>
public sealed record ProjectConnection(Guid DataSourceId, string Database);

/// <summary>
/// An SDK-style SQL database project (a .sqlproj using Microsoft.Build.Sql): its name, target platform, SQLCMD
/// variables, database references, pre- and post-deployment scripts and the .sql files that build into a .dacpac (every
/// .sql file under the project folder except bin, obj, the deployment scripts and those removed from the build).
/// Unknown content of the project file is kept when it is saved. The connections are DUDE's own and live next to it,
/// in "&lt;name&gt;.sqlproj.user".
/// </summary>
public sealed class SqlProject
{
    /// <summary>The Microsoft.Build.Sql SDK version new projects use.</summary>
    public const string SdkVersion = "2.4.0";

    public const string Extension = ".sqlproj";

    private const string SdkName = "Microsoft.Build.Sql";

    private static readonly HashSet<string> Managed = new(StringComparer.OrdinalIgnoreCase)
    {
        "SqlCmdVariable", "ArtifactReference", "ProjectReference", "PreDeploy", "PostDeploy", "Build",
    };

    private readonly XDocument _document;

    private SqlProject(string path, XDocument document)
    {
        FilePath = Path.GetFullPath(path);
        _document = document;
        var root = document.Root!;
        Name = Property("Name") ?? Path.GetFileNameWithoutExtension(path);
        Platform = SqlPlatform.FromDsp(Property("DSP")) ?? SqlPlatform.Default;
        Collation = Property("ModelCollation");
        foreach (var item in root.Elements("ItemGroup").Elements())
        {
            var include = (string?)item.Attribute("Include");
            switch (item.Name.LocalName)
            {
                case "SqlCmdVariable" when include is not null:
                    Variables.Add(new SqlCmdVariable(include, Child(item, "DefaultValue") ?? string.Empty));
                    break;
                case "ArtifactReference" when include is not null:
                    References.Add(Reference(SqlReferenceKind.Dacpac, include, item));
                    break;
                case "ProjectReference" when include is not null:
                    References.Add(Reference(SqlReferenceKind.Project, include, item));
                    break;
                case "PackageReference" when include is not null && include.StartsWith("Microsoft.SqlServer.Dacpacs.", StringComparison.OrdinalIgnoreCase):
                    References.Add(Reference(SqlReferenceKind.SystemDatabase, include, item) with { Version = (string?)item.Attribute("Version") ?? Child(item, "Version") });
                    break;
                case "PreDeploy" when include is not null:
                    PreDeploy = Normalize(include);
                    break;
                case "PostDeploy" when include is not null:
                    PostDeploy = Normalize(include);
                    break;
                case "Build" when (string?)item.Attribute("Remove") is { } removed:
                    Excluded.Add(Normalize(removed));
                    break;
            }
        }

        Connections.AddRange(ReadConnections(UserFile));
    }

    /// <summary>The full path of the .sqlproj file.</summary>
    public string FilePath { get; }

    public string Folder => Path.GetDirectoryName(FilePath)!;

    /// <summary>The project's name (the dacpac and the default database are named after it).</summary>
    public string Name { get; set; }

    public SqlPlatform Platform { get; set; }

    /// <summary>The model collation ("1033, CI"); null for the platform's default.</summary>
    public string? Collation { get; set; }

    public List<SqlCmdVariable> Variables { get; } = [];

    public List<SqlReference> References { get; } = [];

    /// <summary>The pre-deployment script, relative to the project folder (forward slashes); null when there is none.</summary>
    public string? PreDeploy { get; set; }

    /// <summary>The post-deployment script, relative to the project folder; null when there is none.</summary>
    public string? PostDeploy { get; set; }

    /// <summary>Files (relative, forward slashes) removed from the build.</summary>
    public List<string> Excluded { get; } = [];

    public List<ProjectConnection> Connections { get; } = [];

    /// <summary>Where the connections are kept.</summary>
    public string UserFile => FilePath + ".user";

    /// <summary>Where a build writes the dacpac (bin/Debug/&lt;name&gt;.dacpac, as the SDK does).</summary>
    public string DacpacPath => Path.Combine(Folder, "bin", "Debug", Name + ".dacpac");

    /// <summary>Reads a project file.</summary>
    public static SqlProject Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
        if (document.Root!.Name.LocalName != "Project")
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not an MSBuild project.");
        }

        return new SqlProject(path, document);
    }

    /// <summary>Creates an empty SDK-style project "&lt;folder&gt;/&lt;name&gt;.sqlproj" (the folder is created when missing).</summary>
    public static SqlProject Create(string folder, string name, SqlPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(platform);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + Extension);
        if (File.Exists(path))
        {
            throw new IOException($"{path} already exists.");
        }

        var document = new XDocument(
            new XElement("Project", new XAttribute("Sdk", $"{SdkName}/{SdkVersion}"),
                new XElement("PropertyGroup", new XElement("Name", name), new XElement("DSP", platform.Dsp), new XElement("ModelCollation", "1033, CI"))));
        document.Save(path);
        return Load(path);
    }

    /// <summary>True when <paramref name="path"/> is an SDK-style SQL project (it names the Microsoft.Build.Sql SDK).</summary>
    public static bool IsSdkStyle(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var root = XDocument.Load(path).Root!;
        var sdk = (string?)root.Attribute("Sdk") ?? root.Elements("Sdk").Select(e => (string?)e.Attribute("Name")).FirstOrDefault() ?? string.Empty;
        return sdk.StartsWith(SdkName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The .sql files that build into the model, relative to the project folder, in path order.</summary>
    public IReadOnlyList<string> SqlFiles() =>
        [.. Files().Where(f => f.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) && !IsExcluded(f) && f != PreDeploy && f != PostDeploy)];

    /// <summary>
    /// Every file of the project folder (relative, forward slashes, path order), leaving out bin, obj, hidden folders
    /// (.git), the project file and the ".user" file beside any file (the project's connections, a comparison's data sources).
    /// </summary>
    public IReadOnlyList<string> Files()
    {
        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
        {
            var relative = Normalize(Path.GetRelativePath(Folder, file));
            var parts = relative.Split('/');
            var top = parts[0];
            if (!parts[..^1].Any(p => p.StartsWith('.')) && !top.Equals("bin", StringComparison.OrdinalIgnoreCase) && !top.Equals("obj", StringComparison.OrdinalIgnoreCase)
                && !relative.Equals(Path.GetFileName(FilePath), StringComparison.OrdinalIgnoreCase)
                && !(relative.EndsWith(".user", StringComparison.OrdinalIgnoreCase) && File.Exists(file[..^".user".Length])))
            {
                files.Add(relative);
            }
        }

        return [.. files.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>True when the file (relative) is removed from the build.</summary>
    public bool IsExcluded(string file) => Excluded.Contains(Normalize(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>Removes a file from the build, or puts it back.</summary>
    public void SetExcluded(string file, bool excluded)
    {
        var relative = Normalize(file);
        Excluded.RemoveAll(e => string.Equals(e, relative, StringComparison.OrdinalIgnoreCase));
        if (excluded)
        {
            Excluded.Add(relative);
        }
    }

    /// <summary>The full path of a file given relative to the project folder.</summary>
    public string PathOf(string relative) => Path.GetFullPath(Path.Combine(Folder, relative.Replace('\\', '/')));

    /// <summary>A path relative to the project folder, with forward slashes.</summary>
    public string Relative(string path) => Normalize(Path.GetRelativePath(Folder, path));

    /// <summary>Writes the project file (and the connections file when there are connections, or one already exists).</summary>
    public void Save()
    {
        var root = _document.Root!;
        SetProperty("Name", Name);
        SetProperty("DSP", Platform.Dsp);
        SetProperty("ModelCollation", Collation);
        foreach (var item in root.Elements("ItemGroup").Elements().Where(e => Managed.Contains(e.Name.LocalName)
            || (e.Name.LocalName == "PackageReference" && ((string?)e.Attribute("Include"))?.StartsWith("Microsoft.SqlServer.Dacpacs.", StringComparison.OrdinalIgnoreCase) == true)).ToList())
        {
            item.Remove();
        }

        foreach (var group in root.Elements("ItemGroup").Where(g => !g.HasElements).ToList())
        {
            group.Remove();
        }

        AddGroup(Variables.Select(v => new XElement("SqlCmdVariable", new XAttribute("Include", v.Name),
            new XElement("DefaultValue", v.DefaultValue), new XElement("Value", $"$(SqlCmdVar__{Variables.IndexOf(v) + 1})"))));
        AddGroup(References.Select(Element));
        AddGroup(new[] { ("PreDeploy", PreDeploy), ("PostDeploy", PostDeploy) }.Where(s => s.Item2 is not null)
            .Select(s => new XElement(s.Item1, new XAttribute("Include", s.Item2!)))
            .Concat(Excluded.Select(e => new XElement("Build", new XAttribute("Remove", e)))));
        _document.Save(FilePath);
        if (Connections.Count > 0 || File.Exists(UserFile))
        {
            new XDocument(new XElement("Project", new XElement("ProjectExtensions", new XElement("DudeConnections",
                Connections.Select(c => new XElement("Connection", new XAttribute("DataSource", c.DataSourceId), new XAttribute("Database", c.Database))))))).Save(UserFile);
        }
    }

    private void AddGroup(IEnumerable<XElement> items)
    {
        var list = items.ToList();
        if (list.Count > 0)
        {
            _document.Root!.Add(new XElement("ItemGroup", list));
        }
    }

    private static XElement Element(SqlReference reference)
    {
        var element = reference.Kind switch
        {
            SqlReferenceKind.Dacpac => new XElement("ArtifactReference", new XAttribute("Include", reference.Include)),
            SqlReferenceKind.Project => new XElement("ProjectReference", new XAttribute("Include", reference.Include), new XElement("Name", reference.Name)),
            _ => new XElement("PackageReference", new XAttribute("Include", reference.Include), new XAttribute("Version", reference.Version ?? string.Empty)),
        };
        element.Add(new XElement("SuppressMissingDependenciesErrors", reference.SuppressMissing ? "True" : "False"));
        foreach (var (name, value) in new[] { ("DatabaseSqlCmdVariable", reference.DatabaseVariable), ("DatabaseVariableLiteralValue", reference.DatabaseLiteral), ("ServerSqlCmdVariable", reference.ServerVariable) })
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                element.Add(new XElement(name, value));
            }
        }

        return element;
    }

    private static SqlReference Reference(SqlReferenceKind kind, string include, XElement item) => new(kind, include)
    {
        DatabaseVariable = Child(item, "DatabaseSqlCmdVariable"),
        DatabaseLiteral = Child(item, "DatabaseVariableLiteralValue"),
        ServerVariable = Child(item, "ServerSqlCmdVariable"),
        SuppressMissing = string.Equals(Child(item, "SuppressMissingDependenciesErrors"), "true", StringComparison.OrdinalIgnoreCase),
    };

    private static string? Child(XElement item, string name) => item.Element(name)?.Value is { Length: > 0 } value ? value : null;

    private string? Property(string name) => _document.Root!.Elements("PropertyGroup").Elements(name).LastOrDefault()?.Value is { Length: > 0 } value ? value.Trim() : null;

    private void SetProperty(string name, string? value)
    {
        var root = _document.Root!;
        var existing = root.Elements("PropertyGroup").Elements(name).LastOrDefault();
        if (value is null)
        {
            existing?.Remove();
        }
        else if (existing is not null)
        {
            existing.Value = value;
        }
        else
        {
            var group = root.Element("PropertyGroup");
            if (group is null)
            {
                group = new XElement("PropertyGroup");
                root.AddFirst(group);
            }

            group.Add(new XElement(name, value));
        }
    }

    private static IEnumerable<ProjectConnection> ReadConnections(string file)
    {
        if (!File.Exists(file))
        {
            yield break;
        }

        foreach (var element in XDocument.Load(file).Descendants("Connection"))
        {
            if (Guid.TryParse((string?)element.Attribute("DataSource"), out var id))
            {
                yield return new ProjectConnection(id, (string?)element.Attribute("Database") ?? string.Empty);
            }
        }
    }

    private static string Normalize(string path)
    {
        var normal = path.Replace('\\', '/');
        while (normal.StartsWith("./", StringComparison.Ordinal))
        {
            normal = normal[2..];
        }

        return normal;
    }
}
