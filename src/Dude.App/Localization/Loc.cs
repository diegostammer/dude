using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia.Data;
using Avalonia.Markup.Xaml;

namespace Dude.App.Localization;

/// <summary>
/// User-interface strings. Tables are embedded JSON files (Localization/&lt;code&gt;.json); missing keys fall back to
/// English, then to the key itself. Independent of the OS culture data, so it works without ICU.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private readonly Dictionary<string, Dictionary<string, string>> _tables = new(StringComparer.OrdinalIgnoreCase);

    private Loc()
    {
        var assembly = typeof(Loc).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".json", StringComparison.Ordinal)))
        {
            // Resource names look like "Dude.App.Localization.pt-BR.json".
            var code = name["Dude.App.Localization.".Length..^".json".Length];
            using var stream = assembly.GetManifestResourceStream(name)!;
            _tables[code] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
        }
    }

    public static Loc Instance { get; } = new();

    /// <summary>Languages DUDE ships, with their names written in that language.</summary>
    public static IReadOnlyList<LanguageItem> Languages { get; } =
    [
        new("system", "System default"),
        new("en", "English"),
        new("pt-BR", "Português (Brasil)"),
    ];

    public string Language { get; private set; } = "en";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] =>
        _tables.TryGetValue(Language, out var table) && table.TryGetValue(key, out var text) ? text
        : _tables.TryGetValue("en", out var english) && english.TryGetValue(key, out var fallback) ? fallback
        : key;

    /// <summary>Formats a string that contains {0}-style placeholders.</summary>
    public string Format(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, this[key], args);

    /// <summary>Switches language ("system" picks the OS UI language when DUDE has it, else English).</summary>
    public void SetLanguage(string? code)
    {
        Language = Resolve(code);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
    }

    internal string Resolve(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("system", StringComparison.OrdinalIgnoreCase))
        {
            code = CultureInfo.CurrentUICulture.Name;
        }

        if (_tables.ContainsKey(code))
        {
            return _tables.Keys.First(k => k.Equals(code, StringComparison.OrdinalIgnoreCase));
        }

        var neutral = code.Split('-')[0];
        return _tables.Keys.FirstOrDefault(k => k.Split('-')[0].Equals(neutral, StringComparison.OrdinalIgnoreCase)) ?? "en";
    }

    /// <summary>Keys present in English but missing in <paramref name="code"/> (used by the translation test).</summary>
    internal IEnumerable<string> MissingKeys(string code) =>
        _tables["en"].Keys.Except(_tables.TryGetValue(code, out var t) ? t.Keys : [], StringComparer.Ordinal);

    internal IEnumerable<string> Codes => _tables.Keys;
}

/// <summary>A selectable user-interface language: code and native name.</summary>
public sealed record LanguageItem(string Key, string Value);

/// <summary>XAML: <c>Text="{l:Tr Welcome.Title}"</c>. Updates live when the language changes.</summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new ReflectionBinding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay };
}
