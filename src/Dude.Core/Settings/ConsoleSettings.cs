using System.Text.Json.Serialization;
using Dude.Core.Execution;
using Dude.Sql.Formatting;
using Dude.Sql.Scripts;

namespace Dude.Core.Settings;

/// <summary>When the console brings its Output tab to the front.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OutputActivation>))]
public enum OutputActivation
{
    /// <summary>On every message, error and result.</summary>
    Always,

    /// <summary>When a statement fails or a run has no result set to show.</summary>
    ErrorsAndNoResults,

    /// <summary>Only when a statement fails.</summary>
    Errors,

    /// <summary>Never: the user picks the tab.</summary>
    Never,
}

/// <summary>Editor behaviour of SQL consoles.</summary>
/// <summary>How the caret moves: at once, quickly, or gliding.</summary>
public enum CaretAnimation
{
    None,
    Snappy,
    Gliding,
}

public sealed class EditorSettings
{
    /// <summary>Keep the headers of the enclosing statement and blocks pinned at the top while scrolling.</summary>
    public bool StickyLines { get; set; } = true;

    /// <summary>Hovering the scrollbar shows the lines at that position.</summary>
    public bool ScrollbarLens { get; set; } = true;

    /// <summary>The vertical scrollbar is a small map of the script with its changed lines and problems marked.</summary>
    public bool ScrollbarMap { get; set; }

    public CaretAnimation CaretAnimation { get; set; }

    /// <summary>New consoles show results under their statements in the editor.</summary>
    public bool InlineResults { get; set; }

    /// <summary>Mark UPDATE/DELETE without WHERE, DROP and TRUNCATE while typing.</summary>
    public bool DangerWarnings { get; set; } = true;

    /// <summary>Typing a quote or an opening bracket inserts the closing one.</summary>
    public bool AutoCloseBrackets { get; set; } = true;

    /// <summary>Highlight the other occurrences of the word at the caret or the selected text.</summary>
    public bool HighlightOccurrences { get; set; } = true;

    /// <summary>Enter inside a string literal splits it into two concatenated literals.</summary>
    public bool SplitStringsOnEnter { get; set; } = true;

    /// <summary>Enter after BEGIN, LOOP, CASE, … inserts the matching END.</summary>
    public bool CloseBlocksOnEnter { get; set; } = true;

    /// <summary>Enter re-cases the keywords of the finished line to the code style's keyword case.</summary>
    public bool KeywordCaseOnEnter { get; set; }

    /// <summary>Pasting text copied from program code removes the string quotes and concatenation around it.</summary>
    public bool StripCodeOnPaste { get; set; } = true;

    /// <summary>Show spaces, tabs and line ends.</summary>
    public bool ShowWhitespace { get; set; }

    /// <summary>Column of the vertical guide line; 0 hides it.</summary>
    public int ColumnGuide { get; set; }

    /// <summary>Tab inserts spaces instead of a tab character.</summary>
    public bool TabInsertsSpaces { get; set; } = true;

    public int TabSize { get; set; } = 4;

    /// <summary>Toggle comment uses block comments (/* */) instead of line comments (--).</summary>
    public bool BlockComments { get; set; }

    /// <summary>Words that mark a comment for the TODO window (comma-separated).</summary>
    public string TodoPatterns { get; set; } = "TODO, FIXME";

    /// <summary>Underline misspelled words in comments and strings.</summary>
    public bool SpellCheck { get; set; } = true;

    /// <summary>Words the spell checker accepts besides its dictionary (lower case).</summary>
    public List<string> SpellingWords { get; set; } = [];

    /// <summary>Vim key bindings in the SQL editor (normal, insert and visual mode).</summary>
    public bool VimMode { get; set; }

    /// <summary>How many versions of each console's text local history keeps (labelled ones are always kept).</summary>
    public int LocalHistoryVersions { get; set; } = 50;

    /// <summary>Title of console tabs: {datasource}, {database}, {n} (the console number), {server}, {login} and {session} (the server's session id) are replaced.</summary>
    public string ConsoleTitle { get; set; } = "{datasource}";

    /// <summary>The context help panel follows the caret; off, it changes only when asked (Shift+F1 or its button).</summary>
    public bool ContextHelpFollowsCaret { get; set; } = true;

