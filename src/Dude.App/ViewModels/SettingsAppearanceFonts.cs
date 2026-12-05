using Avalonia.Media;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>A syntax colour scheme on offer, by its translated name.</summary>
public sealed record SyntaxSchemeChoice(SyntaxScheme Value)
{
    public string Label => Loc.Instance["Settings.Syntax." + Value];

    public override string ToString() => Label;
}

/// <summary>A sample of SQL in one syntax colour, to preview a scheme.</summary>
public sealed record SyntaxSample(string Text, IBrush Brush);

/// <summary>The user's own colour of one SQL element (keyword, string …); an empty one keeps the scheme's.</summary>
public sealed class SyntaxColorRow(string label, string color, Action<string> changed)
{
    public string Label { get; } = label;

    public string Color
    {
        get => color;
        set
        {
            color = value;
            changed(value);
        }
    }
}

/// <summary>Settings › Appearance: the shell's font and the colours of SQL.</summary>
public sealed partial class SettingsDocumentViewModel
{
    private static readonly string[] SampleTexts = ["SELECT", "'text'", "42", "-- note", "@total"];

    public string ShellFontFamily
    {
        get => S.Appearance.ShellFontFamily;
        set { S.Appearance.ShellFontFamily = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public double ShellFontSize
    {
        get => S.Appearance.ShellFontSize;
        set { S.Appearance.ShellFontSize = Math.Clamp(value, 8, 48); Save(appearance: true); OnPropertyChanged(); }
    }

    public IReadOnlyList<SyntaxSchemeChoice> SyntaxSchemes { get; } = [.. Enum.GetValues<SyntaxScheme>().Select(s => new SyntaxSchemeChoice(s))];

    public SyntaxSchemeChoice SyntaxScheme
    {
        get => SyntaxSchemes.First(s => s.Value == S.Appearance.SyntaxScheme);
        set
        {
            S.Appearance.SyntaxScheme = value.Value;
            Save(appearance: true);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SyntaxPreview));
        }
    }

    /// <summary>A keyword, a string, a number, a comment and a variable in the chosen scheme's colours.</summary>
    public IReadOnlyList<SyntaxSample> SyntaxPreview =>
        [.. ThemeService.EffectiveSyntaxColors(S.Appearance).Select((color, i) => new SyntaxSample(SampleTexts[i], new SolidColorBrush(Color.Parse(color))))];

    private static readonly string[] SyntaxElements = ["Keyword", "String", "Number", "Comment", "Special"];

    /// <summary>The user's own colour of each SQL element ("" keeps the scheme's).</summary>
    public IReadOnlyList<SyntaxColorRow> SyntaxColorRows => [.. SyntaxElements.Select((element, i) => new SyntaxColorRow(
        Loc.Instance["Settings.SyntaxColor." + element],
        i < S.Appearance.SyntaxColorOverrides.Count ? S.Appearance.SyntaxColorOverrides[i] : string.Empty,
        color =>
        {
            var overrides = S.Appearance.SyntaxColorOverrides;
            while (overrides.Count <= i)
            {
                overrides.Add(string.Empty);
            }

            overrides[i] = color.Trim();
            Save(appearance: true);
            OnPropertyChanged(nameof(SyntaxPreview));
        }))];
}
