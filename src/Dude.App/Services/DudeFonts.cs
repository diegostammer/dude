using Avalonia;
using Avalonia.Media;

namespace Dude.App.Services;

/// <summary>
/// Fonts DUDE ships: Inter for the interface, plus Noto Sans for scripts that many systems lack fonts for
/// (Devanagari, Bengali, Tamil, Telugu, Arabic, Georgian, Armenian). They are used, per character, when
/// the chosen fonts have no glyph. CJK and emoji come from the operating system's fonts.
/// </summary>
public static class DudeFonts
{
    private const string Folder = "avares://Dude.App/Assets/Fonts";

    public static readonly IReadOnlyList<string> BundledFamilies =
    [
        "Noto Sans Devanagari", "Noto Sans Bengali", "Noto Sans Tamil", "Noto Sans Telugu",
        "Noto Sans Arabic", "Noto Sans Georgian", "Noto Sans Armenian",
    ];

    /// <summary>The per-character fallbacks: bundled Noto fonts, then common system CJK and emoji fonts.</summary>
    public static FontManagerOptions Options() => new()
    {
        FontFallbacks =
        [
            .. BundledFamilies.Select(f => new FontFallback { FontFamily = new FontFamily($"{Folder}#{f}") }),
            .. new[]
            {
                "Microsoft YaHei", "Microsoft JhengHei", "Yu Gothic UI", "Malgun Gothic", "PingFang SC", "Hiragino Sans",
                "Apple SD Gothic Neo", "Noto Sans CJK SC", "Noto Sans CJK JP", "Noto Sans CJK KR", "Noto Sans CJK TC",
                "Segoe UI Emoji", "Apple Color Emoji", "Noto Color Emoji",
            }.Select(f => new FontFallback { FontFamily = new FontFamily(f) }),
        ],
    };

    /// <summary>Inter plus the fallbacks; used by the desktop host and the UI tests alike.</summary>
    public static AppBuilder WithDudeFonts(this AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithInterFont().With(Options());
    }
}
