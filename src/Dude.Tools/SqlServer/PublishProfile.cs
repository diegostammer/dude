using System.Globalization;
using System.Xml.Linq;

namespace Dude.Tools.SqlServer;

/// <summary>
/// A publish profile (.publish.xml): the target database and connection, the deployment switches and the SQLCMD
/// variable values. DUDE writes the connection without its password and remembers the data source it came from
/// (DudeDataSource), so the password stays in DUDE's vault. Properties it does not know are kept.
/// </summary>
public sealed class PublishProfile
{
    public const string Extension = ".publish.xml";

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/developer/msbuild/2003";

    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "TargetDatabaseName", "TargetConnectionString", "DudeDataSource", "DeployScriptFileName", "ProfileVersionNumber",
    };

    public string TargetDatabaseName { get; set; } = string.Empty;

    /// <summary>The connection string (without a password).</summary>
    public string? TargetConnectionString { get; set; }

    /// <summary>The DUDE data source the profile publishes to.</summary>
    public Guid? DataSourceId { get; set; }

    public SqlDeployOptions Options { get; } = new();

    /// <summary>Other properties of the file, kept as they are.</summary>
    public Dictionary<string, string> Other { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads a profile; switches are the properties whose value is True or False.</summary>
    public static PublishProfile Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var root = XDocument.Load(path).Root ?? throw new InvalidDataException($"{Path.GetFileName(path)} is empty.");
        var profile = new PublishProfile();
        foreach (var property in root.Elements().Where(e => e.Name.LocalName == "PropertyGroup").Elements())
        {
            var name = property.Name.LocalName;
            var value = property.Value.Trim();
            switch (name)
            {
                case "TargetDatabaseName":
                    profile.TargetDatabaseName = value;
                    break;
                case "TargetConnectionString":
                    profile.TargetConnectionString = value;
                    break;
                case "DudeDataSource":
                    profile.DataSourceId = Guid.TryParse(value, out var id) ? id : null;
                    break;
                default:
                    if (bool.TryParse(value, out var flag))
                    {
                        profile.Options.Flags[name] = flag;
                    }
                    else if (!Known.Contains(name))
                    {
                        profile.Other[name] = value;
                    }

                    break;
            }
        }

        foreach (var variable in root.Elements().Where(e => e.Name.LocalName == "ItemGroup").Elements().Where(e => e.Name.LocalName == "SqlCmdVariable"))
        {
            if ((string?)variable.Attribute("Include") is { } name)
            {
                profile.Options.Variables[name] = variable.Elements().FirstOrDefault(e => e.Name.LocalName == "Value")?.Value ?? string.Empty;
            }
        }

        return profile;
    }

    /// <summary>Writes the profile as an MSBuild file the SQL project tools read too.</summary>
    public void Save(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var properties = new XElement(Ns + "PropertyGroup",
            new XElement(Ns + "TargetDatabaseName", TargetDatabaseName),
            new XElement(Ns + "DeployScriptFileName", TargetDatabaseName + ".sql"));
        if (TargetConnectionString is { Length: > 0 } connection)
        {
            properties.Add(new XElement(Ns + "TargetConnectionString", connection));
        }

        if (DataSourceId is { } id)
        {
            properties.Add(new XElement(Ns + "DudeDataSource", id.ToString()));
        }

        foreach (var (name, value) in Options.Flags.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            properties.Add(new XElement(Ns + name, value ? "True" : "False"));
        }

        foreach (var (name, value) in Other.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            properties.Add(new XElement(Ns + name, value));
        }

        properties.Add(new XElement(Ns + "ProfileVersionNumber", 1.ToString(CultureInfo.InvariantCulture)));
        var root = new XElement(Ns + "Project", new XAttribute("ToolsVersion", "Current"), properties);
        if (Options.Variables.Count > 0)
        {
            root.Add(new XElement(Ns + "ItemGroup", Options.Variables.OrderBy(v => v.Key, StringComparer.Ordinal)
                .Select(v => new XElement(Ns + "SqlCmdVariable", new XAttribute("Include", v.Key), new XElement(Ns + "Value", v.Value)))));
        }

        new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(path);
    }
}
