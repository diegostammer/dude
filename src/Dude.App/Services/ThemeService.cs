using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Dude.Core.Appearance;
using Dude.Core.Settings;

namespace Dude.App.Services;

/// <summary>Applies theme, accent colour, custom JSON themes and fonts to the running application.</summary>
public static class ThemeService
{
    /// <summary>High-contrast variants inherit from light/dark and override brushes in App.axaml.</summary>
    public static readonly ThemeVariant HighContrastLight = new("HighContrastLight", ThemeVariant.Light);
    public static readonly ThemeVariant HighContrastDark = new("HighContrastDark", ThemeVariant.Dark);

    /// <summary>Colour names a theme file may set, and the brush each one drives.</summary>
    public static readonly IReadOnlyDictionary<string, string> ThemeKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "DudeChromeBrush",
        ["surface"] = "DudeSurfaceBrush",
        ["text"] = "DudeTextBrush",
        ["mutedText"] = "DudeMutedTextBrush",
        ["border"] = "DudeBorderBrush",
        ["hover"] = "DudeHoverBrush",
        ["selected"] = "DudeSelectedBrush",
        ["field"] = "DudeFieldBrush",
        ["search"] = "DudeSearchBrush",
        ["overlay"] = "DudeOverlayBrush",
        ["accent"] = "DudeAccentBrush",
        ["keyword"] = "DudeSyntaxKeywordBrush",
        ["string"] = "DudeSyntaxStringBrush",
        ["number"] = "DudeSyntaxNumberBrush",
        ["comment"] = "DudeSyntaxCommentBrush",
        ["special"] = "DudeSyntaxSpecialBrush",
    };

    /// <summary>The colours of each syntax scheme: keyword, string, number, comment, special (names and variables).</summary>
    public static readonly IReadOnlyDictionary<SyntaxScheme, string[]> SyntaxColors = new Dictionary<SyntaxScheme, string[]>
    {
        [SyntaxScheme.Default] = ["#4F8FE8", "#5FA35F", "#C9853B", "#8A8A8A", "#B26ADB"],
        [SyntaxScheme.Vivid] = ["#1F6FEB", "#2DA44E", "#E36209", "#6E7781", "#A626A4"],
        [SyntaxScheme.Soft] = ["#7FA7D9", "#8DB48D", "#D4A373", "#A0A0A0", "#C29BD6"],
        [SyntaxScheme.Monochrome] = ["#7F7F7F", "#959595", "#959595", "#ABABAB", "#7F7F7F"],
    };

    /// <summary>The scheme's colours with the user's own colour of each element that has a valid one.</summary>
    public static string[] EffectiveSyntaxColors(AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        var colors = (string[])SyntaxColors.GetValueOrDefault(appearance.SyntaxScheme, SyntaxColors[SyntaxScheme.Default]).Clone();
        for (var i = 0; i < Math.Min(colors.Length, appearance.SyntaxColorOverrides.Count); i++)
        {
            if (Color.TryParse(appearance.SyntaxColorOverrides[i].Trim(), out _))
            {
                colors[i] = appearance.SyntaxColorOverrides[i].Trim();
            }
        }

        return colors;
    }

    /// <summary>The resource names of the syntax colours, in the order of <see cref="SyntaxColors"/>.</summary>
    public static readonly string[] SyntaxKeys = ["DudeSyntaxKeywordBrush", "DudeSyntaxStringBrush", "DudeSyntaxNumberBrush", "DudeSyntaxCommentBrush", "DudeSyntaxSpecialBrush"];

    /// <summary>The syntax colours in use, in the order of <see cref="SyntaxKeys"/> (what SQL editors paint with).</summary>
    public static IBrush[] SyntaxBrushes { get; } = [.. SyntaxColors[SyntaxScheme.Default].Select(c => new SolidColorBrush(Color.Parse(c)))];

    private static readonly List<object> AppliedThemeKeys = [];

    public static ThemeVariant VariantFor(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => ThemeVariant.Light,
        ThemeMode.Dark => ThemeVariant.Dark,
        ThemeMode.HighContrastLight => HighContrastLight,
        ThemeMode.HighContrastDark => HighContrastDark,
        _ => ThemeVariant.Default,
    };

    /// <summary>A theme file to start from, with DUDE's own colours for the chosen base.</summary>
    public static ColorTheme StarterTheme(string name, ThemeMode mode)
    {
        var dark = mode is ThemeMode.Dark or ThemeMode.HighContrastDark;
        return new ColorTheme
        {
            Name = name,
            Base = dark ? "dark" : "light",
            Colors = dark
                ? new() { ["chrome"] = "#26282B", ["surface"] = "#1D1F21", ["text"] = "#DCDFE4", ["mutedText"] = "#969AA3", ["border"] = "#36393E", ["hover"] = "#33363B", ["selected"] = "#4B3427", ["field"] = "#1D1F21", ["search"] = "#303236", ["overlay"] = "#99000000", ["accent"] = "#E8743B" }
                : new() { ["chrome"] = "#F2F3F5", ["surface"] = "#FFFFFF", ["text"] = "#1F2125", ["mutedText"] = "#6B7080", ["border"] = "#E1E3E8", ["hover"] = "#E4E6EB", ["selected"] = "#FBE2D4", ["field"] = "#FFFFFF", ["search"] = "#E7E9ED", ["overlay"] = "#55000000", ["accent"] = "#E8743B" },
        };
    }

    /// <summary>
    /// Applies the appearance settings. Returns an error message when the custom theme could not be
    /// loaded (the built-in theme is used instead), otherwise null.
    /// </summary>
    public static string? Apply(Application app, AppearanceSettings appearance, AccessibilitySettings? accessibility = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(appearance);
        app.RequestedThemeVariant = VariantFor(appearance.Theme);
        foreach (var key in AppliedThemeKeys)
        {
            app.Resources.Remove(key);
        }

        AppliedThemeKeys.Clear();
        var colors = EffectiveSyntaxColors(appearance);
        for (var i = 0; i < SyntaxKeys.Length; i++)
        {
            app.Resources[SyntaxKeys[i]] = new SolidColorBrush(Color.Parse(colors[i]));
        }

        var accentText = appearance.AccentColor;
        string? error = null;
        if (appearance.CustomThemeFile is { } file)
        {
            try
            {
                var theme = ThemeLibrary.Load(file);
                app.RequestedThemeVariant = theme.Base == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                foreach (var (name, value) in theme.Colors)
                {
                    if (string.Equals(name, "accent", StringComparison.OrdinalIgnoreCase))
                    {
                        accentText = value;
                        continue;
                    }

                    var color = Color.Parse(value);
                    var key = ThemeKeys.TryGetValue(name, out var mapped) ? mapped : name;
                    app.Resources[key] = key.EndsWith("Brush", StringComparison.Ordinal) ? new SolidColorBrush(color) : color;
                    AppliedThemeKeys.Add(key);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                error = ex.Message;
            }
        }

        ApplyAccent(app, accentText);
        app.Resources["DudeEditorFontFamily"] = new FontFamily(appearance.EditorFontFamily);
        app.Resources["DudeEditorFontSize"] = appearance.EditorFontSize;
        app.Resources["DudeGridFontFamily"] = new FontFamily(WithFallbacks(appearance.GridFontFamily, appearance));
        app.Resources["DudeGridFontSize"] = appearance.GridFontSize;
        for (var i = 0; i < SyntaxKeys.Length; i++)
        {
            SyntaxBrushes[i] = (IBrush)app.Resources[SyntaxKeys[i]]!; // the scheme's, or the custom theme's
        }

        app.Resources["DudeShellFontFamily"] = new FontFamily(appearance.ShellFontFamily);
        app.Resources["DudeShellFontSize"] = appearance.ShellFontSize;
        app.Resources["DudeFocusThickness"] = accessibility?.AlwaysShowFocus == true ? new Thickness(2) : new Thickness(0);
        return error;
    }

    /// <summary>"Inter" plus the fallback fonts used for scripts the main font lacks (CJK, Arabic, emoji).</summary>
    public static string WithFallbacks(string family, AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        // "Inter" is bundled with DUDE: refer to the embedded copy so it is used even when not installed.
        var main = string.Equals(family.Trim(), "Inter", StringComparison.OrdinalIgnoreCase) ? "fonts:Inter#Inter" : family;
        return string.IsNullOrWhiteSpace(appearance.FallbackFontFamilies) ? main : $"{main}, {appearance.FallbackFontFamilies}";
    }

    private static void ApplyAccent(Application app, string accentText)
    {
        if (!Color.TryParse(accentText, out var accent))
        {
            return;
        }

        app.Resources["DudeAccentColor"] = accent;
        app.Resources["DudeAccentBrush"] = new SolidColorBrush(accent);
        var fluent = app.Styles.OfType<FluentTheme>().First();

        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            if (!fluent.Palettes.TryGetValue(variant, out var palette))
            {
                palette = new ColorPaletteResources();
                fluent.Palettes[variant] = palette;
            }

            palette.Accent = accent;
        }
    }
}
