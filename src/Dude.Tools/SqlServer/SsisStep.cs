using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dude.Tools.SqlServer;

/// <summary>Where the package an Integration Services job step runs is stored.</summary>
public enum SsisPackageSource
{
    /// <summary>Deployed to the SSIS catalog (SSISDB): /ISSERVER.</summary>
    Catalog,

    /// <summary>Stored in msdb of a SQL Server: /SQL.</summary>
    SqlServer,

    /// <summary>A .dtsx file on the server's file system: /FILE.</summary>
    FileSystem,
}

/// <summary>A package an Integration Services job step runs, with the options dtexec takes for it.</summary>
public sealed record SsisPackage
{
    public SsisPackageSource Source { get; init; }

    /// <summary>The server of the catalog or of msdb (not used for a file).</summary>
    public string Server { get; init; } = string.Empty;

    /// <summary>\SSISDB\folder\project\package.dtsx, the msdb package path, or the file.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>The catalog environment reference the execution uses (catalog packages only).</summary>
    public int? Environment { get; init; }

    /// <summary>Parameter values (catalog packages only), name as dtexec takes it ($Project::name, $Package::name, name).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Parameters { get; init; } = [];

    /// <summary>Runs the 32-bit runtime.</summary>
    public bool X86 { get; init; }
}

/// <summary>
/// The command line of an Integration Services job step (the dtexec options the Agent's SSIS subsystem takes), built
/// from a package and read back from a step.
/// </summary>
public static partial class SsisStep
{
    public const string Subsystem = "SSIS";

    /// <summary>The Analysis Services subsystems: an XMLA command and an MDX query.</summary>
    public static bool IsAnalysis(string subsystem) => subsystem is "ANALYSISCOMMAND" or "ANALYSISQUERY";

    private static string Quoted(string value) => "\"\\\"" + value + "\\\"\"";

    /// <summary>The step command for a package.</summary>
    public static string Command(SsisPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var text = new StringBuilder();
        text.Append(package.Source switch
        {
            SsisPackageSource.Catalog => "/ISSERVER ",
            SsisPackageSource.SqlServer => "/SQL ",
            _ => "/FILE ",
        }).Append(Quoted(package.Path));
        if (package.Source != SsisPackageSource.FileSystem)
        {
            text.Append(" /SERVER ").Append(Quoted(package.Server));
        }

        if (package.X86)
        {
            text.Append(" /X86");
        }

        if (package.Source == SsisPackageSource.Catalog)
        {
            if (package.Environment is { } environment)
            {
                text.Append(CultureInfo.InvariantCulture, $" /ENVREFERENCE {environment}");
            }

            foreach (var (name, value) in package.Parameters)
            {
                text.Append(" /Par ").Append(Quoted(name)).Append(';').Append(Quoted(value));
            }

            text.Append(" /CALLERINFO SQLAGENT");
        }
        else
        {
            text.Append(" /CHECKPOINTING OFF");
        }

        return text.Append(" /REPORTING E").ToString();
    }

    /// <summary>The package a step command runs (a catalog package with nothing set when the command is not one).</summary>
    public static SsisPackage Parse(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var source = Option().Match(command);
        string Value(string name) => Regex.Match(command, "/" + name + @"\s+""\\""(.*?)\\""""", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : string.Empty;
        var kind = source.Success ? source.Groups[1].Value.ToUpperInvariant() switch
        {
            "SQL" => SsisPackageSource.SqlServer,
            "FILE" => SsisPackageSource.FileSystem,
            _ => SsisPackageSource.Catalog,
        } : SsisPackageSource.Catalog;
        var environment = Environment().Match(command);
        return new SsisPackage
        {
            Source = kind,
            Path = source.Success ? source.Groups[2].Value : string.Empty,
            Server = Value("SERVER"),
            Environment = environment.Success ? int.Parse(environment.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            Parameters = [.. Parameter().Matches(command).Select(m => KeyValuePair.Create(m.Groups[1].Value, m.Groups[2].Value))],
            X86 = X86().IsMatch(command),
        };
    }

    /// <summary>Parameters as the step form edits them: one "name=value" a line.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParameterLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('=', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Length > 0)
            .Select(p => KeyValuePair.Create(p[0].Trim(), p[1].Trim()))];
    }

    [GeneratedRegex(@"/(ISSERVER|SQL|FILE)\s+""\\""(.*?)\\""""", RegexOptions.IgnoreCase)]
    private static partial Regex Option();

    [GeneratedRegex(@"/ENVREFERENCE\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Environment();

    [GeneratedRegex(@"/Par\s+""\\""(.*?)\\"""";""\\""(.*?)\\""""", RegexOptions.IgnoreCase)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"(^|\s)/X86(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex X86();
}
