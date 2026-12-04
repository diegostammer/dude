using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>A tag as the tree shows it: its name on its colour.</summary>
public sealed record TagChip(string Name, string Color);

/// <summary>
/// Tags on explorer nodes: coloured tags on data sources (kept on the data source) and on objects (kept in the explorer
/// settings), shown next to the node, and "#tag" in the filter box keeps only what carries the tag.
/// </summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>The colours tags get by name when the user chose none.</summary>
    private static readonly string[] Palette = ["#2F81F7", "#3FB950", "#D29922", "#DB6D28", "#F85149", "#A371F7", "#DB61A2", "#39C5CF"];

    /// <summary>A data source or an object is selected (tags go on those).</summary>
    public bool CanTag => Selected is DataSourceNode or ObjectNode;

    /// <summary>The tag the filter asks for ("#name"), or null.</summary>
    internal string? TagFilter => Filter.Length > 1 && Filter[0] == '#' ? Filter[1..].Trim() : null;

    /// <summary>A tag's colour: the user's choice, else one from its name.</summary>
    public string TagColor(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return Options.TagColors.TryGetValue(tag, out var color) ? color
            : Palette[(int)((uint)StringComparer.OrdinalIgnoreCase.GetHashCode(tag) % (uint)Palette.Length)];
    }

    internal IReadOnlyList<TagChip> Chips(IEnumerable<string> tags) => [.. tags.Select(t => new TagChip(t, TagColor(t)))];

    /// <summary>The tags of an object of a data source.</summary>
    internal IReadOnlyList<string> TagsOf(Guid dataSource, string? database, DbObject model) =>
        Options.ObjectTags.FirstOrDefault(t => t.DataSourceId == dataSource && t.Database == database && t.Kind == model.Kind.ToString() && t.Path.SequenceEqual(model.Path))?.Tags ?? [];

    /// <summary>A data source carries the tag, or one of its objects does.</summary>
    internal bool HasTag(DataSource source, string tag) =>
        source.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)
        || Options.ObjectTags.Any(t => t.DataSourceId == source.Id && t.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// What an object filter keeps: names containing the filter, or (for "#tag") objects that carry the tag or hold one
    /// that does.
    /// </summary>
    internal bool NameOrTagMatches(DataSourceNode source, string? database, DbObject model, string filter) =>
        filter.Length > 1 && filter[0] == '#'
            ? model.Descendants().Any(d => TagsOf(source.Source.Id, database, d).Contains(filter[1..].Trim(), StringComparer.OrdinalIgnoreCase))
            : Matches(model, filter);

    /// <summary>Asks for the tags of the selected data source or object, comma-separated.</summary>
    [RelayCommand]
    public async Task EditTags()
    {
        var current = Selected switch
        {
            DataSourceNode node => node.Source.Tags,
            ObjectNode node => TagsOf(node.Source.Source.Id, node.Database, node.Model),
            _ => null,
        };
        if (current is null || await Ask(Loc.Instance["Explorer.Tags"], string.Join(", ", current)).ConfigureAwait(true) is not { } text)
        {
            return;
        }

        List<string> tags = [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.TrimStart('#')).Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        if (Selected is DataSourceNode source)
        {
            Services.DataSources.Save(source.Source with { Tags = tags });
            return;
        }

        var target = (ObjectNode)Selected!;
        SetOption(o =>
        {
            o.ObjectTags.RemoveAll(t => t.DataSourceId == target.Source.Source.Id && t.Database == target.Database && t.Kind == target.Model.Kind.ToString() && t.Path.SequenceEqual(target.Model.Path));
            if (tags.Count > 0)
            {
                o.ObjectTags.Add(new ObjectTags(target.Source.Source.Id, target.Database, [.. target.Model.Path], target.Model.Kind.ToString(), tags));
            }
        });
    }

    /// <summary>Chooses the colour of one of the selected node's tags (asking which when it has several).</summary>
    [RelayCommand]
    public async Task ChooseTagColor()
    {
        var tags = Selected switch
        {
            DataSourceNode node => node.Source.Tags,
            ObjectNode node => TagsOf(node.Source.Source.Id, node.Database, node.Model),
            _ => [],
        };
        if (tags.Count == 0 || AskAppearance is null || Choose is null)
        {
            return;
        }

        var index = tags.Count == 1 ? 0 : await Choose(Loc.Instance["Explorer.TagColor"], Loc.Instance["Explorer.WhichTag"], [.. tags, Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
        if (index < tags.Count && await AskAppearance(tags[index], TagColor(tags[index]), null, "Tag").ConfigureAwait(true) is { Color: { } color })
        {
            SetOption(o => o.TagColors[tags[index]] = color);
            Rebuild();
        }
    }
}
