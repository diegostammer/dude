using System.Reflection;
using Microsoft.SqlServer.Dac;

namespace Dude.Tools.SqlServer;

/// <summary>A deployment or comparison option of DacFx: its name (as publish profiles and .scmp files spell it) and default.</summary>
public sealed record SqlOption(string Name, bool Default);

/// <summary>
/// The options of a publish, a deployment or a schema comparison: switches that differ from DacFx's defaults (by the
/// names publish profiles use, e.g. BlockOnPossibleDataLoss), the values of SQLCMD variables and the object types left out.
/// </summary>
public sealed class SqlDeployOptions
{
    /// <summary>Switches set by the user; the others keep DacFx's default.</summary>
    public Dictionary<string, bool> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>SQLCMD variable values.</summary>
    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Object types left out (DacFx's names: Tables, Views, StoredProcedures, Permissions…).</summary>
    public HashSet<string> ExcludedTypes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every switch DacFx offers, in name order, with its default.</summary>
    public static IReadOnlyList<SqlOption> Available()
    {
        var defaults = new DacDeployOptions();
        return [.. Switches().Select(p => new SqlOption(p.Name, (bool)p.GetValue(defaults)!)).OrderBy(o => o.Name, StringComparer.Ordinal)];
    }

    /// <summary>The object types that can be left out, in name order.</summary>
    public static IReadOnlyList<string> ObjectTypes() => [.. Enum.GetNames<ObjectType>().Order(StringComparer.Ordinal)];

    /// <summary>The value of a switch: the user's, or DacFx's default.</summary>
    public bool Get(string name) => Flags.TryGetValue(name, out var value) ? value : Available().First(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)).Default;

    /// <summary>Sets a switch (one equal to the default is forgotten, so saved files stay short).</summary>
    public void Set(string name, bool value)
    {
        if (Available().FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } option)
        {
            throw new ArgumentException($"DacFx has no option {name}.", nameof(name));
        }

        if (value == option.Default)
        {
            Flags.Remove(option.Name);
        }
        else
        {
            Flags[option.Name] = value;
        }
    }

    /// <summary>DacFx's options with these values applied.</summary>
    internal DacDeployOptions ToDac()
    {
        var options = new DacDeployOptions();
        Apply(options);
        return options;
    }

    /// <summary>Applies the switches, variables and left-out types to DacFx options.</summary>
    internal void Apply(DacDeployOptions options)
    {
        foreach (var property in Switches())
        {
            if (Flags.TryGetValue(property.Name, out var value))
            {
                property.SetValue(options, value);
            }
        }

        foreach (var (name, value) in Variables)
        {
            options.SqlCommandVariableValues[name] = value;
        }

        options.ExcludeObjectTypes = [.. ExcludedTypes.Select(t => Enum.Parse<ObjectType>(t, ignoreCase: true))];
    }

    /// <summary>Reads the switches and left-out types of DacFx options (those that differ from the defaults).</summary>
    internal static SqlDeployOptions From(DacDeployOptions options)
    {
        var result = new SqlDeployOptions();
        var defaults = new DacDeployOptions();
        foreach (var property in Switches())
        {
            var value = (bool)property.GetValue(options)!;
            if (value != (bool)property.GetValue(defaults)!)
            {
                result.Flags[property.Name] = value;
            }
        }

        foreach (var type in options.ExcludeObjectTypes ?? [])
        {
            result.ExcludedTypes.Add(type.ToString());
        }

        foreach (var (name, value) in options.SqlCommandVariableValues)
        {
            result.Variables[name] = value;
        }

        return result;
    }

    private static IEnumerable<PropertyInfo> Switches() =>
        typeof(DacDeployOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.PropertyType == typeof(bool) && p.CanWrite);
}
