using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.Localization;
using Dude.Sdk.Dialects;
using Dude.Sql.Analysis;
using Dude.Sql.Editing;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>What kind of problem the console's problem list shows.</summary>
public enum ProblemKind
{
    /// <summary>The server rejected a statement of the last run.</summary>
    Server,

    /// <summary>The parser finds a syntax error.</summary>
    Syntax,

    /// <summary>An inspection found a mistake the server would reject or misread.</summary>
    Semantic,

    /// <summary>A word in a comment or string that the spell checker does not know.</summary>
    Spelling,
}

/// <summary>A problem in the console's text: its kind, where it is (offset, length, 1-based line) and what is wrong.</summary>
public sealed record EditorProblem(ProblemKind Kind, int Start, int Length, int Line, string Message)
{
    public string Text => string.Format(CultureInfo.CurrentCulture, "{0,4}  {1,-12}  {2}", Line, Loc.Instance["Console.Problem." + Kind], Message);

    /// <summary>Server errors and inspections show in the gutter; spelling only in the list.</summary>
    public bool IsMarked => Kind != ProblemKind.Spelling;
}

/// <summary>The console's problems: server errors of the last run, inspections and spelling, in the gutter and in the Problems list.</summary>
public sealed partial class QueryConsoleViewModel
{
    private readonly List<EditorProblem> _serverErrors = [];

    /// <summary>Every problem of the text, in text order.</summary>
    [ObservableProperty] public partial IReadOnlyList<EditorProblem> Problems { get; private set; } = [];

    /// <summary>The problem picked in the list; picking one selects its text in the editor.</summary>
    [ObservableProperty] public partial EditorProblem? SelectedProblem { get; set; }

    partial void OnMisspellingsChanged(IReadOnlyList<Misspelling> value) => RefreshProblems();

    partial void OnSelectedProblemChanged(EditorProblem? value)
    {
        if (value is not null)
        {
            CaretRequested?.Invoke(this, (value.Start, value.Length));
        }
    }

    /// <summary>The messages of the marked problems on a 1-based line, one per line of text; null when it has none.</summary>
    public string? ProblemsOnLine(int line) =>
        Problems.Where(p => p.IsMarked && p.Line == line).Select(p => p.Message).ToList() is { Count: > 0 } messages ? string.Join(Environment.NewLine, messages) : null;

    /// <summary>The worst marked problem on a line (a server error before an inspection), or null.</summary>
    public ProblemKind? MarkOnLine(int line) =>
        Problems.Where(p => p.IsMarked && p.Line == line).Select(p => (ProblemKind?)p.Kind).Min();

    /// <summary>Records a server error of a statement that starts at <paramref name="statementStart"/> in the text.</summary>
    internal void AddServerError(string statement, int statementStart, Sdk.Sessions.ServerMessage error)
    {
        if (statementStart < 0 || statementStart + statement.Length > Text.Length)
        {
            return; // a statement of an included file
        }

        var (start, length) = ErrorPositions.Locate(statement, error.Text, error.Position);
        var message = error.Code is null ? error.Text : $"{error.Text} ({error.Code})";
        _serverErrors.Add(new EditorProblem(ProblemKind.Server, statementStart + start, length, LineOf(statementStart + start), message));
        RefreshProblems();
    }

    /// <summary>Collects the problems again: the run's server errors, the inspections and the spelling of the text.</summary>
    private void RefreshProblems()
    {
        var problems = new List<EditorProblem>(_serverErrors);
        if (InsightEnabled)
        {
            if (Dialect is TSqlDialect tsql)
            {
                foreach (var error in TSqlSyntax.Check(Text, tsql))
                {
                    problems.Add(new EditorProblem(ProblemKind.Syntax, error.Start, error.Length, LineOf(error.Start), error.Message));
                }
            }

            foreach (var found in SqlInspections.Inspect(Text, Dialect, Model))
            {
                problems.Add(new EditorProblem(ProblemKind.Semantic, found.Start, found.Length, LineOf(found.Start), InspectionText(found, Dialect).Message));
            }
        }

        foreach (var word in Misspellings)
        {
            problems.Add(new EditorProblem(ProblemKind.Spelling, word.Start, word.Length, LineOf(word.Start), Loc.Instance.Format("Console.ProblemSpelling", word.Word)));
        }

        Problems = [.. problems.OrderBy(p => p.Start).ThenBy(p => p.Kind)];
    }

    /// <summary>The message and fix label of each inspection (SELECT of a procedure is the remaining one).</summary>
    private static readonly Dictionary<string, Func<SqlInspection, SqlDialect, (string Message, string FixLabel)>> Inspections = new()
    {
        [SqlInspections.LoadBackslash] = (p, _) => (Loc.Instance.Format("Inspect.LoadBackslash", p.Subject), Loc.Instance["Inspect.UseSlashes"]),
        [SqlInspections.LoadRelative] = (p, _) => (Loc.Instance.Format("Inspect.LoadRelative", p.Subject), string.Empty),
        [SqlInspections.MySql8Syntax] = (p, d) => (Loc.Instance.Format("Inspect.MySql8", p.Subject, d.ServerVersion), string.Empty),
        [SqlInspections.FunctionSpace] = (p, _) => (Loc.Instance.Format("Inspect.FunctionSpace", p.Subject), Loc.Instance["Inspect.RemoveSpace"]),
        [SqlInspections.NationalText] = (p, _) => (Loc.Instance.Format("Inspect.NationalText", p.Subject), Loc.Instance["Inspect.AddNPrefix"]),
        [SqlInspections.OrderByInSubquery] = (_, _) => (Loc.Instance["Inspect.OrderBySubquery"], string.Empty),
        [SqlInspections.FunctionVersion] = (p, _) => (Loc.Instance.Format("Inspect.FunctionVersion", p.Subject, p.Detail), string.Empty),
        [SqlInspections.ArgumentCount] = (p, _) => (Loc.Instance.Format("Inspect.ArgumentCount", [p.Subject, .. p.Detail!.Split('|')]), string.Empty),
        [SqlInspections.UnknownObject] = (p, _) => (Loc.Instance.Format("Inspect.UnknownObject", p.Subject), string.Empty),
        [SqlInspections.FirstInBatch] = (p, _) => (Loc.Instance.Format("Inspect.FirstInBatch", p.Subject), Loc.Instance["Inspect.AddGo"]),
    };

    /// <summary>The message of an inspection and the label of its fix.</summary>
    public static (string Message, string FixLabel) InspectionText(SqlInspection problem, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(dialect);
        return Inspections.TryGetValue(problem.Id, out var text) ? text(problem, dialect) : (Loc.Instance.Format("Inspect.SelectProcedure", problem.Subject), Loc.Instance["Inspect.UseCall"]);
    }
}
