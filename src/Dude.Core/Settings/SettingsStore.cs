using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dude.Core.Settings;

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON, atomically.</summary>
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

    private readonly string _file;

    public SettingsStore(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        _file = file;
    }

    public AppSettings Current { get; private set; } = new();

    /// <summary>Raised after <see cref="Save"/>, <see cref="Import"/> or <see cref="Reset"/>.</summary>
    public event EventHandler<AppSettings>? Changed;

    /// <summary>
    /// Loads the file. A missing file gives defaults. A corrupt file is renamed to
    /// <c>settings.json.corrupt</c> and defaults are used; the returned message explains what happened.
    /// </summary>
    public string? Load()
    {
        if (!File.Exists(_file))
        {
            Current = new AppSettings();
            return null;
        }

        try
        {
            Current = Deserialize(File.ReadAllText(_file));
            return null;
        }
        catch (JsonException ex)
        {
            File.Move(_file, _file + ".corrupt", overwrite: true);
            Current = new AppSettings();
            return $"Settings file was unreadable and has been reset (backup: {_file}.corrupt): {ex.Message}";
        }
    }

    public void Save()
    {
        WriteAtomically(_file, Serialize(Current));
        Changed?.Invoke(this, Current);
    }

    /// <summary>Writes the current settings to <paramref name="file"/> for backup or sharing.</summary>
    public void Export(string file) => WriteAtomically(file, Serialize(Current));

    /// <summary>Replaces the current settings with those in <paramref name="file"/> and saves them.</summary>
    public void Import(string file)
    {
        Current = Deserialize(File.ReadAllText(file));
        Save();
    }

    public void Reset()
    {
        Current = new AppSettings();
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
}
