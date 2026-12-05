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
    DataSource,
}

/// <summary>One result row. <paramref name="Activate"/> runs when the user picks it.</summary>
public sealed record SearchResult(SearchResultKind Kind, string Title, string Detail, int Score, Action Activate)
{
    /// <summary>Shortcut shown on the right, if any.</summary>
    public string? Shortcut { get; init; }

    /// <summary>Text describing the found element in more detail, shown beside the results; null for none.</summary>
    public Func<string?>? Preview { get; init; }
}

/// <summary>Contributes results to Search Everywhere: actions, settings, data sources, workspaces, files and database objects.</summary>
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
            var shortcut = map.GesturesFor(id).FirstOrDefault();
            yield return new SearchResult(SearchResultKind.Action, command.Title, command.Category, best.Value,
                () => registry.TryExecute(id))
            {
                Shortcut = shortcut,
                Preview = () => string.Join(Environment.NewLine, new[] { $"{command.Category}: {command.Title}", shortcut, id }.OfType<string>()),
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
        select new SearchResult(SearchResultKind.Setting, entry.Title, entry.Page, score.Value, entry.Open) { Preview = () => $"{entry.Page} → {entry.Title}" };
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

/// <summary>Something a provider offers: a title, a detail line, extra words that also match, and what opening it does.</summary>
public sealed record SearchItem(string Title, string Detail, Action Open)
{
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>A longer description for the preview beside the results (file contents, columns…); null for none.</summary>
    public Func<string?>? Preview { get; init; }
}

/// <summary>Finds items of one kind (workspaces, files, database objects) by title, detail or keywords.</summary>
public sealed class ItemSearchProvider(SearchResultKind kind, Func<IEnumerable<SearchItem>> items) : ISearchProvider
{
    public IEnumerable<SearchResult> Search(string query) =>
        from item in items()
        let score = new[] { item.Title, item.Detail }.Concat(item.Keywords).Select(text => FuzzyMatcher.Score(query, text)).Max()
        where score is not null
        select new SearchResult(kind, item.Title, item.Detail, score.Value, item.Open) { Preview = item.Preview };
}

/// <summary>
/// Finds saved data sources: by name (fuzzy), or by any field the store searches (folder, host, database, user,
/// comment, tags).
/// </summary>
public sealed class DataSourceSearchProvider(Connections.DataSourceStore store, Action<Connections.DataSource> open) : ISearchProvider
{
    public IEnumerable<SearchResult> Search(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var matches = store.Search(query.Trim()).Select(d => d.Id).ToHashSet();
        foreach (var source in store.All)
        {
            var score = FuzzyMatcher.Score(query, source.Name) ?? (matches.Contains(source.Id) ? 0 : null);
            if (score is null)
            {
                continue;
            }

            var detail = source.Database is null ? source.Host : $"{source.Database}@{source.Host}";
            yield return new SearchResult(SearchResultKind.DataSource, source.Name, detail, score.Value, () => open(source))
            {
                Preview = () => string.Join(Environment.NewLine, new[]
                {
                    source.Name, $"{source.DriverId}://{source.Host}{(source.Port is { } port ? ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty)}/{source.Database}",
                    source.User, source.Folder.Length > 0 ? source.Folder : null, source.Comment,
                }.Where(line => !string.IsNullOrEmpty(line))),
            };
        }
    }
}
