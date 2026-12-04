using System.Globalization;
using System.Text.Json;

namespace Dude.Tools.Grid;

/// <summary>How a query magic shows a column's values.</summary>
public enum MagicKind
{
    /// <summary>A clickable URL.</summary>
    Link,

    /// <summary>A clickable e-mail address (opens a new message).</summary>
    Email,

    /// <summary>✓ for 1/true, ✗ for 0/false.</summary>
    Check,

    /// <summary>The picture at a URL or path, or in the bytes of the value.</summary>
    Image,

    /// <summary>An amount in a currency (USD unless named).</summary>
    Money,

    /// <summary>A progress bar from 0 to 100 (or a given maximum).</summary>
    Progress,

    /// <summary>A rating in stars, out of 5 (or a given maximum).</summary>
    Stars,

    /// <summary>A Unix timestamp as a date and time.</summary>
    UnixTime,

    /// <summary>Codes replaced by the labels of a custom enum (enums.json).</summary>
    Enum,

    /// <summary>A link that opens another table at the row (or rows) with this value.</summary>
    Goto,
}

/// <summary>
/// A query magic (as in Beekeeper Studio): a column alias ending in <c>__format__kind[__arguments]</c> or
/// <c>__goto[__schema]__table[__column]</c> changes how the column's values show, e.g.
/// <c>SELECT url AS url__format__link, price AS price__format__money__eur, user_id AS user__goto__users</c>.
/// </summary>
public sealed record QueryMagic(string Column, MagicKind Kind, IReadOnlyList<string> Arguments)
{
    private static readonly Dictionary<string, MagicKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["link"] = MagicKind.Link,
        ["email"] = MagicKind.Email,
        ["check"] = MagicKind.Check,
        ["image"] = MagicKind.Image,
        ["money"] = MagicKind.Money,
        ["progress"] = MagicKind.Progress,
        ["stars"] = MagicKind.Stars,
        ["unixtime"] = MagicKind.UnixTime,
        ["enum"] = MagicKind.Enum,
    };

    /// <summary>The magic of a column alias, or null for a plain name.</summary>
    public static QueryMagic? Parse(string alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        var parts = alias.Split("__");
        if (parts.Length < 3 || parts[0].Length == 0 || parts.Any(p => p.Length == 0))
        {
            return null;
        }

        return parts[1].ToLowerInvariant() switch
        {
            "format" when Kinds.TryGetValue(parts[2], out var kind) => new QueryMagic(parts[0], kind, parts[3..]),
            "goto" when parts.Length <= 5 => new QueryMagic(parts[0], MagicKind.Goto, parts[2..]),
            _ => null,
        };
    }

    /// <summary>
    /// The table a goto magic opens and the column it filters by (null: the table's key). With two arguments the first is
    /// a schema when <paramref name="isSchema"/> says so (<c>__goto__public__users</c>), otherwise a table (<c>__goto__products__user_id</c>).
    /// </summary>
    public (string? Schema, string Table, string? Column) Target(Func<string, bool> isSchema)
    {
        ArgumentNullException.ThrowIfNull(isSchema);
        return Arguments switch
        {
            [var table] => (null, table, null),
            [var first, var second] when isSchema(first) => (first, second, null),
            [var table, var column] => (null, table, column),
            _ => (Arguments[0], Arguments[1], Arguments[2]),
        };
    }

    /// <summary>The upper end of a progress bar or rating.</summary>
    public double Maximum => Kind == MagicKind.Stars || Kind == MagicKind.Progress
        ? Arguments is [var max, ..] && double.TryParse(max, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && m > 0 ? m : Kind == MagicKind.Stars ? 5 : 100
        : 0;

    /// <summary>A progress value as a share of <see cref="Maximum"/>, between 0 and 1; null when not a number.</summary>
    public double? Fraction(object? value) => Number(value) is { } number && Maximum > 0 ? Math.Clamp(number / Maximum, 0, 1) : null;

    /// <summary>
    /// The text a value shows as (null for NULL). <paramref name="enums"/> maps an enum's name to its codes and labels.
    /// Values the magic cannot read show as they are.
    /// </summary>
    public string? Text(object? value, CultureInfo culture, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? enums = null)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (value is null)
        {
            return null;
        }

        var raw = string.Create(CultureInfo.InvariantCulture, $"{value}");
        var number = Number(value);
        return Kind switch
        {
            MagicKind.Check when value is bool b => b ? "✓" : "✗",
            MagicKind.Check when number is { } n => n != 0 ? "✓" : "✗",
            MagicKind.Money when number is { } n => ((decimal)n).ToString("C", Currency(culture, Arguments is [var code, ..] ? code : "USD")),
            MagicKind.Progress when number is { } n => Maximum == 100
                ? (n / 100).ToString("P0", culture)
                : string.Format(culture, "{0} / {1}", n, Maximum),
            MagicKind.Stars when number is { } n => Stars(n),
            MagicKind.UnixTime when number is { } n => Time(n, culture),
            MagicKind.Enum when Arguments is [var name, ..] && enums is not null && enums.TryGetValue(name, out var labels) && labels.TryGetValue(raw, out var label) => label,
            _ => raw,
        };
    }

    private string Stars(double value)
    {
        var max = (int)Math.Round(Maximum);
        var filled = (int)Math.Clamp(Math.Round(value), 0, max);
        return new string('★', filled) + new string('☆', max - filled);
    }

    /// <summary>Seconds by default; the arguments may name ms, us or ns, and utc and iso.</summary>
    private string Time(double value, CultureInfo culture)
    {
        var flags = Arguments.Select(a => a.ToLowerInvariant()).ToHashSet();
        var ticks = flags.Contains("ms") ? value * TimeSpan.TicksPerMillisecond
            : flags.Contains("us") ? value * 10
            : flags.Contains("ns") ? value / 100
            : value * TimeSpan.TicksPerSecond;
        var utc = DateTimeOffset.UnixEpoch.AddTicks((long)ticks);
        if (flags.Contains("iso"))
        {
            return utc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        return (flags.Contains("utc") ? utc.UtcDateTime : utc.LocalDateTime).ToString("G", culture);
    }

    private static double? Number(object? value) => value switch
    {
        null => null,
        bool => null,
        string text => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
        IConvertible convertible when convertible.GetTypeCode() is >= TypeCode.SByte and <= TypeCode.Decimal => convertible.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>Symbols of common currencies; other codes show as themselves.</summary>
    private static readonly Dictionary<string, string> Symbols = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USD"] = "$",
        ["EUR"] = "€",
        ["GBP"] = "£",
        ["JPY"] = "¥",
        ["CNY"] = "¥",
        ["INR"] = "₹",
        ["BRL"] = "R$",
        ["CAD"] = "CA$",
        ["AUD"] = "A$",
        ["MXN"] = "MX$",
        ["KRW"] = "₩",
        ["RUB"] = "₽",
        ["TRY"] = "₺",
        ["PLN"] = "zł",
        ["UAH"] = "₴",
        ["ILS"] = "₪",
        ["NGN"] = "₦",
        ["VND"] = "₫",
        ["PHP"] = "₱",
        ["THB"] = "฿",
        ["CHF"] = "CHF",
        ["SEK"] = "kr",
        ["NOK"] = "kr",
        ["DKK"] = "kr",
    };

    /// <summary>The culture's number format with the symbol of an ISO currency code.</summary>
    private static NumberFormatInfo Currency(CultureInfo culture, string code)
    {
        var format = (NumberFormatInfo)culture.NumberFormat.Clone();
        format.CurrencySymbol = Symbols.TryGetValue(code, out var symbol) ? symbol : code.ToUpperInvariant();
        return format;
    }

    /// <summary>
    /// Reads custom enums in Beekeeper Studio's format: <c>[{ "name": "status", "variants": [{ "id": "1", "value": "Open" }] }]</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ReadEnums(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var enums = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(json);
        foreach (var item in document.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            if (item.TryGetProperty("name", out var name) && item.TryGetProperty("variants", out var variants) && variants.ValueKind == JsonValueKind.Array)
            {
                enums[name.GetString() ?? string.Empty] = variants.EnumerateArray()
                    .Where(v => v.ValueKind == JsonValueKind.Object && v.TryGetProperty("id", out _) && v.TryGetProperty("value", out _))
                    .GroupBy(v => Plain(v.GetProperty("id")))
                    .ToDictionary(g => g.Key, g => Plain(g.First().GetProperty("value")));
            }
        }

        return enums;
    }

    private static string Plain(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
}
