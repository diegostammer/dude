using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>Go to definition and peek definition: the DDL of the object named at the caret, in a tab of its own or inline.</summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>
    /// The DDL of an object (data source, schema or null, name) as the explorer knows it, opened in a tab unless only
    /// peeked at; null when the explorer has no such object or the server gives no DDL. Set by the window.
    /// </summary>
    public Func<DataSource, string?, string, bool, Task<string?>>? FindDefinition { get; set; }

    /// <summary>The definition shown inline (null: hidden).</summary>
    [ObservableProperty]
    public partial string? PeekText { get; set; }

    /// <summary>Opens the definition of the table, view or routine named at the caret in a tab, or shows it inline.</summary>
    public async Task GoToDefinitionAsync(bool peek)
    {
        var name = CodeInsight.NameAt(Text, Caret, Dialect);
        if (name is null || await FindDefinition!(Source, name.Count > 1 ? name[^2] : null, name[^1], peek).ConfigureAwait(true) is not { } ddl)
        {
            Output.Add(Loc.Instance["Console.NoDefinition"]);
            OutputRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        PeekText = peek ? ddl : null;
    }

    [RelayCommand]
    public void ClosePeek() => PeekText = null;
}
