using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Dude.Tools.SqlServer;

/// <summary>Reads the SQL projects (.sqlproj) a Visual Studio solution lists: the classic .sln text format and the XML .slnx.</summary>
public static partial class SqlSolution
{
    public const string Extension = ".sln";

    public const string XmlExtension = ".slnx";

    /// <summary>The file is a solution DUDE can read.</summary>
    public static bool Handles(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || path.EndsWith(XmlExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The full paths of the solution's SQL projects that exist, in the order it lists them.</summary>
    /// <exception cref="IOException">The solution cannot be read.</exception>
    /// <exception cref="System.Xml.XmlException">An .slnx file is not XML.</exception>
    public static IReadOnlyList<string> Projects(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var text = File.ReadAllText(path);
        var listed = path.EndsWith(XmlExtension, StringComparison.OrdinalIgnoreCase)
            ? XDocument.Parse(text).Descendants().Where(e => e.Name.LocalName == "Project").Select(e => (string?)e.Attribute("Path") ?? string.Empty)
            : ProjectLine().Matches(text).Select(m => m.Groups["path"].Value);
        return
        [
            .. listed
                .Where(p => p.EndsWith(SqlProject.Extension, StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.GetFullPath(Path.Combine(folder, p.Replace('\\', Path.DirectorySeparatorChar))))
                .Where(File.Exists)
                .Distinct(StringComparer.Ordinal),
        ];
    }

    [GeneratedRegex("""^Project\("[^"]*"\)\s*=\s*"[^"]*"\s*,\s*"(?<path>[^"]+)"\s*,""", RegexOptions.Multiline)]
    private static partial Regex ProjectLine();
}
