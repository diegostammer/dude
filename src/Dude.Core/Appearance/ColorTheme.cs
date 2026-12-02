using System.Globalization;
using System.Text.Json;
using Dude.Core.Settings;

namespace Dude.Core.Appearance;

/// <summary>
/// A colour theme stored as JSON: a base variant ("light" or "dark") plus colour overrides keyed by
/// resource name (for example <c>Dude.Background</c>). Themes can be shared as plain files.
/// </summary>
public sealed class ColorTheme
{
    public string Name { get; set; } = string.Empty;

    /// <summary>"light" or "dark".</summary>
    public string Base { get; set; } = "dark";

    public string? Author { get; set; }

    /// <summary>Resource name → colour as #RRGGBB or #AARRGGBB.</summary>
    public Dictionary<string, string> Colors { get; set; } = [];

    /// <summary>Problems that stop the theme from being applied; empty when it is valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("The theme has no name.");
        }

        if (Base is not ("light" or "dark"))
        {
            errors.Add($"Base must be \"light\" or \"dark\", not \"{Base}\".");
        }

        errors.AddRange(Colors.Where(c => !IsColor(c.Value)).Select(c => $"{c.Key}: \"{c.Value}\" is not a #RRGGBB or #AARRGGBB colour."));
        return errors;
    }

    public static bool IsColor(string value) =>
        value is { Length: 7 or 9 } && value[0] == '#' && value.AsSpan(1).ContainsAnyExcept(HexDigits) is false;

    /// <summary>Parses #RRGGBB / #AARRGGBB into ARGB components.</summary>
    public static (byte A, byte R, byte G, byte B) ParseColor(string value)
    {
        if (!IsColor(value))
        {
            throw new FormatException($"\"{value}\" is not a colour.");
        }

        var hex = value[1..];
        var argb = uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (hex.Length == 6)
        {
            argb |= 0xFF000000;
        }

        return ((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");
}

/// <summary>The user's theme folder: list, load, save, duplicate, rename, import and delete themes.</summary>
public sealed class ThemeLibrary(string directory)
{
    public const string Extension = ".dude-theme.json";

    // Hand-written and shared theme files may use any property casing.
    private static readonly JsonSerializerOptions ReadOptions = new(SettingsStore.JsonOptions) { PropertyNameCaseInsensitive = true };

    public string Directory => directory;

    /// <summary>Every readable theme in the folder, by name.</summary>
    public IReadOnlyList<(string File, ColorTheme Theme)> List()
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return [];
        }

        var themes = new List<(string, ColorTheme)>();
        foreach (var file in System.IO.Directory.GetFiles(directory, "*" + Extension).Order(StringComparer.Ordinal))
        {
            if (TryLoad(file, out var theme))
            {
                themes.Add((file, theme));
            }
        }

        return [.. themes.OrderBy(t => t.Item2.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public static ColorTheme Load(string file)
    {
        var theme = JsonSerializer.Deserialize<ColorTheme>(File.ReadAllText(file), ReadOptions)
            ?? throw new JsonException("The theme file is empty.");
        var errors = theme.Validate();
        if (errors.Count > 0)
        {
            throw new JsonException(string.Join(" ", errors));
        }

        return theme;
    }

    public static bool TryLoad(string file, out ColorTheme theme)
    {
        try
        {
            theme = Load(file);
            return true;
        }
        catch (JsonException)
        {
            theme = new ColorTheme();
            return false;
        }
    }

    /// <summary>Saves <paramref name="theme"/> under a file name derived from its name; returns the path.</summary>
    public string Save(ColorTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var errors = theme.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors), nameof(theme));
        }

        var file = PathFor(theme.Name);
        SettingsStore.WriteAtomically(file, JsonSerializer.Serialize(theme, SettingsStore.JsonOptions));
        return file;
    }

    /// <summary>Copies a shared theme file into the library; returns the new path.</summary>
    public string Import(string file) => Save(Load(file));

    public string Duplicate(string file, string newName)
    {
        var theme = Load(file);
        theme.Name = newName;
        return Save(theme);
    }

    public string Rename(string file, string newName)
    {
        var copy = Duplicate(file, newName);
        if (copy != file)
        {
            File.Delete(file);
        }

        return copy;
    }

    public static void Delete(string file) => File.Delete(file);

    public string PathFor(string name)
    {
        var safe = new string([.. name.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '-')]);
        return Path.Combine(directory, safe + Extension);
    }
}
