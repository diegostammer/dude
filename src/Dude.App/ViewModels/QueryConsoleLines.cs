using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>Line commands of the editor: comment and uncomment, indent and outdent, tabify and untabify the selected lines.</summary>
public sealed partial class QueryConsoleViewModel
{
    private Core.Settings.EditorSettings EditorSettings => _services.Settings.Current.Editor;

    /// <summary>One level of indentation: a tab, or tab-size spaces when Tab inserts spaces.</summary>
    private string IndentUnit => EditorSettings.TabInsertsSpaces ? new string(' ', EditorSettings.TabSize) : "\t";

    public void CommentLines() => EditLines(LineEditing.CommentLines);

    public void UncommentLines() => EditLines(LineEditing.UncommentLines);

    public void IndentLines() => EditLines(lines => LineEditing.Indent(lines, IndentUnit));

    public void OutdentLines() => EditLines(lines => LineEditing.Outdent(lines, EditorSettings.TabSize));

    public void TabifyLines() => EditLines(lines => LineEditing.Tabify(lines, EditorSettings.TabSize));

    public void UntabifyLines() => EditLines(lines => LineEditing.Untabify(lines, EditorSettings.TabSize));
}
