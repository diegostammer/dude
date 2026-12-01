using Dude.Core.Commands;

namespace Dude.Core.Search;

/// <summary>Kinds of results shown as tabs in the search popup.</summary>
public enum SearchResultKind
{
    Action,
    Setting,
    Calculation,
    Workspace,
    DatabaseObject,
    File,
}

/// <summary>One result row. <paramref name="Activate"/> runs when the user picks it.</summary>
public sealed record SearchResult(SearchResultKind Kind, string Title, string Detail, int Score, Action Activate)
{
    /// <summary>Shortcut shown on the right, if any.</summary>
    public string? Shortcut { get; init; }
}

/// <summary>Contributes results to Search Everywhere. Later milestones add database objects and files.</summary>
public interface ISearchProvider
{
    IEnumerable<SearchResult> Search(string query);
}

/// <summary>Aggregates providers and orders the results by score.</summary>
public sealed class SearchEverywhere(IEnumerable<ISearchProvider> providers)
{
    private readonly List<ISearchProvider> _providers = [.. providers];

    public void Add(ISearchProvider provider) => _providers.Add(provider);

    public IReadOnlyList<SearchResult> Search(string query, SearchResultKind? only = null, int limit = 50) =>
        [.. _providers
            .SelectMany(p => p.Search(query))
            .Where(r => only is null || r.Kind == only)
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)];
}

/// <summary>Finds commands by title, category, id and keywords ("Find Action", command palette).</summary>
public sealed class CommandSearchProvider(CommandRegistry registry, Func<Keymap> keymap, Func<bool> previewEnabled) : ISearchProvider
{
    public IEnumerable<SearchResult> Search(string query)
    {
        var map = keymap();
        foreach (var command in registry.All)
        {
            if (command.IsPreview && !previewEnabled())
            {
                continue;
            }

            var best = new[] { command.Title, $"{command.Category}: {command.Title}", command.Id }
                .Concat(command.Keywords)
                .Select(text => FuzzyMatcher.Score(query, text))
                .Max();
            if (best is null)
            {
                continue;
            }

            var id = command.Id;
            yield return new SearchResult(SearchResultKind.Action, command.Title, command.Category, best.Value,
                () => registry.TryExecute(id))
            {
                Shortcut = map.GesturesFor(id).FirstOrDefault(),
            };
        }
    }
}

/// <summary>A searchable settings page or option.</summary>
public sealed record SettingsEntry(string Title, string Page, Action Open);

/// <summary>Finds settings pages and options ("speed search" in settings, Search Everywhere).</summary>
public sealed class SettingsSearchProvider(Func<IEnumerable<SettingsEntry>> entries) : ISearchProvider
{
    public IEnumerable<SearchResult> Search(string query) =>
        from entry in entries()
        let score = FuzzyMatcher.Score(query, entry.Title) ?? FuzzyMatcher.Score(query, $"{entry.Page} {entry.Title}")
        where score is not null
        select new SearchResult(SearchResultKind.Setting, entry.Title, entry.Page, score.Value, entry.Open);
}

/// <summary>Evaluates arithmetic typed into the search box ("2*(3+4)" → 14).</summary>
public sealed class CalculatorSearchProvider(Action<string> copyToClipboard) : ISearchProvider
{
    public IEnumerable<SearchResult> Search(string query)
    {
        if (!Calculator.TryEvaluate(query, out var value))
        {
            yield break;
        }

        var text = Calculator.Format(value);
        yield return new SearchResult(SearchResultKind.Calculation, $"= {text}", query.Trim(), int.MaxValue,
            () => copyToClipboard(text));
    }
}