    /// <summary>Completion opens by itself while a name is typed (after two letters or a dot).</summary>
    public bool CompletionOnTyping { get; set; }

    /// <summary>Typing ( or , in a routine call shows its parameters.</summary>
    public bool ParameterInfoOnTyping { get; set; } = true;

    /// <summary>Syntax errors, unknown objects and the other problems are underlined in the text (they stay in the Problems list).</summary>
    public bool UnderlineErrors { get; set; } = true;

    /// <summary>Case of the keywords, functions and types completion suggests (as listed, upper or lower).</summary>
    public Dude.Sql.Formatting.WordCase SuggestionCase { get; set; }

    /// <summary>Completion, parameter info, quick info and the problems are off for texts larger than this (KB); 0 for no limit.</summary>
    public int IntelliSenseMaxKb { get; set; } = 1024;

    /// <summary>Line numbers in the margin of the SQL editor.</summary>
    public bool ShowLineNumbers { get; set; } = true;

    /// <summary>The caret can go past the end of a line (virtual space).</summary>
    public bool VirtualSpace { get; set; }

    /// <summary>Alt with the mouse wheel scrolls this many times faster.</summary>
    public int FastScrollMultiplier { get; set; } = 5;

    /// <summary>Closing a file tab with unsaved changes asks whether to save them.</summary>
    public bool AskToSaveOnClose { get; set; }
}

/// <summary>Defaults of how consoles run SQL; each console can change them for itself.</summary>
/// <summary>How a console shows several results.</summary>
public enum ResultLayout
{
    /// <summary>One tab per result.</summary>
    Tabs,

    /// <summary>All results one above the other.</summary>
    Stacked,

    /// <summary>All results next to each other.</summary>
    SideBySide,
}

public sealed class ExecutionSettings
{
    /// <summary>New SQL Server consoles run sqlcmd commands (:setvar, :r, $(name), …); off, those lines go to the server as T-SQL.</summary>
    public bool SqlCmdMode { get; set; } = true;

    /// <summary>New SQL Server consoles include each statement's actual execution plan with its results.</summary>
    public bool IncludeActualPlan { get; set; }

    /// <summary>New SQL Server consoles collect client statistics of each run (compared with the runs before).</summary>
    public bool ClientStatistics { get; set; }

    /// <summary>SET ROWCOUNT of new SQL Server consoles (0: every row).</summary>
    public int SqlServerRowCount { get; set; }

    /// <summary>SET TEXTSIZE of new SQL Server consoles, in bytes (0: the server's default).</summary>
    public int SqlServerTextSize { get; set; }

    /// <summary>How new consoles show several results.</summary>
    public ResultLayout ResultLayout { get; set; }

    /// <summary>Whether SET search_path statements in a script change how the names after them resolve.</summary>
    public Dude.Sql.Editing.ResolveMode ResolveMode { get; set; }

    /// <summary>Results to the right of the script instead of below it.</summary>
    public bool ResultsBeside { get; set; }

    /// <summary>Result tabs a console keeps; past it the oldest unpinned one closes (0 keeps all).</summary>
    public int MaxResultTabs { get; set; } = 20;

    /// <summary>After a run with several result sets, write them all as one text into the output.</summary>
    public bool MergeResults { get; set; }

    /// <summary>A result's row filter stays when its statement runs again.</summary>
    public bool KeepResultFilter { get; set; }

    /// <summary>Characters of a value shown in a result cell (the rest is cut off, the value itself is kept); 0 shows all.</summary>
    public int MaxShownValueLength { get; set; }

    /// <summary>Characters of an XML value shown in a result cell; 0 shows all.</summary>
    public int MaxShownXmlLength { get; set; } = 2097152;

    /// <summary>Characters of a value written per column when results go to text; 0 writes all.</summary>
    public int MaxTextColumnLength { get; set; } = 256;

    /// <summary>The bar above each result (pin, filter, export, close) is shown.</summary>
    public bool ShowResultBar { get; set; } = true;

    /// <summary>
    /// Statements the query shortcuts run (Ctrl+Shift+1 … 9 by default), the first for shortcut 1; the editor's
    /// selection, when there is one, goes after the statement as its argument.
    /// </summary>
    public List<string> QueryShortcuts { get; set; } = [];

