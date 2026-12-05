using Dude.App.Localization;
using Dude.Sdk.Dialects;

namespace Dude.App.ViewModels;

/// <summary>Query shortcuts: statements kept in Settings, run by a shortcut with the editor's selection as their argument.</summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>
    /// The statement of a shortcut with the selection after it: a dotted name (schema.table) goes as a string, so that
    /// procedures taking an object's name get it whole; anything else goes as it is.
    /// </summary>
    internal static string ShortcutSql(string statement, string selection, SqlDialect dialect)
    {
        var argument = selection.Trim();
        if (argument.Length == 0)
        {
            return statement;
        }

        var name = argument.Contains('.', StringComparison.Ordinal) && argument.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '[' or ']' or '"' or '`' or '$' or '#' or '@');
        return statement.TrimEnd().TrimEnd(';') + " " + (name ? dialect.StringLiteral(argument) : argument);
    }

    /// <summary>Runs query shortcut <paramref name="number"/> (1 to 9), or says that none is set.</summary>
    public Task RunQueryShortcutAsync(int number)
    {
        var shortcuts = _services.Settings.Current.Execution.QueryShortcuts;
        if (number > shortcuts.Count || shortcuts[number - 1] is not { } statement || statement.Trim().Length == 0)
        {
            Output.Add(Loc.Instance.Format("Console.NoQueryShortcut", number));
            OutputRequested?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        var selection = SelectionLength > 0 ? Text.Substring(Math.Clamp(SelectionStart, 0, Text.Length), Math.Min(SelectionLength, Text.Length - Math.Clamp(SelectionStart, 0, Text.Length))) : string.Empty;
        return ExecuteAsync(ShortcutSql(statement.Trim(), selection, Dialect), 0);
    }
}
