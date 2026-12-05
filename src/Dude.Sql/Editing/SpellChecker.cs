using System.IO.Compression;
using System.Text.RegularExpressions;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Editing;

/// <summary>A word in a comment or string that the dictionary does not know.</summary>
public sealed record Misspelling(int Start, int Length, string Word);

/// <summary>
/// Spell checking for SQL scripts: only comments and string literals are checked. Words with digits, words in
/// capitals (SQL keywords, acronyms), identifiers (snake_case, camelCase), words shorter than three letters, and
/// URLs and e-mail addresses are skipped. Suggestions are dictionary words one or two edits away.
/// </summary>
public sealed partial class SpellChecker
{
    private static readonly Lazy<SpellChecker> LazyEnglish = new(() => new SpellChecker(ReadEnglish()));

    private readonly HashSet<string> _words;

    public SpellChecker(IEnumerable<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        _words = new HashSet<string>(words.Select(w => w.ToLowerInvariant()), StringComparer.Ordinal);
    }

    /// <summary>The bundled English dictionary (from the English Speller Database; see third_party/scowl).</summary>
    public static SpellChecker English => LazyEnglish.Value;

    public int Count => _words.Count;

    private static IEnumerable<string> ReadEnglish()
    {
        using var stream = typeof(SpellChecker).Assembly.GetManifestResourceStream("Dude.Sql.Spelling.en.words.gz")!;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>True when the word is in the dictionary or the user's words (any case).</summary>
    public bool Knows(string word, IReadOnlySet<string>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(word);
        var lower = word.ToLowerInvariant();
        return _words.Contains(lower) || (custom?.Contains(lower) ?? false)
            || (lower.EndsWith("'s", StringComparison.Ordinal) && Knows(lower[..^2], custom));
    }

    /// <summary>The misspelled words in the script's comments and strings.</summary>
    public IReadOnlyList<Misspelling> Check(string sql, SqlDialect dialect, IReadOnlySet<string>? custom = null)
    {
        var found = new List<Misspelling>();
        foreach (var token in SqlLexer.Tokenize(sql, dialect).Where(t => t.Kind is TokenKind.LineComment or TokenKind.BlockComment or TokenKind.String))
        {
            var skip = Skipped().Matches(token.Text).Select(m => (m.Index, m.Index + m.Length)).ToList();
            foreach (Match word in Word().Matches(token.Text))
            {
                var text = word.Value.Replace("''", "'", StringComparison.Ordinal);
                if (!Ignored(text) && !skip.Any(s => word.Index >= s.Item1 && word.Index < s.Item2) && !Knows(text, custom))
                {
                    found.Add(new Misspelling(token.Start + word.Index, word.Length, text));
                }
            }
        }

        return found;
    }

    /// <summary>Words not worth checking: short, in capitals, or with digits, underscores or inner capitals.</summary>
    internal static bool Ignored(string word) =>
        word.Length < 3 || word.All(c => !char.IsLower(c)) || word.Skip(1).Any(char.IsUpper);

    /// <summary>Up to <paramref name="limit"/> dictionary words one edit away (then two), the most alike first.</summary>
    public IReadOnlyList<string> Suggest(string word, int limit = 5)
    {
        ArgumentNullException.ThrowIfNull(word);
        var lower = word.ToLowerInvariant();
        var one = Edits(lower).Where(_words.Contains).Distinct().ToList();
        var found = one.Count > 0 ? one : [.. Edits(lower).Distinct().SelectMany(Edits).Where(_words.Contains).Distinct()];
        var capital = word.Length > 0 && char.IsUpper(word[0]);
        return [.. found.OrderBy(w => Math.Abs(w.Length - lower.Length)).ThenBy(w => w, StringComparer.Ordinal).Take(limit)
            .Select(w => capital ? char.ToUpperInvariant(w[0]) + w[1..] : w)];
    }

    private static IEnumerable<string> Edits(string word)
    {
        const string Letters = "abcdefghijklmnopqrstuvwxyz";
        for (var i = 0; i <= word.Length; i++)
        {
            var (left, right) = (word[..i], word[i..]);
            if (right.Length > 0)
            {
                yield return left + right[1..];
                foreach (var c in Letters)
                {
                    yield return left + c + right[1..];
                }
            }

            if (right.Length > 1)
            {
                yield return left + right[1] + right[0] + right[2..];
            }

            foreach (var c in Letters)
            {
                yield return left + c + right;
            }
        }
    }

    [GeneratedRegex(@"\p{L}[\p{L}\p{N}_]*(?:'{1,2}\p{L}+)*")]
    private static partial Regex Word();

    /// <summary>URLs, e-mail addresses, file paths and identifiers with underscores or digits are not prose.</summary>
    [GeneratedRegex(@"\b\w+://\S+|\S+@\S+\.\S+|\S*[/\\]\S+|\w*[_\d]\w*")]
    private static partial Regex Skipped();
}
