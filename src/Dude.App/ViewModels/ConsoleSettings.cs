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
public sealed class ConsoleSettingsViewModel(AppServices services) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    /// <summary>The statement the code style page formats as a preview.</summary>
    public const string Sample = "select o.id, c.name, sum(i.price) as total from sales.orders o join sales.customers c on c.id = o.customer_id " +
        "join sales.items i on i.order_id = o.id where o.total > 100 and c.name like 'A%' group by o.id, c.name order by total desc;";

    private AppSettings S => services.Settings.Current;

    private void Save() => services.Settings.Save();

    public IReadOnlyList<ErrorPolicy> ErrorPolicies { get; } = Enum.GetValues<ErrorPolicy>();

    public IReadOnlyList<ScriptCommitMode> CommitModes { get; } = Enum.GetValues<ScriptCommitMode>();

    public IReadOnlyList<CaretStatementMode> CaretModes { get; } = Enum.GetValues<CaretStatementMode>();

    public IReadOnlyList<OutputActivation> Activations { get; } = Enum.GetValues<OutputActivation>();

    public IReadOnlyList<WordCase> WordCases { get; } = Enum.GetValues<WordCase>();

    /// <summary>The sample formatted with the current code style.</summary>
    public string Preview => SqlFormatter.Format(Sample, Dude.Drivers.PostgreSql.PostgresDialect.Instance, S.CodeStyle.ToFormatOptions());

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
}
