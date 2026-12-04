namespace Dude.Core.Commands;

/// <summary>Command ids of the query console and its SQL editor; each runs on the active console.</summary>
public static class ConsoleCommandIds
{
    public const string RunInNewTab = "db.runInNewTab";
    public const string RunAndAdvance = "db.runAndAdvance";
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
    public const string ShowAuditLog = "db.auditLog";
    public const string Complete = "editor.complete";
    public const string Find = "editor.find";
    public const string ToggleComment = "editor.toggleComment";
    public const string UpperCase = "editor.upperCase";
    public const string LowerCase = "editor.lowerCase";
    public const string TrimLines = "editor.trimLines";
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
    public const string InsertTemplate = "editor.insertTemplate";
    public const string PrintScript = "db.printScript";
    public const string RunToFile = "db.runToFile";
    public const string RunParallel = "db.runParallel";
    public const string RunFile = "db.runFile";
    public const string SaveAsScript = "db.saveAsScript";
    public const string Morph = "editor.morph";
    public const string NewScratch = "file.newScratch";
    public const string SelectFirstRows = "db.selectFirstRows";
    public const string CountRows = "db.countRows";
    public const string PasteFromStack = "editor.pasteFromStack";
    public const string AddCaretAbove = "editor.addCaretAbove";
    public const string AddCaretBelow = "editor.addCaretBelow";
    public const string SelectNextOccurrence = "editor.selectNextOccurrence";
    public const string SaveTemplate = "editor.saveTemplate";
    public const string VisualizePlan = "db.visualizePlan";
    public const string OpenRecentScript = "db.openRecentScript";
}
