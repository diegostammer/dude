namespace Dude.Core.Search;

/// <summary>
/// Subsequence matcher used by every quick-search popup. Characters of the query must appear in order;
/// matches at word starts, consecutive matches and prefix matches score higher.
/// </summary>
public static class FuzzyMatcher
{
    /// <summary>Returns a score (higher is better), or null when <paramref name="query"/> does not match.</summary>
    public static int? Score(string query, string candidate)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(candidate);
        var q = query.Trim();
        if (q.Length == 0)
        {
            return 0;
        }

        var score = 0;
        var ci = 0;
        var previousMatch = -2;
        foreach (var qc in q)
        {
            if (qc == ' ')
            {
                continue;
            }

            var found = -1;
            for (; ci < candidate.Length; ci++)
            {
                if (char.ToLowerInvariant(candidate[ci]) == char.ToLowerInvariant(qc))
                {
                    found = ci++;
                    break;
                }
            }

            if (found < 0)
            {
                return null;
            }

            score += 1;
            if (found == 0)
            {
                score += 8;
            }
            else if (IsWordStart(candidate, found))
            {
                score += 5;
            }

            if (found == previousMatch + 1)
            {
                score += 3;
            }

            previousMatch = found;
        }

        if (candidate.StartsWith(q, StringComparison.OrdinalIgnoreCase))
        {
            score += 10;
        }

        return score - (candidate.Length / 10);
    }

    private static bool IsWordStart(string text, int index)
    {
        var previous = text[index - 1];
        return !char.IsLetterOrDigit(previous) || (char.IsLower(previous) && char.IsUpper(text[index]));
    }
}