    /// <summary>Statements longer than this (characters) are not kept in the query history; 0 keeps all.</summary>
    public int MaxHistoryLength { get; set; }

    /// <summary>Entries the query history keeps; past it the oldest go (0 keeps all).</summary>
    public int MaxHistoryEntries { get; set; } = 10000;

    /// <summary>What double-clicking a query history entry does.</summary>
    public HistoryAction HistoryDoubleClick { get; set; }

    /// <summary>A run lasting at least this many seconds posts a notification when it ends; 0 posts none.</summary>
    public int NotifyAfterSeconds { get; set; } = 20;

    /// <summary>When a cancelled statement still runs this many seconds later, its server session is ended; 0 never ends it.</summary>
    public int KillAfterCancelSeconds { get; set; }

    /// <summary>Rows read per result set (the rest are counted, not kept); 0 reads all.</summary>
    public long MaxRows { get; set; } = 500;

    /// <summary>Seconds before a statement is cancelled; 0 waits for ever.</summary>
    public int TimeoutSeconds { get; set; }

    public ErrorPolicy OnError { get; set; } = ErrorPolicy.Ask;

    public ScriptCommitMode CommitMode { get; set; } = ScriptCommitMode.Session;

    /// <summary>Statement delimiter.</summary>
    public string Delimiter { get; set; } = ";";

    /// <summary>A line holding only this word ends a batch (e.g. GO); empty for none.</summary>
    public string BatchSeparator { get; set; } = string.Empty;

    /// <summary>Prefix of DUDE's client commands (@set, @include, …).</summary>
    public string CommandPrefix { get; set; } = "@";

    /// <summary>Also accept psql backslash commands (\set, \i, \echo).</summary>
    public bool PsqlCommands { get; set; } = true;

    /// <summary>Remove comments from the SQL sent to the server.</summary>
    public bool StripComments { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<CaretStatementMode>))]
    public CaretStatementMode CaretStatement { get; set; } = CaretStatementMode.Delimiters;

    /// <summary>Parameter markers recognised: ?, $1, :name and @name.</summary>
    public bool QuestionMarkParameters { get; set; } = true;

    public bool DollarParameters { get; set; } = true;

    public bool ColonParameters { get; set; } = true;

    public bool AtParameters { get; set; }

    /// <summary>Also look for parameter markers inside string literals.</summary>
    public bool ParametersInStrings { get; set; }

    /// <summary>Send the whole script to the server in one request instead of statement by statement.</summary>
    public bool SingleBatch { get; set; }

    /// <summary>Echo the SQL actually sent (variables expanded, parameters bound) to the Output tab.</summary>
    public bool ShowSentSql { get; set; }

    /// <summary>Clear the Output tab before each run.</summary>
    public bool ClearOutput { get; set; }

    /// <summary>Open a new result tab for every run instead of replacing the unpinned ones.</summary>
    public bool NewResultTab { get; set; }

    public OutputActivation ActivateOutput { get; set; } = OutputActivation.ErrorsAndNoResults;

    /// <summary>Hide the values of sensitive-looking columns in results until revealed.</summary>
    public bool MaskSensitiveColumns { get; set; } = true;

    /// <summary>Comma-separated parts of column names that count as sensitive.</summary>
    public string SensitiveColumns { get; set; } = Connections.ColumnMasking.DefaultPatterns;

    /// <summary>Running at the caret asks which to run when there is a choice: a subquery, the statement or all statements.</summary>
    public bool ChooseStatement { get; set; }

    /// <summary>Milliseconds between updates of a running console's progress (statement, time, rows); 0 shows none.</summary>
    public int ProgressIntervalMs { get; set; } = 500;
}

/// <summary>What double-clicking a query history entry does.</summary>
public enum HistoryAction
{
    /// <summary>Opens the statement in a new console.</summary>
    Open,

    /// <summary>Opens the statement in a new console and runs it.</summary>
    Run,
}

/// <summary>Where a data source's colour shows in its consoles.</summary>
public sealed class ColorAreaSettings
{
    /// <summary>A stripe beside the SQL editor.</summary>
    public bool EditorBorder { get; set; } = true;

