using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sql.Scripts;

namespace Dude.App.ViewModels;

/// <summary>Something "run" can mean at the caret: a subquery, the statement, or every statement (<see cref="All"/>).</summary>
public sealed record RunChoice(string Label, string Text, int Offset, bool All = false);

/// <summary>Running at the caret with a choice: a subquery around the caret, its statement, or the whole script.</summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>The choices on offer; empty when none is asked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunChoices))]
    public partial IReadOnlyList<RunChoice> RunChoices { get; private set; } = [];

    public bool HasRunChoices => RunChoices.Count > 0;

    /// <summary>What running at the caret could mean: the subqueries around it (innermost first), its statement and all statements.</summary>
    public IReadOnlyList<RunChoice> ChoicesAtCaret()
    {
        if (ScriptSplitter.StatementAt(Text, Caret, Dialect, CaretStatement, Split) is not { } statement || statement.Text.Trim().Length == 0)
        {
            return [];
        }

        var choices = new List<RunChoice>();
        foreach (var (start, length) in Subqueries.At(statement.Text, Caret - statement.Start, Dialect))
        {
            var query = statement.Text.Substring(start, length);
            choices.Add(new RunChoice(Loc.Instance.Format("Console.RunChoiceSubquery", ConsoleLogRow.FirstLine(query)), query, statement.Start + start));
        }

        choices.Add(new RunChoice(Loc.Instance.Format("Console.RunChoiceStatement", ConsoleLogRow.FirstLine(statement.Text)),
            statement.Vertical ? statement.Text + "\\G" : statement.Text, statement.Start));
        var count = ScriptSplitter.Split(Text, Dialect, Split).Count;
        if (count > 1)
        {
            choices.Add(new RunChoice(Loc.Instance.Format("Console.RunChoiceAll", count), Text, 0, All: true));
        }

        return choices;
    }

    /// <summary>Offers the choices at the caret; with only one, runs it at once.</summary>
    [RelayCommand]
    public Task ChooseAndRunAsync()
    {
        IReadOnlyList<RunChoice> choices = SelectionLength > 0 ? [] : ChoicesAtCaret();
        if (choices.Count < 2)
        {
            return RunSelectionOrStatementAsync();
        }

        RunChoices = choices;
        return Task.CompletedTask;
    }

    /// <summary>Runs the chosen subquery, statement or script.</summary>
    [RelayCommand]
    public Task RunChoiceAsync(RunChoice? choice)
    {
        RunChoices = [];
        return choice is null ? Task.CompletedTask : choice.All ? RunScriptAsync() : ExecuteAsync(choice.Text, choice.Offset);
    }

    /// <summary>Closes the choices without running anything.</summary>
    [RelayCommand]
    public void CloseRunChoices() => RunChoices = [];
}
