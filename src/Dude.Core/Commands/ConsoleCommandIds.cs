namespace Dude.Core.Commands;

/// <summary>Command ids of the query console and its SQL editor; each runs on the active console.</summary>
public static class ConsoleCommandIds
{
    public const string RunInNewTab = "db.runInNewTab";
    public const string RunAndAdvance = "db.runAndAdvance";
    public const string RunChoose = "db.runChoose";
    public const string ContextHelp = "editor.contextHelp";
    public const string Snippets = "editor.snippets";
    public const string ServerHelp = "help.serverHelp";
    public const string Explain = "db.explain";
    public const string ExplainAnalyze = "db.explainAnalyze";
    public const string PreviewChanges = "db.previewChanges";
    public const string Evaluate = "db.evaluate";
    public const string CopyOneLine = "db.copyOneLine";
    public const string NextStatement = "db.nextStatement";
    public const string PreviousStatement = "db.previousStatement";
    public const string SelectStatement = "db.selectStatement";
    public const string HistoryPrevious = "db.historyPrevious";
    public const string HistoryNext = "db.historyNext";
    public const string ShowHistory = "view.history";
    public const string ShowServices = "view.services";
    public const string ShowTodo = "view.todo";
    public const string ShowDatabaseOutput = "view.databaseOutput";
    public const string ShowAuditLog = "db.auditLog";
    public const string Complete = "editor.complete";
    public const string Find = "editor.find";
    public const string ToggleComment = "editor.toggleComment";
    public const string UpperCase = "editor.upperCase";
    public const string LowerCase = "editor.lowerCase";
    public const string TrimLines = "editor.trimLines";
    public const string KeywordsUpper = "editor.keywordsUpper";
    public const string KeywordsLower = "editor.keywordsLower";
    public const string RemoveInvisible = "editor.removeInvisible";
    public const string WordWrap = "editor.wordWrap";
    public const string EditorZoomIn = "editor.zoomIn";
    public const string EditorZoomOut = "editor.zoomOut";
    public const string EditorZoomReset = "editor.zoomReset";
    public const string InList = "editor.inList";
    public const string RemoveComments = "editor.removeComments";
    public const string Compact = "editor.compact";
    public const string InsertUuid = "editor.insertUuid";
    public const string CopyCSharp = "editor.copyCSharp";
    public const string CopyJava = "editor.copyJava";
    public const string CopyJavaScript = "editor.copyJavaScript";
    public const string CopyPython = "editor.copyPython";
    public const string NextOccurrence = "editor.nextOccurrence";
    public const string PreviousOccurrence = "editor.previousOccurrence";
    public const string ToggleBookmark = "editor.toggleBookmark";
    public const string NextBookmark = "editor.nextBookmark";
    public const string WordPartLeft = "editor.wordPartLeft";
    public const string WordPartRight = "editor.wordPartRight";
    public const string LookUpObject = "editor.lookUpObject";
    public const string GoToDefinition = "editor.goToDefinition";
    public const string PeekDefinition = "editor.peekDefinition";
    public const string InsertTemplate = "editor.insertTemplate";
    public const string PrintScript = "db.printScript";
    public const string RunToFile = "db.runToFile";
    public const string ResultsToGrid = "db.resultsToGrid";
    public const string ResultsToText = "db.resultsToText";
    public const string ResultsToFile = "db.resultsToFile";

    /// <summary>Most query shortcuts (1 to this).</summary>
    public const int QueryShortcutCount = 9;

    /// <summary>Runs the statement of query shortcut <paramref name="number"/> (1 to 9).</summary>
    public static string QueryShortcut(int number) => "db.queryShortcut." + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public const string ToggleResults = "db.toggleResults";
    public const string MaximizeResults = "db.maximizeResults";
    public const string FocusResults = "db.focusResults";
    public const string RunParallel = "db.runParallel";
    public const string RunWithClient = "db.runWithClient";
    public const string RunFile = "db.runFile";
    public const string SaveAsScript = "db.saveAsScript";
    public const string ExportNotebook = "db.exportNotebook";
    public const string Morph = "editor.morph";
    public const string EditInsertValues = "editor.editInsertValues";
    public const string NewScratch = "file.newScratch";
    public const string SelectFirstRows = "db.selectFirstRows";
    public const string CountRows = "db.countRows";
    public const string PasteFromStack = "editor.pasteFromStack";
    public const string AddCaretAbove = "editor.addCaretAbove";
    public const string AddCaretBelow = "editor.addCaretBelow";
    public const string SelectNextOccurrence = "editor.selectNextOccurrence";
    public const string SaveTemplate = "editor.saveTemplate";
    public const string VisualizePlan = "db.visualizePlan";

    /// <summary>Sends the selection or the statement at the caret to the SQL Server tuning advisor.</summary>
    public const string AnalyzeInTuningAdvisor = "db.analyzeInTuningAdvisor";
    public const string OpenRecentScript = "db.openRecentScript";
    public const string SpecifyTemplateValues = "editor.specifyTemplateValues";
    public const string SurroundWith = "editor.surroundWith";
    public const string CommentLines = "editor.commentLines";
    public const string UncommentLines = "editor.uncommentLines";
    public const string IndentLines = "editor.indentLines";
    public const string OutdentLines = "editor.outdentLines";
    public const string Tabify = "editor.tabify";
    public const string Untabify = "editor.untabify";
    public const string ShowTemplates = "view.templates";
    public const string ParameterInfo = "editor.parameterInfo";
    public const string QuickInfo = "editor.quickInfo";
    public const string MatchingBracket = "editor.matchingBracket";
    public const string NavigateBack = "editor.navigateBack";
    public const string NavigateForward = "editor.navigateForward";
    public const string FindInSelection = "editor.findInSelection";
    public const string ShowBookmarks = "view.bookmarks";
    public const string CompleteWord = "editor.completeWord";
    public const string RefreshIntelliSense = "editor.refreshIntelliSense";
}