    /// <summary>A light tint behind the SQL editor.</summary>
    public bool EditorBackground { get; set; }

    /// <summary>A tint behind the console's toolbar.</summary>
    public bool Toolbar { get; set; }

    /// <summary>A tint behind the results.</summary>
    public bool Results { get; set; }

    /// <summary>The marker on the console's tab.</summary>
    public bool Tabs { get; set; } = true;

    /// <summary>The console's status bar.</summary>
    public bool StatusBar { get; set; }
}

/// <summary>Code style used by Reformat (see <see cref="FormatOptions"/>).</summary>
public sealed class CodeStyleSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter<WordCase>))]
    public WordCase KeywordCase { get; set; } = WordCase.Upper;

    [JsonConverter(typeof(JsonStringEnumConverter<WordCase>))]
    public WordCase IdentifierCase { get; set; } = WordCase.AsIs;

    public int IndentSize { get; set; } = 4;

    public bool UseTabs { get; set; }

    public bool OneItemPerLine { get; set; } = true;

    public bool LeadingCommas { get; set; }

    public bool BreakBeforeLogicalOperators { get; set; } = true;

    public bool BlankLineBetweenStatements { get; set; } = true;

    public bool AlignInsertValues { get; set; }

    public int AlignedValueMaxWidth { get; set; } = 30;

    public bool FormatProceduralBodies { get; set; }

    public bool AlignDeclarations { get; set; } = true;

    public bool AlignAssignments { get; set; } = true;

    public bool ParametersOnePerLine { get; set; }

    /// <summary>Name template of generated primary keys ({table}, {columns}, {schema}).</summary>
    public string PrimaryKeyName { get; set; } = "pk_{table}";

    /// <summary>Name template of generated foreign keys ({table}, {columns}, {referenced}, {schema}).</summary>
    public string ForeignKeyName { get; set; } = "fk_{table}_{referenced}";

    /// <summary>Name template of generated indexes ({table}, {columns}, {schema}).</summary>
    public string IndexName { get; set; } = "ix_{table}_{columns}";

    /// <summary>Name template of generated unique constraints ({table}, {columns}, {schema}).</summary>
    public string UniqueName { get; set; } = "uq_{table}_{columns}";

    /// <summary>The ON of a JOIN on a line of its own.</summary>
    public bool BreakBeforeOn { get; set; } = true;

    /// <summary>Aliases with or without AS.</summary>
    public AliasStyle AliasStyle { get; set; } = AliasStyle.AsIs;

    /// <summary>Line up the AS of a list's aliased items.</summary>
    public bool AlignAliases { get; set; }

    /// <summary>SQL Server's square brackets taken off names that need none.</summary>
    public bool RemoveBrackets { get; set; }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The code style as a JSON file to share.</summary>
    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>A code style read from <see cref="ToJson"/>'s JSON; settings it lacks keep their defaults.</summary>
    /// <exception cref="System.Text.Json.JsonException">The text is no code style.</exception>
    public static CodeStyleSettings FromJson(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<CodeStyleSettings>(json, JsonOptions) ?? throw new System.Text.Json.JsonException("No code style.");

    public FormatOptions ToFormatOptions() => new()
    {
        BreakBeforeOn = BreakBeforeOn,
        AliasStyle = AliasStyle,
        AlignAliases = AlignAliases,
        Brackets = RemoveBrackets ? BracketStyle.Remove : BracketStyle.AsIs,
        AlignInsertValues = AlignInsertValues,
        AlignedValueMaxWidth = AlignedValueMaxWidth,
        FormatProceduralBodies = FormatProceduralBodies,
        AlignDeclarations = AlignDeclarations,
        AlignAssignments = AlignAssignments,
        ParametersOnePerLine = ParametersOnePerLine,
        KeywordCase = KeywordCase,
        IdentifierCase = IdentifierCase,
        IndentSize = IndentSize,
        UseTabs = UseTabs,
        OneItemPerLine = OneItemPerLine,
        LeadingCommas = LeadingCommas,
        BreakBeforeLogicalOperators = BreakBeforeLogicalOperators,
        BlankLineBetweenStatements = BlankLineBetweenStatements,
    };
}
