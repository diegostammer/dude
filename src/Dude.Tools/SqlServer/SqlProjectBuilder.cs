using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Dude.Tools.SqlServer;

/// <summary>A problem found building a project: where (file relative to the project, line, column), its code and text.</summary>
public sealed record SqlProblem(string File, int Line, int Column, string Code, string Message, bool IsError)
{
    public override string ToString() => $"{File}({Line},{Column}): {(IsError ? "error" : "warning")} {Code}: {Message}";
}

/// <summary>What a build produced: the dacpac (null when it failed) and the problems found.</summary>
public sealed record SqlBuildResult(string? Dacpac, IReadOnlyList<SqlProblem> Problems)
{
    public bool Succeeded => Dacpac is not null;
}

/// <summary>
/// Builds a SQL project into a .dacpac with DacFx, as the Microsoft.Build.Sql SDK does: every .sql file is parsed for
/// the target platform (syntax errors keep a file out), added to the model with its references (dacpacs, other projects
/// built first, system databases), validated (unresolved references and other model errors point at their file and
/// line), and packaged with the SQLCMD variables and the pre- and post-deployment scripts (":r" includes inlined).
/// </summary>
public static partial class SqlProjectBuilder
{
    [GeneratedRegex(@"\[[^\]]*\](?:\.\[[^\]]*\])*", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectName();

    [GeneratedRegex(@"^\s*:r\s+(?:""([^""]+)""|(\S+))\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Include();

    /// <summary>Builds the project (and the projects it references) into its <see cref="SqlProject.DacpacPath"/>.</summary>
    public static Task<SqlBuildResult> BuildAsync(SqlProject project, DacFxLibrary library, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(library);
        return BuildAsync(project, library, new HashSet<string>(StringComparer.OrdinalIgnoreCase), cancellationToken);
    }

    private static async Task<SqlBuildResult> BuildAsync(SqlProject project, DacFxLibrary library, HashSet<string> building, CancellationToken cancellationToken)
    {
        if (!building.Add(project.FilePath))
        {
            return new SqlBuildResult(null, [new SqlProblem(Path.GetFileName(project.FilePath), 0, 0, "DUDE001", "The project references itself through its project references.", true)]);
        }

        var problems = new List<SqlProblem>();
        var references = new List<(string Path, SqlReference Reference)>();
        foreach (var reference in project.References)
        {
            var where = Path.GetFileName(project.FilePath);
            switch (reference.Kind)
            {
                case SqlReferenceKind.Project:
                    var path = project.PathOf(reference.Include);
                    if (!File.Exists(path))
                    {
                        problems.Add(new SqlProblem(where, 0, 0, "DUDE002", $"The referenced project {reference.Include} was not found.", true));
                        continue;
                    }

                    var built = await BuildAsync(SqlProject.Load(path), library, building, cancellationToken).ConfigureAwait(false);
                    if (!built.Succeeded)
                    {
                        problems.Add(new SqlProblem(where, 0, 0, "DUDE003", $"The referenced project {reference.Name} did not build.", true));
                        continue;
                    }

                    references.Add((built.Dacpac!, reference));
                    break;
                case SqlReferenceKind.SystemDatabase:
                    if (SqlPlatform.FindSystemPackage(reference.Include, reference.Version) is not { } package)
                    {
                        problems.Add(new SqlProblem(where, 0, 0, "DUDE004", $"DUDE does not know {reference.Include} {reference.Version}; pick the system database again in the project's references.", true));
                        continue;
                    }

                    references.Add((await library.SystemDacpacAsync(package, cancellationToken).ConfigureAwait(false), reference));
                    break;
                default:
                    var dacpac = project.PathOf(reference.Include);
                    if (!File.Exists(dacpac))
                    {
                        problems.Add(new SqlProblem(where, 0, 0, "DUDE005", $"The referenced dacpac {reference.Include} was not found.", true));
                        continue;
                    }

                    references.Add((dacpac, reference));
                    break;
            }
        }

        var sources = new List<(string File, string Text)>();
        foreach (var file in project.SqlFiles())
        {
            var text = await File.ReadAllTextAsync(project.PathOf(file), cancellationToken).ConfigureAwait(false);
            var errors = Parse(text, project.Platform);
            problems.AddRange(errors.Select(e => new SqlProblem(file, e.Line, e.Column, "SQL" + e.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Message, true)));
            if (errors.Count == 0)
            {
                sources.Add((file, text));
            }
        }

        var scripts = new Dictionary<string, string>();
        foreach (var (part, file) in new[] { ("predeploy.sql", project.PreDeploy), ("postdeploy.sql", project.PostDeploy) })
        {
            if (file is not null)
            {
                if (File.Exists(project.PathOf(file)))
                {
                    scripts[part] = Expand(project, file, problems, 0);
                }
                else
                {
                    problems.Add(new SqlProblem(file, 0, 0, "DUDE006", "The deployment script was not found.", true));
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dacpacPath = await Task.Run(() => Package(project, sources, references, scripts, problems), cancellationToken).ConfigureAwait(false);
        building.Remove(project.FilePath);
        return new SqlBuildResult(dacpacPath, problems);
    }

    /// <summary>The syntax errors of a script for a platform's parser.</summary>
    public static IList<ParseError> Parse(string script, SqlPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(platform);
        using var reader = new StringReader(script);
        Parser(platform).Parse(reader, out var errors);
        return errors;
    }

    private static readonly Dictionary<string, Func<TSqlParser>> Parsers = new()
    {
        ["Sql130"] = () => new TSql130Parser(true),
        ["Sql140"] = () => new TSql140Parser(true),
        ["Sql150"] = () => new TSql150Parser(true),
        ["Sql160"] = () => new TSql160Parser(true),
        ["SqlAzureV12"] = () => new TSql160Parser(true),
        ["SqlServerless"] = () => new TSql160Parser(true),
        ["SqlDwUnified"] = () => new TSqlFabricDWParser(true),
    };

    /// <summary>The ScriptDom parser of a platform (SQL Server 2025's for the others).</summary>
    public static TSqlParser Parser(SqlPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        return Parsers.TryGetValue(platform.Provider, out var make) ? make() : new TSql170Parser(true);
    }

    /// <summary>A deployment script with its ":r file" lines replaced by the files' text (relative to the including file, nested up to 10 deep).</summary>
    private static string Expand(SqlProject project, string file, List<SqlProblem> problems, int depth)
    {
        var folder = Path.GetDirectoryName(project.PathOf(file))!;
        return Include().Replace(File.ReadAllText(project.PathOf(file)), match =>
        {
            var included = Path.GetFullPath(Path.Combine(folder, (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Replace('\\', '/')));
            if (depth >= 10 || !File.Exists(included))
            {
                problems.Add(new SqlProblem(file, 0, 0, "DUDE007", depth >= 10 ? "Includes are nested too deeply." : $"The included script {match.Value.Trim()} was not found.", true));
                return match.Value;
            }

            return Expand(project, project.Relative(included), problems, depth + 1);
        });
    }

    /// <summary>Builds the model, validates it and writes the dacpac; returns its path, or null when there are errors.</summary>
    private static string? Package(SqlProject project, List<(string File, string Text)> sources, List<(string Path, SqlReference Reference)> references,
        Dictionary<string, string> scripts, List<SqlProblem> problems)
    {
        using var model = new TSqlModel(Enum.Parse<SqlServerVersion>(project.Platform.ModelVersion), new TSqlModelOptions());
        foreach (var (path, reference) in references)
        {
            model.AddReference(new TSqlModelReference(path, Blank(reference.ServerVariable), Blank(reference.DatabaseVariable), Blank(reference.DatabaseLiteral), reference.SuppressMissing));
        }

        foreach (var (file, text) in sources)
        {
            try
            {
                model.AddOrUpdateObjects(text, file, new TSqlObjectOptions());
            }
            catch (DacModelException e)
            {
                problems.Add(new SqlProblem(file, 0, 0, "SQL70001", string.Join(" ", e.Messages.Select(m => m.Message).Prepend(e.Message.Trim())), true));
            }
        }

        var located = model.GetObjects(DacQueryScopes.UserDefined)
            .SelectMany(o => new[] { o.GetSourceInformation() }.OfType<SourceInformation>().Select(s => (Name: o.Name.ToString(), Source: (s.SourceName, s.StartLine, s.StartColumn))))
            .GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Source, StringComparer.OrdinalIgnoreCase);
        foreach (var message in model.Validate())
        {
            var (file, line, column) = Locate(message.Message, located, (Path.GetFileName(project.FilePath), 0, 0));
            problems.Add(new SqlProblem(file, line, column, message.Prefix + message.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), message.Message, message.MessageType == DacMessageType.Error));
        }

        if (problems.Any(p => p.IsError))
        {
            return null;
        }

        var dacpac = project.DacpacPath;
        Directory.CreateDirectory(Path.GetDirectoryName(dacpac)!);
        DacPackageExtensions.BuildPackage(dacpac, model, new PackageMetadata { Name = project.Name, Version = "1.0.0.0" });
        Finish(dacpac, project.Variables.Select(v => v.Name).Union(references.SelectMany(r => new[] { r.Reference.DatabaseVariable, r.Reference.ServerVariable }).OfType<string>().Where(v => v.Length > 0)
            .Select(v => v.Trim('$', '(', ')')), StringComparer.OrdinalIgnoreCase).ToList(), scripts);
        return dacpac;
    }

    /// <summary>
    /// Where a model message points: the first object it names ("[dbo].[v].[c]", or its parent "[dbo].[v]") that comes
    /// from a file; <paramref name="fallback"/> when it names none.
    /// </summary>
    internal static (string File, int Line, int Column) Locate(string message, IReadOnlyDictionary<string, (string File, int Line, int Column)> located, (string File, int Line, int Column) fallback)
    {
        foreach (Match match in ObjectName().Matches(message))
        {
            var name = match.Value;
            while (true)
            {
                if (located.TryGetValue(name, out var source))
                {
                    return source;
                }

                var dot = name.LastIndexOf(".[", StringComparison.Ordinal);
                if (dot <= 0)
                {
                    break;
                }

                name = name[..dot];
            }
        }

        return fallback;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// Adds what DacFx's public build API leaves out: the SQLCMD variables (in the model header) and the deployment
    /// scripts (package parts), keeping the model checksum the package carries right.
    /// </summary>
    internal static void Finish(string dacpac, IReadOnlyList<string> variables, IReadOnlyDictionary<string, string> scripts)
    {
        using var zip = ZipFile.Open(dacpac, ZipArchiveMode.Update);
        if (variables.Count > 0)
        {
            var entry = zip.GetEntry("model.xml")!;
            XDocument model;
            using (var stream = entry.Open())
            {
                model = XDocument.Load(stream);
            }

            var ns = model.Root!.Name.Namespace;
            var header = model.Root.Element(ns + "Header");
            if (header is null)
            {
                header = new XElement(ns + "Header");
                model.Root.AddFirst(header);
            }

            header.Add(new XElement(ns + "CustomData", new XAttribute("Category", "SqlCmdVariables"), new XAttribute("Type", "SqlCmdVariable"),
                variables.Select(v => new XElement(ns + "Metadata", new XAttribute("Name", v), new XAttribute("Value", string.Empty)))));
            entry.Delete();
            var bytes = Encoding.UTF8.GetBytes(model.Declaration + model.ToString(SaveOptions.DisableFormatting));
            using (var stream = zip.CreateEntry("model.xml").Open())
            {
                stream.Write(bytes);
            }

            var originEntry = zip.GetEntry("Origin.xml")!;
            XDocument origin;
            using (var stream = originEntry.Open())
            {
                origin = XDocument.Load(stream);
            }

            foreach (var checksum in origin.Descendants().Where(e => e.Name.LocalName == "Checksum" && (string?)e.Attribute("Uri") == "/model.xml"))
            {
                checksum.Value = Convert.ToHexString(SHA256.HashData(bytes));
            }

            originEntry.Delete();
            using var originStream = zip.CreateEntry("Origin.xml").Open();
            origin.Save(originStream);
        }

        if (scripts.Count > 0)
        {
            var typesEntry = zip.GetEntry("[Content_Types].xml")!;
            XDocument types;
            using (var stream = typesEntry.Open())
            {
                types = XDocument.Load(stream);
            }

            var ns = types.Root!.Name.Namespace;
            if (!types.Root.Elements(ns + "Default").Any(e => string.Equals((string?)e.Attribute("Extension"), "sql", StringComparison.OrdinalIgnoreCase)))
            {
                types.Root.Add(new XElement(ns + "Default", new XAttribute("Extension", "sql"), new XAttribute("ContentType", "text/plain")));
            }

            typesEntry.Delete();
            using (var stream = zip.CreateEntry("[Content_Types].xml").Open())
            {
                types.Save(stream);
            }

            foreach (var (part, text) in scripts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(part).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }
    }
}
