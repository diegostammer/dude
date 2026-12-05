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
            _tables[code] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
        }
    }

    public static Loc Instance { get; } = new();

    /// <summary>
    /// Every language DUDE ships (one embedded table each), named in that language, with "system" first.
    /// Each table names itself through its <c>Language.Name</c> entry.
    /// </summary>
    public static IReadOnlyList<LanguageItem> Languages { get; } = BuildLanguages();

    public string Language { get; private set; } = "en";

    /// <summary>True for right-to-left scripts (Arabic, Urdu...); the window mirrors its layout.</summary>
    public bool IsRightToLeft => this["Language.Direction"] == "rtl";

    /// <summary>Layout direction for the current language.</summary>
    public Avalonia.Media.FlowDirection FlowDirection => IsRightToLeft ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;

    /// <summary>"Deutsch (German)": the native name, with the English name when it differs.</summary>
    private static string Describe(Dictionary<string, string> table)
    {
        var native = table.GetValueOrDefault("Language.Name", "?");
        var english = table.GetValueOrDefault("Language.EnglishName", native);
        return native == english ? native : $"{native} ({english})";
    }

    private static List<LanguageItem> BuildLanguages()
    {
        var loc = Instance;
        var items = loc._tables
            .Select(t => new LanguageItem(t.Key, Describe(t.Value)))
            .OrderBy(l => l.Value, StringComparer.Ordinal)
            .ToList();
        items.Insert(0, new LanguageItem("system", loc._tables["en"]["Language.System"]));
        return items;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => Lookup(_tables, Language, key);

    /// <summary>A key's text in a language, else in English, else the key itself.</summary>
    internal static string Lookup(IReadOnlyDictionary<string, Dictionary<string, string>> tables, string language, string key) =>
        tables[language].TryGetValue(key, out var text) ? text
        : tables["en"].TryGetValue(key, out var fallback) ? fallback
        : key;

    /// <summary>Formats a string that contains {0}-style placeholders.</summary>
    public string Format(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, this[key], args);

    /// <summary>Switches language ("system" picks the OS UI language when DUDE has it, else English).</summary>
    public void SetLanguage(string? code)
    {
        Language = Resolve(code);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRightToLeft)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FlowDirection)));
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

        // Regional and script variants that map to a table other than the first one with the same language.
        var lower = code.ToLowerInvariant();
        string? mapped = lower switch
        {
            _ when lower.StartsWith("zh-tw", StringComparison.Ordinal) || lower.StartsWith("zh-hk", StringComparison.Ordinal)
                || lower.StartsWith("zh-mo", StringComparison.Ordinal) || lower.StartsWith("zh-hant", StringComparison.Ordinal) => "zh-Hant",
            _ when lower.StartsWith("zh", StringComparison.Ordinal) => "zh-Hans",
            _ when lower.StartsWith("sr-latn", StringComparison.Ordinal) || lower == "sr-me" => "sr-Latn",
            _ when lower.StartsWith("sr", StringComparison.Ordinal) => "sr-Cyrl",
            _ when lower.StartsWith("pt-", StringComparison.Ordinal) && lower != "pt-br" => "pt-PT",
            "pt" => "pt-BR",
            _ when lower is "no" or "nn" or "nn-no" or "no-no" => "nb",
            _ => null,
        };
        if (mapped is not null && _tables.ContainsKey(mapped))
        {
            return mapped;
        }

        var neutral = code.Split('-')[0];
        return _tables.Keys.FirstOrDefault(k => k.Equals(neutral, StringComparison.OrdinalIgnoreCase))
            ?? _tables.Keys.FirstOrDefault(k => k.Split('-')[0].Equals(neutral, StringComparison.OrdinalIgnoreCase))
            ?? "en";
    }

    /// <summary>Keys present in English but missing in <paramref name="code"/> (used by the translation test).</summary>
    internal IEnumerable<string> MissingKeys(string code) =>
        _tables["en"].Keys.Except(_tables.TryGetValue(code, out var t) ? t.Keys : [], StringComparer.Ordinal);

    /// <summary>Keys in <paramref name="code"/> that English does not have (stale translations).</summary>
    internal IEnumerable<string> ExtraKeys(string code) =>
        (_tables.TryGetValue(code, out var t) ? t.Keys : Enumerable.Empty<string>()).Except(_tables["en"].Keys, StringComparer.Ordinal);

    /// <summary>The raw text of a key in one language (null when missing), for translation checks.</summary>
    internal string? Raw(string code, string key) => _tables.TryGetValue(code, out var t) ? t.GetValueOrDefault(key) : null;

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
