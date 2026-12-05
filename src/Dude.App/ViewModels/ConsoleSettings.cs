using Dude.App.Services;
using Dude.Core.Execution;
using Dude.Core.Settings;
using Dude.Sql.Formatting;
using Dude.Sql.Scripts;

namespace Dude.App.ViewModels;

/// <summary>
/// The SQL editor, execution and code style pages of Settings. Each change is saved at once; open consoles take the
/// editor options at once and the execution defaults when the next console opens.
/// </summary>
public sealed partial class ConsoleSettingsViewModel(AppServices services) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    /// <summary>The statement the code style page formats as a preview.</summary>
    public const string Sample = "select o.id, c.name, sum(i.price) as total from sales.orders o join sales.customers c on c.id = o.customer_id " +
        "join sales.items i on i.order_id = o.id where o.total > 100 and c.name like 'A%' group by o.id, c.name order by total desc;";

    private AppSettings S => services.Settings.Current;

    private void Save() => services.Settings.Save();

    public IReadOnlyList<ErrorPolicy> ErrorPolicies { get; } = Enum.GetValues<ErrorPolicy>();

    public IReadOnlyList<ResultLayout> ResultLayouts { get; } = Enum.GetValues<ResultLayout>();

    public IReadOnlyList<Dude.Sql.Editing.ResolveMode> ResolveModes { get; } = Enum.GetValues<Dude.Sql.Editing.ResolveMode>();

    public Dude.Sql.Editing.ResolveMode ResolveMode
    {
        get => S.Execution.ResolveMode;
        set
        {
            S.Execution.ResolveMode = value;
            Save();
        }
    }

    public bool ResultsBeside
    {
        get => S.Execution.ResultsBeside;
        set
        {
            S.Execution.ResultsBeside = value;
            Save();
        }
    }

    public int MaxResultTabs
    {
        get => S.Execution.MaxResultTabs;
        set
        {
            S.Execution.MaxResultTabs = Math.Max(0, value);
            Save();
        }
    }

    public bool KeepResultFilter
    {
        get => S.Execution.KeepResultFilter;
        set
        {
            S.Execution.KeepResultFilter = value;
            Save();
        }
    }

    public int MaxShownValueLength
    {
        get => S.Execution.MaxShownValueLength;
        set
        {
            S.Execution.MaxShownValueLength = Math.Max(0, value);
            Save();
        }
    }

    public int MaxShownXmlLength
    {
        get => S.Execution.MaxShownXmlLength;
        set
        {
            S.Execution.MaxShownXmlLength = Math.Max(0, value);
            Save();
        }
    }

    public int MaxTextColumnLength
    {
        get => S.Execution.MaxTextColumnLength;
        set
        {
            S.Execution.MaxTextColumnLength = Math.Max(0, value);
            Save();
        }
    }

    /// <summary>The query shortcuts' statements, one box each.</summary>
    public IReadOnlyList<QueryShortcutSlot> QueryShortcuts => field ??= [.. Enumerable.Range(1, Dude.Core.Commands.ConsoleCommandIds.QueryShortcutCount).Select(n => new QueryShortcutSlot(n, () => S.Execution, Save))];

    public bool ShowResultBar
    {
        get => S.Execution.ShowResultBar;
        set
        {
            S.Execution.ShowResultBar = value;
            Save();
        }
    }

    public int MaxHistoryLength
    {
        get => S.Execution.MaxHistoryLength;
        set
        {
            S.Execution.MaxHistoryLength = Math.Max(0, value);
            Save();
        }
    }

    public bool MergeResults
    {
        get => S.Execution.MergeResults;
        set
        {
            S.Execution.MergeResults = value;
            Save();
        }
    }

    public ResultLayout ResultLayout
    {
        get => S.Execution.ResultLayout;
        set
        {
            S.Execution.ResultLayout = value;
            Save();
        }
    }

    public IReadOnlyList<ScriptCommitMode> CommitModes { get; } = Enum.GetValues<ScriptCommitMode>();

    public IReadOnlyList<CaretStatementMode> CaretModes { get; } = Enum.GetValues<CaretStatementMode>();

    public IReadOnlyList<OutputActivation> Activations { get; } = Enum.GetValues<OutputActivation>();

    public IReadOnlyList<WordCase> WordCases { get; } = Enum.GetValues<WordCase>();

    /// <summary>The SQL the preview formats ("before"); the user can type their own.</summary>
    public string PreviewSample
    {
        get;
        set
        {
            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Preview));
        }
    } = Sample;

    /// <summary>The dialects of the installed drivers, to preview the code style in.</summary>
    public IReadOnlyList<PreviewDialect> PreviewDialects => field ??=
    [
        new PreviewDialect(Localization.Loc.Instance["Settings.StandardSql"], StandardSql.Dialect),
        .. services.Drivers.All.Select(d => new PreviewDialect(d.Info.Name, services.Drivers.DialectOf(d.Info.Id))).OrderBy(d => d.Name, StringComparer.CurrentCulture),
    ];

    /// <summary>The dialect of the preview: SQL Server's when installed.</summary>
    public PreviewDialect PreviewDialect
    {
        get => field ?? PreviewDialects.OrderByDescending(d => d.Dialect.OptionalTerminators).First();
        set
        {
            field = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Preview));
        }
    }

    /// <summary>The sample formatted with the current code style ("after").</summary>
    public string Preview => SqlFormatter.Format(PreviewSample, PreviewDialect.Dialect, S.CodeStyle.ToFormatOptions());

    public IReadOnlyList<AliasStyle> AliasStyles { get; } = Enum.GetValues<AliasStyle>();

    public bool BreakBeforeOn
    {
        get => S.CodeStyle.BreakBeforeOn;
        set => SetStyle(() => S.CodeStyle.BreakBeforeOn = value);
    }

    public AliasStyle AliasStyle
    {
        get => S.CodeStyle.AliasStyle;
        set => SetStyle(() => S.CodeStyle.AliasStyle = value);
    }

    public bool AlignAliases
    {
        get => S.CodeStyle.AlignAliases;
        set => SetStyle(() => S.CodeStyle.AlignAliases = value);
    }

    public bool RemoveBrackets
    {
        get => S.CodeStyle.RemoveBrackets;
        set => SetStyle(() => S.CodeStyle.RemoveBrackets = value);
    }

    private void SetStyle(Action change)
    {
        change();
        Save();
        OnPropertyChanged(nameof(Preview));
    }

    /// <summary>Writes the code style to a JSON file.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public async Task ExportCodeStyleAsync()
    {
        if (Dialogs?.Invoke() is { } dialogs && await dialogs.SaveFileAsync(Localization.Loc.Instance["Settings.ExportCodeStyle"], "codestyle.json").ConfigureAwait(true) is { } file)
        {
            await File.WriteAllTextAsync(file, S.CodeStyle.ToJson()).ConfigureAwait(true);
        }
    }

    /// <summary>Takes the code style of a JSON file; a file that is none changes nothing and says so.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public async Task ImportCodeStyleAsync()
    {
        if (Dialogs?.Invoke() is not { } dialogs || (await dialogs.OpenFilesAsync(Localization.Loc.Instance["Settings.ImportCodeStyle"], false).ConfigureAwait(true)) is not [var file, ..])
        {
            return;
        }

        try
        {
            S.CodeStyle = CodeStyleSettings.FromJson(await File.ReadAllTextAsync(file).ConfigureAwait(true));
        }
        catch (System.Text.Json.JsonException e)
        {
            services.Notifications.Post(Localization.Loc.Instance["Settings.ImportCodeStyle"], e.Message, Dude.Core.Notifications.NotificationSeverity.Error);
            return;
        }

        Save();
        OnPropertyChanged(string.Empty);
    }

    public bool EditorDangerWarnings
    {
        get => S.Editor.DangerWarnings;
        set
        {
            S.Editor.DangerWarnings = value;
            Save();
        }
    }

    public bool EditorAutoCloseBrackets
    {
        get => S.Editor.AutoCloseBrackets;
        set
        {
            S.Editor.AutoCloseBrackets = value;
            Save();
        }
    }

    public bool EditorCompletionOnTyping
    {
        get => S.Editor.CompletionOnTyping;
        set
        {
            S.Editor.CompletionOnTyping = value;
            Save();
        }
    }

    public bool EditorParameterInfoOnTyping
    {
        get => S.Editor.ParameterInfoOnTyping;
        set
        {
            S.Editor.ParameterInfoOnTyping = value;
            Save();
        }
    }

    public bool EditorUnderlineErrors
    {
        get => S.Editor.UnderlineErrors;
        set
        {
            S.Editor.UnderlineErrors = value;
            Save();
        }
    }

    public WordCase EditorSuggestionCase
    {
        get => S.Editor.SuggestionCase;
        set
        {
            S.Editor.SuggestionCase = value;
            Save();
        }
    }

    public bool EditorShowLineNumbers
    {
        get => S.Editor.ShowLineNumbers;
        set
        {
            S.Editor.ShowLineNumbers = value;
            Save();
        }
    }

    public bool EditorVirtualSpace
    {
        get => S.Editor.VirtualSpace;
        set
        {
            S.Editor.VirtualSpace = value;
            Save();
        }
    }

    public int EditorFastScrollMultiplier
    {
        get => S.Editor.FastScrollMultiplier;
        set
        {
            S.Editor.FastScrollMultiplier = Math.Max(1, value);
            Save();
        }
    }

    public bool EditorAskToSaveOnClose
    {
        get => S.Editor.AskToSaveOnClose;
        set
        {
            S.Editor.AskToSaveOnClose = value;
            Save();
        }
    }

    public int MaxHistoryEntries
    {
        get => S.Execution.MaxHistoryEntries;
        set
        {
            S.Execution.MaxHistoryEntries = Math.Max(0, value);
            Save();
        }
    }

    public IReadOnlyList<HistoryAction> HistoryActions { get; } = Enum.GetValues<HistoryAction>();

    public HistoryAction HistoryDoubleClick
    {
        get => S.Execution.HistoryDoubleClick;
        set
        {
            S.Execution.HistoryDoubleClick = value;
            Save();
        }
    }

    public int NotifyAfterSeconds
    {
        get => S.Execution.NotifyAfterSeconds;
        set
        {
            S.Execution.NotifyAfterSeconds = Math.Max(0, value);
            Save();
        }
    }

    public int KillAfterCancelSeconds
    {
        get => S.Execution.KillAfterCancelSeconds;
        set
        {
            S.Execution.KillAfterCancelSeconds = Math.Max(0, value);
            Save();
        }
    }

    public int EditorIntelliSenseMaxKb
    {
        get => S.Editor.IntelliSenseMaxKb;
        set
        {
            S.Editor.IntelliSenseMaxKb = value;
            Save();
        }
    }

    public bool EditorHighlightOccurrences
    {
        get => S.Editor.HighlightOccurrences;
        set
        {
            S.Editor.HighlightOccurrences = value;
            Save();
        }
    }

    public bool EditorSplitStringsOnEnter
    {
        get => S.Editor.SplitStringsOnEnter;
        set
        {
            S.Editor.SplitStringsOnEnter = value;
            Save();
        }
    }

    public bool EditorCloseBlocksOnEnter
    {
        get => S.Editor.CloseBlocksOnEnter;
        set
        {
            S.Editor.CloseBlocksOnEnter = value;
            Save();
        }
    }

    public bool EditorKeywordCaseOnEnter
    {
        get => S.Editor.KeywordCaseOnEnter;
        set
        {
            S.Editor.KeywordCaseOnEnter = value;
            Save();
        }
    }

    public bool EditorStripCodeOnPaste
    {
        get => S.Editor.StripCodeOnPaste;
        set
        {
            S.Editor.StripCodeOnPaste = value;
            Save();
        }
    }

    public bool EditorShowWhitespace
    {
        get => S.Editor.ShowWhitespace;
        set
        {
            S.Editor.ShowWhitespace = value;
            Save();
        }
    }

    public int EditorColumnGuide
    {
        get => S.Editor.ColumnGuide;
        set
        {
            S.Editor.ColumnGuide = Math.Clamp(value, 0, 400);
            Save();
        }
    }

    public bool EditorTabInsertsSpaces
    {
        get => S.Editor.TabInsertsSpaces;
        set
        {
            S.Editor.TabInsertsSpaces = value;
            Save();
        }
    }

    public int EditorTabSize
    {
        get => S.Editor.TabSize;
        set
        {
            S.Editor.TabSize = Math.Clamp(value, 1, 16);
            Save();
        }
    }

    public bool EditorBlockComments
    {
        get => S.Editor.BlockComments;
        set
        {
            S.Editor.BlockComments = value;
            Save();
        }
    }

    public string EditorConsoleTitle
    {
        get => S.Editor.ConsoleTitle;
        set
        {
            S.Editor.ConsoleTitle = value;
            Save();
        }
    }

    public long MaxRows
    {
        get => S.Execution.MaxRows;
        set
        {
            S.Execution.MaxRows = Math.Max(0, value);
            Save();
        }
    }

    public int TimeoutSeconds
    {
        get => S.Execution.TimeoutSeconds;
        set
        {
            S.Execution.TimeoutSeconds = Math.Max(0, value);
            Save();
        }
    }

    public ErrorPolicy OnError
    {
        get => S.Execution.OnError;
        set
        {
            S.Execution.OnError = value;
            Save();
        }
    }

    public ScriptCommitMode CommitMode
    {
        get => S.Execution.CommitMode;
        set
        {
            S.Execution.CommitMode = value;
            Save();
        }
    }

    public string Delimiter
    {
        get => S.Execution.Delimiter;
        set
        {
            S.Execution.Delimiter = value;
            Save();
        }
    }

    public string BatchSeparator
    {
        get => S.Execution.BatchSeparator;
        set
        {
            S.Execution.BatchSeparator = value;
            Save();
        }
    }

    public string CommandPrefix
    {
        get => S.Execution.CommandPrefix;
        set
        {
            S.Execution.CommandPrefix = value;
            Save();
        }
    }

    public bool SqlCmdMode
    {
        get => S.Execution.SqlCmdMode;
        set
        {
            S.Execution.SqlCmdMode = value;
            Save();
        }
    }

    public bool IncludeActualPlan
    {
        get => S.Execution.IncludeActualPlan;
        set
        {
            S.Execution.IncludeActualPlan = value;
            Save();
        }
    }

    public bool ClientStatistics
    {
        get => S.Execution.ClientStatistics;
        set
        {
            S.Execution.ClientStatistics = value;
            Save();
        }
    }

    public int SqlServerRowCount
    {
        get => S.Execution.SqlServerRowCount;
        set
        {
            S.Execution.SqlServerRowCount = Math.Max(0, value);
            Save();
        }
    }

    public int SqlServerTextSize
    {
        get => S.Execution.SqlServerTextSize;
        set
        {
            S.Execution.SqlServerTextSize = Math.Max(0, value);
            Save();
        }
    }

    public bool PsqlCommands
    {
        get => S.Execution.PsqlCommands;
        set
        {
            S.Execution.PsqlCommands = value;
            Save();
        }
    }

    public bool StripComments
    {
        get => S.Execution.StripComments;
        set
        {
            S.Execution.StripComments = value;
            Save();
        }
    }

    public CaretStatementMode CaretStatement
    {
        get => S.Execution.CaretStatement;
        set
        {
            S.Execution.CaretStatement = value;
            Save();
        }
    }

    public bool QuestionMarkParameters
    {
        get => S.Execution.QuestionMarkParameters;
        set
        {
            S.Execution.QuestionMarkParameters = value;
            Save();
        }
    }

    public bool DollarParameters
    {
        get => S.Execution.DollarParameters;
        set
        {
            S.Execution.DollarParameters = value;
            Save();
        }
    }

    public bool ColonParameters
    {
        get => S.Execution.ColonParameters;
        set
        {
            S.Execution.ColonParameters = value;
            Save();
        }
    }

    public bool AtParameters
    {
        get => S.Execution.AtParameters;
        set
        {
            S.Execution.AtParameters = value;
            Save();
        }
    }

    public bool ParametersInStrings
    {
        get => S.Execution.ParametersInStrings;
        set
        {
            S.Execution.ParametersInStrings = value;
            Save();
        }
    }

    public bool SingleBatch
    {
        get => S.Execution.SingleBatch;
        set
        {
            S.Execution.SingleBatch = value;
            Save();
        }
    }

    public int ProgressIntervalMs
    {
        get => S.Execution.ProgressIntervalMs;
        set
        {
            S.Execution.ProgressIntervalMs = Math.Clamp(value, 0, 60_000);
            Save();
        }
    }

    public bool ChooseStatement
    {
        get => S.Execution.ChooseStatement;
        set
        {
            S.Execution.ChooseStatement = value;
            Save();
        }
    }

    public bool ShowSentSql
    {
        get => S.Execution.ShowSentSql;
        set
        {
            S.Execution.ShowSentSql = value;
            Save();
        }
    }

    public bool ClearOutput
    {
        get => S.Execution.ClearOutput;
        set
        {
            S.Execution.ClearOutput = value;
            Save();
        }
    }

    public bool NewResultTab
    {
        get => S.Execution.NewResultTab;
        set
        {
            S.Execution.NewResultTab = value;
            Save();
        }
    }

    public OutputActivation ActivateOutput
    {
        get => S.Execution.ActivateOutput;
        set
        {
            S.Execution.ActivateOutput = value;
            Save();
        }
    }

    public WordCase KeywordCase
    {
        get => S.CodeStyle.KeywordCase;
        set
        {
            S.CodeStyle.KeywordCase = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public WordCase IdentifierCase
    {
        get => S.CodeStyle.IdentifierCase;
        set
        {
            S.CodeStyle.IdentifierCase = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public int IndentSize
    {
        get => S.CodeStyle.IndentSize;
        set
        {
            S.CodeStyle.IndentSize = Math.Clamp(value, 1, 16);
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool UseTabs
    {
        get => S.CodeStyle.UseTabs;
        set
        {
            S.CodeStyle.UseTabs = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool OneItemPerLine
    {
        get => S.CodeStyle.OneItemPerLine;
        set
        {
            S.CodeStyle.OneItemPerLine = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool LeadingCommas
    {
        get => S.CodeStyle.LeadingCommas;
        set
        {
            S.CodeStyle.LeadingCommas = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool BreakBeforeLogicalOperators
    {
        get => S.CodeStyle.BreakBeforeLogicalOperators;
        set
        {
            S.CodeStyle.BreakBeforeLogicalOperators = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool BlankLineBetweenStatements
    {
        get => S.CodeStyle.BlankLineBetweenStatements;
        set
        {
            S.CodeStyle.BlankLineBetweenStatements = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool AlignInsertValues
    {
        get => S.CodeStyle.AlignInsertValues;
        set
        {
            S.CodeStyle.AlignInsertValues = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public int AlignedValueMaxWidth
    {
        get => S.CodeStyle.AlignedValueMaxWidth;
        set
        {
            S.CodeStyle.AlignedValueMaxWidth = Math.Clamp(value, 5, 500);
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool FormatProceduralBodies
    {
        get => S.CodeStyle.FormatProceduralBodies;
        set
        {
            S.CodeStyle.FormatProceduralBodies = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool AlignDeclarations
    {
        get => S.CodeStyle.AlignDeclarations;
        set
        {
            S.CodeStyle.AlignDeclarations = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool AlignAssignments
    {
        get => S.CodeStyle.AlignAssignments;
        set
        {
            S.CodeStyle.AlignAssignments = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool ParametersOnePerLine
    {
        get => S.CodeStyle.ParametersOnePerLine;
        set
        {
            S.CodeStyle.ParametersOnePerLine = value;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public string PrimaryKeyName
    {
        get => S.CodeStyle.PrimaryKeyName;
        set
        {
            S.CodeStyle.PrimaryKeyName = value ?? string.Empty;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public string ForeignKeyName
    {
        get => S.CodeStyle.ForeignKeyName;
        set
        {
            S.CodeStyle.ForeignKeyName = value ?? string.Empty;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public string IndexName
    {
        get => S.CodeStyle.IndexName;
        set
        {
            S.CodeStyle.IndexName = value ?? string.Empty;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public string UniqueName
    {
        get => S.CodeStyle.UniqueName;
        set
        {
            S.CodeStyle.UniqueName = value ?? string.Empty;
            Save();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public bool MaskSensitiveColumns
    {
        get => S.Execution.MaskSensitiveColumns;
        set
        {
            S.Execution.MaskSensitiveColumns = value;
            Save();
        }
    }

    public string SensitiveColumns
    {
        get => S.Execution.SensitiveColumns;
        set
        {
            S.Execution.SensitiveColumns = value;
            Save();
        }
    }

    public bool ColorAreasEditorBorder
    {
        get => S.ColorAreas.EditorBorder;
        set
        {
            S.ColorAreas.EditorBorder = value;
            Save();
        }
    }

    public bool ColorAreasEditorBackground
    {
        get => S.ColorAreas.EditorBackground;
        set
        {
            S.ColorAreas.EditorBackground = value;
            Save();
        }
    }

    public bool ColorAreasToolbar
    {
        get => S.ColorAreas.Toolbar;
        set
        {
            S.ColorAreas.Toolbar = value;
            Save();
        }
    }

    public bool ColorAreasResults
    {
        get => S.ColorAreas.Results;
        set
        {
            S.ColorAreas.Results = value;
            Save();
        }
    }

    public bool ColorAreasTabs
    {
        get => S.ColorAreas.Tabs;
        set
        {
            S.ColorAreas.Tabs = value;
            Save();
        }
    }

    public bool ColorAreasStatusBar
    {
        get => S.ColorAreas.StatusBar;
        set
        {
            S.ColorAreas.StatusBar = value;
            Save();
        }
    }

    public string EditorTodoPatterns
    {
        get => S.Editor.TodoPatterns;
        set
        {
            S.Editor.TodoPatterns = value ?? string.Empty;
            Save();
        }
    }

    public bool EditorSpellCheck
    {
        get => S.Editor.SpellCheck;
        set
        {
            S.Editor.SpellCheck = value;
            Save();
        }
    }

    /// <summary>The user's dictionary, one word per line.</summary>
    public string EditorSpellingWords
    {
        get => string.Join('\n', S.Editor.SpellingWords);
        set
        {
            S.Editor.SpellingWords = [.. (value ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(w => w.ToLowerInvariant()).Distinct()];
            Save();
        }
    }

    public IReadOnlyList<CaretAnimation> CaretAnimations { get; } = Enum.GetValues<CaretAnimation>();

    public CaretAnimation EditorCaretAnimation
    {
        get => S.Editor.CaretAnimation;
        set
        {
            S.Editor.CaretAnimation = value;
            Save();
        }
    }

    public bool EditorStickyLines
    {
        get => S.Editor.StickyLines;
        set
        {
            S.Editor.StickyLines = value;
            Save();
        }
    }

    public bool EditorScrollbarLens
    {
        get => S.Editor.ScrollbarLens;
        set
        {
            S.Editor.ScrollbarLens = value;
            Save();
        }
    }

    public bool EditorScrollbarMap
    {
        get => S.Editor.ScrollbarMap;
        set
        {
            S.Editor.ScrollbarMap = value;
            Save();
        }
    }

    public bool EditorInlineResults
    {
        get => S.Editor.InlineResults;
        set
        {
            S.Editor.InlineResults = value;
            Save();
        }
    }

    public bool EditorVimMode
    {
        get => S.Editor.VimMode;
        set
        {
            S.Editor.VimMode = value;
            Save();
        }
    }

    public int EditorLocalHistoryVersions
    {
        get => S.Editor.LocalHistoryVersions;
        set
        {
            S.Editor.LocalHistoryVersions = Math.Clamp(value, 1, 1000);
            Save();
        }
    }

    // ---- Live templates -----------------------------------------------------------------------

    /// <summary>The OS file pickers (set by the settings tab).</summary>
    public Func<Services.IFileDialogs?>? Dialogs { get; set; }

    /// <summary>The built-in templates, for reference.</summary>
    public IReadOnlyList<Dude.Sql.Editing.SqlTemplate> BuiltInTemplates => Dude.Sql.Editing.SqlTemplates.BuiltIn;

    private System.Collections.ObjectModel.ObservableCollection<TemplateRow>? _templates;

    /// <summary>The user's templates, edited in place.</summary>
    public System.Collections.ObjectModel.ObservableCollection<TemplateRow> Templates => _templates ??= Rows();

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial TemplateRow? SelectedTemplate { get; set; }

    private System.Collections.ObjectModel.ObservableCollection<TemplateRow> Rows() =>
        [.. S.Templates.Select(t => new TemplateRow(t, SaveTemplates))];

    private void SaveTemplates()
    {
        S.Templates = [.. Templates.Select(r => r.ToTemplate())];
        Save();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void AddTemplate()
    {
        var row = new TemplateRow(new Dude.Sql.Editing.SqlTemplate(Localization.Loc.Instance.Format("Settings.NewTemplate", Templates.Count + 1), string.Empty, "SELECT $END$"), SaveTemplates);
        Templates.Add(row);
        SelectedTemplate = row;
        SaveTemplates();
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void RemoveTemplate()
    {
        if (SelectedTemplate is { } row)
        {
            Templates.Remove(row);
            SelectedTemplate = Templates.FirstOrDefault();
            SaveTemplates();
        }
    }

    /// <summary>Writes the user's templates to a JSON file.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public async Task ExportTemplatesAsync()
    {
        if (Dialogs?.Invoke() is { } dialogs && await dialogs.SaveFileAsync(Localization.Loc.Instance["Settings.ExportTemplates"], "templates.json").ConfigureAwait(true) is { } file)
        {
            await File.WriteAllTextAsync(file, Dude.Sql.Editing.SqlTemplates.Export(S.Templates)).ConfigureAwait(true);
        }
    }

    /// <summary>Adds the templates of a JSON file (replacing ones of the same name).</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public async Task ImportTemplatesAsync()
    {
        if (Dialogs?.Invoke() is not { } dialogs || (await dialogs.OpenFilesAsync(Localization.Loc.Instance["Settings.ImportTemplates"], false).ConfigureAwait(true)) is not [var file, ..])
        {
            return;
        }

        // A JSON file of exported templates, or a code snippet file (.snippet XML).
        var text = await File.ReadAllTextAsync(file).ConfigureAwait(true);
        var imported = text.TrimStart().StartsWith('<') ? Dude.Sql.Editing.ScriptTemplates.ImportSnippetXml(text) : Dude.Sql.Editing.SqlTemplates.Import(text);
        foreach (var template in imported)
        {
            if (Templates.FirstOrDefault(r => string.Equals(r.Name, template.Name, StringComparison.OrdinalIgnoreCase)) is { } old)
            {
                Templates.Remove(old);
            }

            Templates.Add(new TemplateRow(template, SaveTemplates));
        }

        SaveTemplates();
    }
}

/// <summary>A user template on the templates page; every change is saved.</summary>
public sealed partial class TemplateRow : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private readonly Action _changed;
    private readonly string? _dialect;

    public TemplateRow(Dude.Sql.Editing.SqlTemplate template, Action changed)
    {
        _changed = changed;
        _dialect = template.Dialect;
        Name = template.Name;
        Description = template.Description;
        Body = template.Body;
        _ready = true;
    }

    private readonly bool _ready;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string Name { get; set; }

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string Description { get; set; }

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string Body { get; set; }

    partial void OnNameChanged(string value) => Changed();

    partial void OnDescriptionChanged(string value) => Changed();

    partial void OnBodyChanged(string value) => Changed();

    private void Changed()
    {
        if (_ready)
        {
            _changed();
        }
    }

    public Dude.Sql.Editing.SqlTemplate ToTemplate() => new(Name, Description, Body) { Dialect = _dialect };
}

/// <summary>A dialect the code style page previews in, by its driver's name.</summary>
public sealed record PreviewDialect(string Name, Dude.Sdk.Dialects.SqlDialect Dialect)
{
    public override string ToString() => Name;
}

/// <summary>One query shortcut's statement in Settings (empty: the shortcut does nothing).</summary>
public sealed class QueryShortcutSlot(int number, Func<ExecutionSettings> current, Action save)
{
    private ExecutionSettings Settings => current();

    public int Number => number;

    public string Label => Localization.Loc.Instance.Format("Console.QueryShortcut", number);

    public string Text
    {
        get => number <= Settings.QueryShortcuts.Count ? Settings.QueryShortcuts[number - 1] : string.Empty;
        set
        {
            var shortcuts = Settings.QueryShortcuts;
            while (shortcuts.Count < number)
            {
                shortcuts.Add(string.Empty);
            }

            shortcuts[number - 1] = value ?? string.Empty;
            save();
        }
    }
}
