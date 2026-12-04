using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dude.Core.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON, atomically. Settings come in three layers, each
/// overriding the one before:
/// <list type="number">
/// <item>built-in defaults, then the administrator's <c>defaults.json</c> (optional);</item>
/// <item>the user's <c>settings.json</c>;</item>
/// <item>the administrator's <c>policy.json</c> (optional): values the user cannot change.</item>
/// </list>
/// The user file only stores what differs from the defaults, so a later change to the administrator's
/// defaults still reaches users who never touched that value.
/// </summary>
public sealed class SettingsStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = false };
    private static readonly JsonDocumentOptions DocumentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string _file;
    private readonly string? _defaultsFile;
    private readonly string? _policyFile;
    private JsonObject _baseline = Baseline(null);
    private JsonObject? _policy;

    public SettingsStore(string file, string? defaultsFile = null, string? policyFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        _file = file;
        _defaultsFile = defaultsFile;
        _policyFile = policyFile;
    }

    public AppSettings Current { get; private set; } = new();

    /// <summary>Setting paths (such as <c>appearance.theme</c>) fixed by the administrator's policy.</summary>
    public IReadOnlySet<string> LockedPaths { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The administrator's restrictions (forbidden actions, export folders) from <c>policy.json</c>.</summary>
    public AdminPolicy Policy { get; private set; } = AdminPolicy.None;

    /// <summary>Raised after <see cref="Save"/>, <see cref="Import"/> or <see cref="Reset"/>.</summary>
    public event EventHandler<AppSettings>? Changed;

    /// <summary>True when the administrator's policy fixes <paramref name="path"/> (or a parent of it).</summary>
    public bool IsLocked(string path) =>
        LockedPaths.Any(p => path == p || path.StartsWith(p + ".", StringComparison.Ordinal));

    /// <summary>
    /// Loads every layer. A missing file is skipped. A corrupt user file is renamed to
    /// <c>settings.json.corrupt</c> and defaults are used; an unreadable administrator file is ignored.
    /// The returned message explains what happened, or is null when all went well.
    /// </summary>
    public string? Load()
    {
        var messages = new List<string>();
        _baseline = Baseline(ReadLayer(_defaultsFile, messages));
        _policy = ReadLayer(_policyFile, messages);
        Policy = AdminPolicy.From(_policy, messages);
        _policy?.Remove("restrictions");
        _policy?.Remove("exportDirectories");
        LockedPaths = _policy is null ? new HashSet<string>(StringComparer.Ordinal) : LeafPaths(_policy, string.Empty).ToHashSet(StringComparer.Ordinal);

        JsonObject? user = null;
        if (File.Exists(_file))
        {
            try
            {
                user = ParseObject(File.ReadAllText(_file));
            }
            catch (JsonException ex)
            {
                File.Move(_file, _file + ".corrupt", overwrite: true);
                messages.Add($"Settings file was unreadable and has been reset (backup: {_file}.corrupt): {ex.Message}");
            }
        }

        Current = Compose(user);
        return messages.Count == 0 ? null : string.Join(Environment.NewLine, messages);
    }

    /// <summary>Saves the values that differ from the defaults; policy values are re-applied first.</summary>
    public void Save()
    {
        Current = Compose(ToNode(Current));
        WriteAtomically(_file, Diff(ToNode(Current), _baseline)?.ToJsonString(JsonOptions) ?? "{}");
        Changed?.Invoke(this, Current);
    }

    /// <summary>Writes every current setting to <paramref name="file"/> for backup or sharing.</summary>
    public void Export(string file) => WriteAtomically(file, Serialize(Current));

    /// <summary>Replaces the current settings with those in <paramref name="file"/> and saves them.</summary>
    public void Import(string file)
    {
        Current = Compose(ParseObject(File.ReadAllText(file)));
        Save();
    }

    /// <summary>Back to the defaults (the administrator's defaults and policy still apply).</summary>
    public void Reset()
    {
        Current = Compose(null);
        Save();
    }

    internal static string Serialize(AppSettings settings) => JsonSerializer.Serialize(settings, JsonOptions);

    internal static AppSettings Deserialize(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
            ?? throw new JsonException("Settings file is empty.");
        settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
        return settings;
    }

    internal static void WriteAtomically(string file, string content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(file)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, content);
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Recursively copies <paramref name="overlay"/> onto <paramref name="target"/>; objects merge, anything else replaces.</summary>
    internal static void Merge(JsonObject target, JsonObject overlay)
    {
        foreach (var (name, value) in overlay)
        {
            if (value is JsonObject child && target[name] is JsonObject existing)
            {
                Merge(existing, child);
            }
            else
            {
                target[name] = value?.DeepClone();
            }
        }
    }

    /// <summary>The parts of <paramref name="current"/> that differ from <paramref name="baseline"/>, or null when none do.</summary>
    internal static JsonObject? Diff(JsonObject current, JsonObject baseline)
    {
        var result = new JsonObject(NodeOptions);
        foreach (var (name, value) in current)
        {
            var before = baseline[name];
            if (value is JsonObject child && before is JsonObject beforeChild)
            {
                if (Diff(child, beforeChild) is { } nested)
                {
                    result[name] = nested;
                }
            }
            else if (!JsonNode.DeepEquals(value, before))
            {
                result[name] = value?.DeepClone();
            }
        }

        return result.Count == 0 ? null : result;
    }

    private static IEnumerable<string> LeafPaths(JsonObject node, string prefix)
    {
        foreach (var (name, value) in node)
        {
            var path = prefix.Length == 0 ? name : prefix + "." + name;
            if (value is JsonObject child)
            {
                foreach (var nested in LeafPaths(child, path))
                {
                    yield return nested;
                }
            }
            else
            {
                yield return path;
            }
        }
    }

    private AppSettings Compose(JsonObject? user)
    {
        var node = (JsonObject)_baseline.DeepClone();
        if (user is not null)
        {
            Merge(node, user);
        }

        if (_policy is not null)
        {
            Merge(node, _policy);
        }

        return Deserialize(node.ToJsonString(JsonOptions));
    }

    private static JsonObject Baseline(JsonObject? adminDefaults)
    {
        var node = ToNode(new AppSettings());
        if (adminDefaults is not null)
        {
            Merge(node, adminDefaults);
        }

        return node;
    }

    private static JsonObject ToNode(AppSettings settings) => ParseObject(Serialize(settings));

    private static JsonObject ParseObject(string json) =>
        JsonNode.Parse(json, NodeOptions, DocumentOptions) as JsonObject ?? throw new JsonException("Settings must be a JSON object.");

    private static JsonObject? ReadLayer(string? file, List<string> messages)
    {
        if (file is null || !File.Exists(file))
        {
            return null;
        }

        try
        {
            return ParseObject(File.ReadAllText(file));
        }
        catch (JsonException ex)
        {
            messages.Add($"Administrator settings file {file} was ignored: {ex.Message}");
            return null;
        }
    }
}
