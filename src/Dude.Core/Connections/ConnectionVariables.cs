using System.Text;
using Dude.Core.Platform;

namespace Dude.Core.Connections;

/// <summary>
/// Expands ${…} placeholders in connection fields, startup scripts and commands:
/// <c>${env:NAME}</c>, <c>${user.home}</c>, <c>${user.name}</c>, <c>${workspace}</c>, <c>${datasource.name}</c>,
/// <c>${host}</c>, <c>${port}</c>, <c>${database}</c>, <c>${user}</c>, plus any extra variables given (e.g. ${localPort}).
/// Unknown placeholders stay as written; <c>$${</c> produces a literal <c>${</c>.
/// </summary>
public sealed class ConnectionVariables
{
    private readonly IPlatform _platform;
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public ConnectionVariables(IPlatform platform, DataSource? source = null, string? workspace = null, IReadOnlyDictionary<string, string>? extra = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        _platform = platform;
        _values["user.home"] = platform.HomeDirectory;
        _values["user.name"] = platform.GetEnvironmentVariable("USER") ?? platform.GetEnvironmentVariable("USERNAME") ?? string.Empty;
        if (workspace is not null)
        {
            _values["workspace"] = workspace;
        }

        if (source is not null)
        {
            _values["datasource.name"] = source.Name;
            _values["host"] = source.Host;
            _values["port"] = source.Port?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            _values["database"] = source.Database ?? string.Empty;
            _values["user"] = source.User ?? string.Empty;
        }

        foreach (var (key, value) in extra ?? new Dictionary<string, string>())
        {
            _values[key] = value;
        }
    }

    public string this[string name]
    {
        set => _values[name] = value;
    }

    public string? Expand(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("${", StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '$' && i + 2 < text.Length && text[i + 1] == '$' && text[i + 2] == '{')
            {
                result.Append("${");
                i += 3;
                continue;
            }

            var end = text[i] == '$' && i + 1 < text.Length && text[i + 1] == '{' ? text.IndexOf('}', i + 2) : -1;
            if (end < 0)
            {
                result.Append(text[i++]);
                continue;
            }

            var name = text[(i + 2)..end];
            result.Append(Resolve(name) ?? text[i..(end + 1)]);
            i = end + 1;
        }

        return result.ToString();
    }

    private string? Resolve(string name)
    {
        if (name.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
        {
            return _platform.GetEnvironmentVariable(name[4..]) ?? string.Empty;
        }

        return _values.TryGetValue(name, out var value) ? value : null;
    }
}
