using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Dude.Core.Settings;

namespace Dude.App.Services;

/// <summary>Applies theme, accent colour and high-contrast variants to the running application.</summary>
public static class ThemeService
{
    /// <summary>High-contrast variants inherit from light/dark and override brushes in App.axaml.</summary>
    public static readonly ThemeVariant HighContrastLight = new("HighContrastLight", ThemeVariant.Light);
    public static readonly ThemeVariant HighContrastDark = new("HighContrastDark", ThemeVariant.Dark);

    public static ThemeVariant VariantFor(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => ThemeVariant.Light,
        ThemeMode.Dark => ThemeVariant.Dark,
        ThemeMode.HighContrastLight => HighContrastLight,
        ThemeMode.HighContrastDark => HighContrastDark,
        _ => ThemeVariant.Default,
    };

    public static void Apply(Application app, AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(appearance);
        app.RequestedThemeVariant = VariantFor(appearance.Theme);
        if (Color.TryParse(appearance.AccentColor, out var accent))
        {
            app.Resources["DudeAccentColor"] = accent;
            app.Resources["DudeAccentBrush"] = new SolidColorBrush(accent);
            var fluent = app.Styles.OfType<FluentTheme>().FirstOrDefault();
            if (fluent is not null)
            {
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
    }
}
