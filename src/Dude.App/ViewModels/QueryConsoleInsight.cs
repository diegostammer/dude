using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.Localization;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Sql.Completion;
using Dude.Sql.Editing;
using Dude.Sql.Formatting;

namespace Dude.App.ViewModels;

/// <summary>
/// Code insight in a console: parameter info of the call at the caret, quick info about a name, Complete Word, and the
/// metadata it reads (reloaded on demand after schema changes); all of it off past the size limit of the settings.
/// </summary>
public sealed partial class QueryConsoleViewModel
{
    private DbObject? _refreshedModel;

    /// <summary>The metadata code insight reads: reloaded by Refresh IntelliSense, else the explorer's, else the names loaded on connecting.</summary>
    internal DbObject? Model => _refreshedModel ?? _metadata() ?? _schemaModel;

    /// <summary>Whether the text is small enough for code insight (see the IntelliSense size limit).</summary>
    public bool InsightEnabled => _services.Settings.Current.Editor.IntelliSenseMaxKb is var max && (max <= 0 || Text.Length <= max * 1024L);

    /// <summary>The parameter info shown (null: hidden).</summary>
    [ObservableProperty] public partial SignatureHelp? Signature { get; private set; }

    /// <summary>The parameter the caret is in, of the first signature that has that many.</summary>
    public string? CurrentParameter => Signature is { } help ? help.Signatures.FirstOrDefault(s => s.Parameters.Count > help.Parameter)?.Parameters[help.Parameter] : null;

    partial void OnSignatureChanged(SignatureHelp? value) => OnPropertyChanged(nameof(CurrentParameter));

    /// <summary>The brackets, quotes or BEGIN/CASE…END pair at the caret, highlighted together.</summary>
    public TextPair? Pair => CodeInsight.PairAt(Text, Caret, Dialect);

    /// <summary>Whether problems are underlined in the text (Settings).</summary>
    public bool UnderlineErrors => _services.Settings.Current.Editor.UnderlineErrors;

    /// <summary>Asks the view to show quick info at an offset (Quick Info at the caret).</summary>
    public event EventHandler<int>? QuickInfoRequested;

    /// <summary>Shows the parameters of the routine call at the caret; hides them outside a call.</summary>
    public void ShowParameterInfo() => Signature = InsightEnabled ? CodeInsight.SignatureAt(Text, Caret, Dialect, Model) : null;

    public void HideParameterInfo() => Signature = null;

    /// <summary>Follows the caret while parameter info is shown: the current parameter, or hidden once out of the call.</summary>
    internal void FollowParameterInfo()
    {
        if (Signature is not null)
        {
            ShowParameterInfo();
        }
    }

    /// <summary>Quick info about the name at an offset, as text: what it is and its declaration or type.</summary>
    public string? QuickInfoText(int offset)
    {
        if (!InsightEnabled || CodeInsight.QuickInfoAt(Text, offset, Dialect, Model, EffectiveSchema) is not { } info)
        {
            return null;
        }

        var head = Loc.Instance.Format("Insight." + info.Kind, info.Name);
        return info.Detail.Length == 0 ? head : head + "\n" + info.Detail;
    }

    /// <summary>Quick info at the caret.</summary>
    public void ShowQuickInfo() => QuickInfoRequested?.Invoke(this, Caret);

    /// <summary>Completion at the caret, from the console's metadata, in the suggestion case of the settings.</summary>
    public CompletionResult Complete()
    {
        if (!InsightEnabled)
        {
            return new CompletionResult([], Caret, 0);
        }

        var result = new CompletionEngine(Dialect).Complete(Text, Caret, Model, EffectiveSchema);
        var wanted = _services.Settings.Current.Editor.SuggestionCase;
        if (wanted == WordCase.AsIs)
        {
            return result;
        }

        string Cased(string text) => wanted == WordCase.Upper ? text.ToUpperInvariant() : text.ToLowerInvariant();
        return result with
        {
            Items = [.. result.Items.Select(i => i.Kind is CompletionKind.Keyword or CompletionKind.Function or CompletionKind.Type ? i with { Label = Cased(i.Label), InsertText = Cased(i.InsertText) } : i)],
        };
    }

    /// <summary>Complete Word: the one suggestion that starts with the word being typed goes in; false when there are several (or none).</summary>
    public bool CompleteWord()
    {
        var result = Complete();
        var typed = Text[result.ReplaceStart..Math.Max(result.ReplaceStart, Caret)];
        var matches = result.Items.Where(i => i.Label.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(i => i.InsertText).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (matches.Count != 1)
        {
            return false;
        }

        Edit(result.ReplaceStart, result.ReplaceLength, matches[0]);
        return true;
    }

    /// <summary>Reloads the database's metadata (names, columns and routine parameters) for completion, insight and the inspections.</summary>
    public Task RefreshIntelliSenseAsync() => GuardedAsync(async () =>
    {
        var connection = await ConnectionAsync().ConfigureAwait(true);
        if (connection.Session is ISchemaInspector inspector)
        {
            _refreshedModel = await inspector.InspectAsync(new InspectionScope { Level = IntrospectionLevel.NoSources }).ConfigureAwait(true);
        }

        Output.Add(Loc.Instance["Console.IntelliSenseRefreshed"]);
        OutputRequested?.Invoke(this, EventArgs.Empty);
        Analyze();
    });
}
