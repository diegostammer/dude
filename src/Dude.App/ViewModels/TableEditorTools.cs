using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Export;
using Dude.Tools.Grid;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>The side panel shown next to the data editor's grid.</summary>
public enum EditorPanel
{
    None,
    Value,
    Record,
    Columns,
    Groups,
    References,
    Map,
    Filters,
    BulkUpdate,
}

/// <summary>A saved WHERE condition of a filter group, switched on and off.</summary>
public sealed partial class FilterRule(string group, string condition, Action changed) : ObservableObject
{
    public string Group => group;

    public string Condition => condition;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    public string ToggleLabel => Loc.Instance.Format("Table.RuleToggle", condition);

    public string RemoveLabel => Loc.Instance.Format("Table.RuleRemove", condition);

    partial void OnIsEnabledChanged(bool value) => changed();
}

/// <summary>A named group of filter rules, switched on and off together.</summary>
public sealed partial class FilterRuleGroup(string name, IReadOnlyList<FilterRule> rules, Action<FilterRuleGroup, bool> switchAll) : ObservableObject
{
    public string Name => name;

    public IReadOnlyList<FilterRule> Rules => rules;

    /// <summary>All rules on (true), all off (false) or some (null); setting it switches every rule (a click on a mixed group switches all on).</summary>
    public bool? IsEnabled
    {
        get => rules.All(r => r.IsEnabled) ? true : rules.Any(r => r.IsEnabled) ? null : false;
        set => switchAll(this, value != false || IsEnabled is null);
    }

    public string ToggleLabel => Loc.Instance.Format("Table.GroupToggle", name);

    internal void Refresh() => OnPropertyChanged(nameof(IsEnabled));
}

/// <summary>How the user set up one column: shown or hidden, pinned to the left, its display format, heatmap and wrapping.</summary>
public sealed partial class ColumnSetting(ColumnInfo column, Action<ColumnSetting, bool> changed, bool wrap = false) : ObservableObject
{
    public ColumnInfo Column => column;

    public string Name => column.Name;

    public string TypeName => column.TypeName;

    /// <summary>The display formats that fit the column's type.</summary>
    public IReadOnlyList<DisplayFormat> Formats { get; } = ValueDisplay.FormatsFor(column.ClrType, column.TypeName);

    public bool HasFormats => Formats.Count > 1;

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    [ObservableProperty]
    public partial DisplayFormat Format { get; set; }

    [ObservableProperty]
    public partial bool Heatmap { get; set; }

    /// <summary>The column's text wraps and rows grow to show it.</summary>
    [ObservableProperty]
    public partial bool Wrap { get; set; } = wrap;

    public string WrapLabel => Loc.Instance.Format("Table.WrapColumn", Name);

    /// <summary>Text columns: the language their values are highlighted as in the value panel.</summary>
    [ObservableProperty]
    public partial Tools.Values.CodeLanguage Language { get; set; }

    public bool HasLanguages => column.ClrType == typeof(string);

    public static IReadOnlyList<Tools.Values.CodeLanguage> Languages => ValuePanelViewModel.Languages;

    public string LanguageLabel => Loc.Instance.Format("Table.LanguageColumn", Name);

    /// <summary>What the server says about the column: type, size, NULLs allowed, key, generated.</summary>
    public string Details => string.Join(" · ", new[]
    {
        column.TypeName,
        column.Length is { } length and > 0 ? Loc.Instance.Format("Table.MetaLength", length) : null,
        column.Precision is { } precision and > 0 ? Loc.Instance.Format("Table.MetaPrecision", precision, column.Scale ?? 0) : null,
        column.IsNullable switch { false => Loc.Instance["Table.MetaNotNull"], true => Loc.Instance["Table.MetaNullable"], null => null },
        column.IsKey ? Loc.Instance["Table.MetaKey"] : null,
        column.IsGenerated ? Loc.Instance["Table.MetaGenerated"] : null,
    }.OfType<string>());

    public string ShowLabel => Loc.Instance.Format("Table.ShowColumn", Name);

    public string PinLabel => Loc.Instance.Format("Table.PinColumn", Name);

    public string FormatLabel => Loc.Instance.Format("Table.FormatColumn", Name);

    public string HeatmapLabel => Loc.Instance.Format("Table.HeatmapColumn", Name);

    public string MoveUpLabel => Loc.Instance.Format("Table.MoveUp", Name);

    public string MoveDownLabel => Loc.Instance.Format("Table.MoveDown", Name);

    partial void OnIsVisibleChanged(bool value) => changed(this, true);

    partial void OnIsPinnedChanged(bool value) => changed(this, true);

    partial void OnFormatChanged(DisplayFormat value) => changed(this, false);

    partial void OnHeatmapChanged(bool value) => changed(this, false);

    partial void OnWrapChanged(bool value) => changed(this, true);
}

/// <summary>A group of the loaded rows, as the groups panel shows it.</summary>
public sealed record GroupLine(object? Key, string Value, int Count, string Sum, string Average, string Min, string Max)
{
    public string ShowLabel => Loc.Instance.Format("Table.ShowGroupNamed", Value);

    public string RangeText => Loc.Instance.Format("Table.GroupRange", Min, Max);
}

/// <summary>A value a foreign-key column may take, with the referenced row's label.</summary>
public sealed record LookupItem(object? Value, string Label)
{
    public string UseLabel => Loc.Instance.Format("Value.UseValue", Label);
}

/// <summary>A shape on the map, and whether it belongs to the current row.</summary>
public sealed record MapShape(Dude.Tools.Values.Shape Shape, bool IsCurrent);

/// <summary>A table that refers to this one through a foreign key: the detail grid can show its rows of the selected row.</summary>
public sealed record DetailLink(TableRef Table, IReadOnlyList<string> Columns, IReadOnlyList<string> ReferencedColumns)
{
    public string Label => $"{Table.Name} ({string.Join(", ", Columns)})";

    public override string ToString() => Label;
}

/// <summary>A row of the transposed view: a column and its values in the loaded rows.</summary>
public sealed record TransposedRow(string Column, IReadOnlyList<string> Values);

/// <summary>A related row set of the current row: its parent through a foreign key, or the rows of a child table.</summary>
public sealed record ReferenceLink(string Label, TableRef Table, string Where, bool IsParent, IReadOnlyList<string> Columns);

/// <summary>The data editor's client-side tools: columns, local filters, find, groups, heatmaps, references, auto-refresh.</summary>
public sealed partial class TableEditorViewModel
{
    /// <summary>Intervals offered for auto-refresh, in seconds (0 = off).</summary>
    public static IReadOnlyList<int> RefreshIntervals { get; } = [0, 5, 10, 30, 60];

    private readonly Dictionary<int, string> _columnFilters = [];
    private Dictionary<int, Func<object?, double?>> _heat = [];
    private DispatcherTimer? _timer;

    public ValuePanelViewModel Value { get; }

    public ObservableCollection<ColumnSetting> ColumnSettings { get; } = [];

    /// <summary>Columns as shown: pinned first, then in the user's order, hidden ones left out.</summary>
    public IReadOnlyList<ColumnInfo> VisibleColumns =>
        [.. ColumnSettings.Where(s => s.IsVisible && s.IsPinned).Concat(ColumnSettings.Where(s => s.IsVisible && !s.IsPinned)).Select(s => s.Column)];

    public int PinnedCount => ColumnSettings.Count(s => s.IsVisible && s.IsPinned);

    public int HiddenCount => ColumnSettings.Count(s => !s.IsVisible);

    /// <summary>"2 hidden columns", or null.</summary>
    public string? HiddenText => HiddenCount == 0 ? null : Loc.Instance.Format("Table.HiddenColumns", HiddenCount);

    internal GridLook Look { get; private set; } = new();

    private void InitTools()
    {
        var culture = CultureInfo.CurrentCulture;
        Look = new GridLook
        {
            Format = (ordinal, value) => _masked.Contains(ordinal) ? Core.Connections.ColumnMasking.Mask
                : SettingOf(ordinal) is { Format: not DisplayFormat.Default } s ? ValueDisplay.Format(value, s.Format, culture) : null,
            Background = (row, ordinal) => _heat.TryGetValue(ordinal, out var scale) && scale(row.Values[ordinal]) is { } position ? Heatmap.Color(position)
                : row.Values[ordinal] is { } value && CurrentColumn == ordinal && CurrentRow is { } current && current.Row != row && Equals(value, current.Row.Values[ordinal]) ? Occurrence : null,
            Text = ProfileText,
        };
    }

    /// <summary>Ordinals of columns whose values are hidden (their names look sensitive) until revealed.</summary>
    private readonly HashSet<int> _masked = [];

    /// <summary>True when a column's values are hidden.</summary>
    public bool IsMasked(int ordinal) => _masked.Contains(ordinal);

    /// <summary>Row values with the hidden columns' values replaced by the mask (copies, exports).</summary>
    internal object?[] Masked(object?[] values) => _masked.Count == 0 ? values : [.. values.Select((v, i) => _masked.Contains(i) ? Core.Connections.ColumnMasking.Mask : v)];

    /// <summary>Shows the values of the current cell's column.</summary>
    public void RevealCurrentColumn()
    {
        if (CurrentColumn is { } ordinal && _masked.Remove(ordinal))
        {
            RefreshTools();
            Value.Refresh();
        }
    }

    /// <summary>Background of cells holding the same value as the current cell (in its column).</summary>
    public const string Occurrence = "#40E3B341";

    /// <summary>A text column's loaded values, offered while typing in its cells.</summary>
    public IEnumerable<string> SuggestionsFor(int ordinal) => Rows.Select(r => r.Row.Values[ordinal]).OfType<string>().Distinct().Order(StringComparer.CurrentCulture).Take(500);

    /// <summary>The language a column's values are highlighted as (None: detected from the value).</summary>
    public Tools.Values.CodeLanguage LanguageOf(int ordinal) => SettingOf(ordinal)?.Language ?? Tools.Values.CodeLanguage.None;

    private ColumnSetting? SettingOf(int ordinal) => ColumnSettings.FirstOrDefault(s => s.Column.Ordinal == ordinal);

    private void ResetColumnSettings()
    {
        ColumnSettings.Clear();
        foreach (var column in Columns)
        {
            ColumnSettings.Add(new ColumnSetting(column, OnColumnSettingChanged, Appearance.WrapCellText));
        }

        GroupColumn = null;
        GroupValueColumn = null;
        _columnFilters.Clear();
        _masked.Clear();
        var execution = _services.Settings.Current.Execution;
        if (execution.MaskSensitiveColumns)
        {
            _masked.UnionWith(Columns.Where(c => Core.Connections.ColumnMasking.IsSensitive(c.Name, execution.SensitiveColumns)).Select(c => c.Ordinal));
        }

        OnPropertyChanged(nameof(VisibleColumns));
        OnPropertyChanged(nameof(HiddenText));
        OnPropertyChanged(nameof(LocalFilterText));
        LoadSavedViews();
        LoadDetailLinks();
    }

    private void OnColumnSettingChanged(ColumnSetting setting, bool layout)
    {
        if (layout)
        {
            OnPropertyChanged(nameof(VisibleColumns));
            OnPropertyChanged(nameof(HiddenText));
            ColumnsChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            RefreshTools();
        }
    }

    /// <summary>Moves a column up or down in the column manager (and the grid).</summary>
    [RelayCommand]
    public void MoveColumnUp(ColumnSetting? setting) => MoveColumn(setting, -1);

    [RelayCommand]
    public void MoveColumnDown(ColumnSetting? setting) => MoveColumn(setting, 1);

    private void MoveColumn(ColumnSetting? setting, int delta)
    {
        var index = setting is null ? -1 : ColumnSettings.IndexOf(setting);
        if (index >= 0 && index + delta >= 0 && index + delta < ColumnSettings.Count)
        {
            ColumnSettings.Move(index, index + delta);
            OnColumnSettingChanged(setting!, true);
        }
    }

    /// <summary>Moves a column to another place (the grid's header was dragged).</summary>
    public void MoveColumn(string name, int visibleIndex)
    {
        var visible = VisibleColumns;
        if (ColumnSettings.FirstOrDefault(s => s.Name == name) is not { } setting || visibleIndex < 0 || visibleIndex >= visible.Count)
        {
            return;
        }

        var target = ColumnSettings.First(s => s.Column == visible[visibleIndex]);
        ColumnSettings.Move(ColumnSettings.IndexOf(setting), ColumnSettings.IndexOf(target));
        OnPropertyChanged(nameof(VisibleColumns));
    }

    [RelayCommand]
    public void ShowAllColumns()
    {
        foreach (var setting in ColumnSettings)
        {
            setting.IsVisible = true;
        }
    }

    /// <summary>Hides the column of the current cell.</summary>
    public void HideCurrentColumn()
    {
        if (CurrentColumn is { } ordinal && SettingOf(ordinal) is { } setting && VisibleColumns.Count > 1)
        {
            setting.IsVisible = false;
        }
    }

    /// <summary>Pins (or unpins) the column of the current cell to the left.</summary>
    public void TogglePinCurrentColumn()
    {
        if (CurrentColumn is { } ordinal && SettingOf(ordinal) is { } setting)
        {
            setting.IsPinned = !setting.IsPinned;
        }
    }

    /// <summary>Turns the heatmap of the current cell's column on or off.</summary>
    public void ToggleHeatmapCurrentColumn()
    {
        if (CurrentColumn is { } ordinal && SettingOf(ordinal) is { } setting)
        {
            setting.Heatmap = !setting.Heatmap;
        }
    }

    /// <summary>Wraps the text of the current cell's column, or stops wrapping it.</summary>
    public void ToggleWrapCurrentColumn()
    {
        if (CurrentColumn is { } ordinal && SettingOf(ordinal) is { } setting)
        {
            setting.Wrap = !setting.Wrap;
        }
    }

    /// <summary>Some shown column wraps: rows grow to their text.</summary>
    public bool WrapsAny => ColumnSettings.Any(s => s.Wrap && s.IsVisible);

    /// <summary>Whether the column with this ordinal wraps.</summary>
    public bool Wraps(int ordinal) => SettingOf(ordinal)?.Wrap == true;

    /// <summary>Asks the view to size columns: fit them to the window, or back to their automatic width.</summary>
    public event EventHandler<bool>? FitColumnsRequested;

    [RelayCommand]
    public void FitColumns() => FitColumnsRequested?.Invoke(this, true);

    [RelayCommand]
    public void ResetColumnWidths() => FitColumnsRequested?.Invoke(this, false);

    /// <summary>The ordinal of the current cell's column, or null.</summary>
    public int? CurrentColumn => SelectedCells is [var (_, column), ..] ? column : null;

    /// <summary>The current row: the first selected one.</summary>
    public GridRow? CurrentRow => SelectedCells is [var (row, _), ..] ? row : SelectedRows.FirstOrDefault();

    /// <summary>Recomputes what depends on the loaded values: heatmaps, groups, the transposed view.</summary>
    private void RefreshTools()
    {
        var rows = Buffer?.Rows ?? [];
        _heat = ColumnSettings.Where(s => s.Heatmap).ToDictionary(s => s.Column.Ordinal, s => Heatmap.Scale(rows.Select(r => r.Values[s.Column.Ordinal])));
        foreach (var row in Rows)
        {
            row.Refresh();
        }

        RefreshGroups();
        RefreshTransposed();
        RefreshReferences();
    }

    // ---- Side panel ------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValuePanelOpen), nameof(IsRecordOpen), nameof(IsColumnsOpen), nameof(IsGroupsOpen), nameof(IsReferencesOpen), nameof(IsMapOpen), nameof(IsFiltersOpen), nameof(IsBulkUpdateOpen), nameof(IsPanelOpen))]
    public partial EditorPanel Panel { get; set; }

    public bool IsPanelOpen => Panel != EditorPanel.None;

    public bool IsValuePanelOpen
    {
        get => Panel == EditorPanel.Value;
        set => TogglePanel(EditorPanel.Value, value);
    }

    public bool IsRecordOpen
    {
        get => Panel == EditorPanel.Record;
        set => TogglePanel(EditorPanel.Record, value);
    }

    public bool IsColumnsOpen
    {
        get => Panel == EditorPanel.Columns;
        set => TogglePanel(EditorPanel.Columns, value);
    }

    public bool IsGroupsOpen
    {
        get => Panel == EditorPanel.Groups;
        set => TogglePanel(EditorPanel.Groups, value);
    }

    public bool IsMapOpen
    {
        get => Panel == EditorPanel.Map;
        set => TogglePanel(EditorPanel.Map, value);
    }

    public bool IsFiltersOpen
    {
        get => Panel == EditorPanel.Filters;
        set => TogglePanel(EditorPanel.Filters, value);
    }

    // ---- Filter groups ---------------------------------------------------------------------------

    private readonly List<FilterRule> _rules = [];

    /// <summary>Saved WHERE conditions by group; the enabled ones are added to the WHERE text.</summary>
    public ObservableCollection<FilterRuleGroup> FilterGroups { get; } = [];

    /// <summary>The enabled rules joined with AND, or null.</summary>
    internal string? RulesWhere => TableDataSql.And([.. _rules.Where(r => r.IsEnabled).Select(r => r.Condition)]);

    private bool _switching;

    /// <summary>Saves the WHERE text as a rule of a group (asked for), clears the box and reads again with the rule on.</summary>
    [RelayCommand]
    public async Task SaveFilterRuleAsync()
    {
        if (Where.Trim().Length == 0
            || await Ask("Table.RuleGroupPrompt", _rules.LastOrDefault()?.Group ?? Loc.Instance["Table.RuleGroupDefault"], typed => _rules.Select(r => r.Group).Distinct()).ConfigureAwait(true) is not { } group
            || group.Trim().Length == 0)
        {
            return;
        }

        _rules.Add(new FilterRule(group.Trim(), Where.Trim(), OnRuleSwitched));
        Where = string.Empty;
        RebuildFilterGroups();
        await ReloadAsync().ConfigureAwait(true);
    }

    /// <summary>Deletes a rule (its group goes when it is empty).</summary>
    [RelayCommand]
    public async Task RemoveFilterRuleAsync(FilterRule rule)
    {
        _rules.Remove(rule);
        RebuildFilterGroups();
        await ReloadAsync().ConfigureAwait(true);
    }

    /// <summary>Switches every rule of a group, then reads once.</summary>
    private async void SwitchGroup(FilterRuleGroup group, bool on)
    {
        _switching = true;
        foreach (var rule in group.Rules)
        {
            rule.IsEnabled = on;
        }

        _switching = false;
        await ReloadAsync().ConfigureAwait(true);
    }

    private void RebuildFilterGroups()
    {
        FilterGroups.Clear();
        foreach (var group in _rules.GroupBy(r => r.Group))
        {
            FilterGroups.Add(new FilterRuleGroup(group.Key, [.. group], SwitchGroup));
        }

        OnPropertyChanged(nameof(RulesText));
    }

    private async void OnRuleSwitched()
    {
        foreach (var group in FilterGroups)
        {
            group.Refresh();
        }

        OnPropertyChanged(nameof(RulesText));
        if (!_switching)
        {
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>"2 of 3 filter rules on" under the WHERE box, or null without rules.</summary>
    public string? RulesText => _rules.Count == 0 ? null : Loc.Instance.Format("Table.RulesOn", _rules.Count(r => r.IsEnabled), _rules.Count);

    public bool IsReferencesOpen
    {
        get => Panel == EditorPanel.References;
        set => TogglePanel(EditorPanel.References, value);
    }

    private void TogglePanel(EditorPanel panel, bool open)
    {
        if (open)
        {
            Panel = panel;
        }
        else if (Panel == panel)
        {
            Panel = EditorPanel.None;
        }
    }

    [RelayCommand]
    public void ClosePanel() => Panel = EditorPanel.None;

    partial void OnPanelChanged(EditorPanel value)
    {
        Value.Refresh();
        RefreshGroups();
        RefreshReferences();
        RefreshMap();
    }

    // ---- Map -------------------------------------------------------------------------------------

    /// <summary>The spatial values of the current column in the loaded rows; the current row's are marked.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<MapShape> MapShapes { get; private set; } = [];

    /// <summary>What the map shows: "column · n shapes", or that the column holds no spatial values.</summary>
    [ObservableProperty]
    public partial string? MapText { get; private set; }

    /// <summary>Raised with a map tab of the chosen rows.</summary>
    public event EventHandler<GeoMapViewModel>? MapRequested;

    /// <summary>
    /// Opens the selected rows (all shown rows when none is selected) on a map in a new tab: the current column's
    /// spatial values, else the first spatial column's, else points from latitude and longitude columns.
    /// </summary>
    public void ShowOnMap()
    {
        IReadOnlyList<GridRow> rows = SelectedRows.Count > 0 ? SelectedRows : [.. Rows];
        var columns = VisibleColumns;
        var spatial = CurrentColumn is { } current && rows.Any(r => Dude.Tools.Values.Geometry.Parse(r.Row.Values[current]) is { Count: > 0 })
            ? current
            : columns.FirstOrDefault(Dude.Tools.Values.GeoColumns.IsSpatial)?.Ordinal;
        Func<GridRow, IReadOnlyList<Dude.Tools.Values.Shape>> shapesOf;
        string from;
        if (spatial is { } ordinal)
        {
            shapesOf = r => Dude.Tools.Values.Geometry.Parse(r.Row.Values[ordinal]) ?? [];
            from = Columns.First(c => c.Ordinal == ordinal).Name;
        }
        else if (Dude.Tools.Values.GeoColumns.LatitudeLongitude(columns) is var (latitude, longitude))
        {
            shapesOf = r => Dude.Tools.Values.GeoColumns.Point(r.Row.Values[latitude], r.Row.Values[longitude]) is { } point ? [point] : [];
            from = $"{Columns.First(c => c.Ordinal == latitude).Name}, {Columns.First(c => c.Ordinal == longitude).Name}";
        }
        else
        {
            Status = Loc.Instance["Table.MapNothing"];
            StatusIsError = true;
            return;
        }

        var features = rows.Select(r => new GeoFeature(shapesOf(r), [.. columns.Select(c => $"{c.Name}: {r.Display[c.Ordinal]}")])).Where(f => f.Shapes.Count > 0).ToList();
        MapRequested?.Invoke(this, new GeoMapViewModel(Loc.Instance.Format("Map.Title", Title), Loc.Instance.Format("Map.Description", features.Count, rows.Count, from), features, _services));
    }

    private void RefreshMap()
    {
        if (Panel != EditorPanel.Map || CurrentColumn is not { } ordinal)
        {
            MapShapes = [];
            MapText = Loc.Instance["Table.MapNoColumn"];
            return;
        }

        var current = CurrentRow;
        MapShapes = [.. Rows.SelectMany(r => (Dude.Tools.Values.Geometry.Parse(r.Row.Values[ordinal]) ?? []).Select(s => new MapShape(s, r == current)))];
        MapText = MapShapes.Count == 0
            ? Loc.Instance["Table.MapNone"]
            : Loc.Instance.Format("Table.MapCount", Columns.First(c => c.Ordinal == ordinal).Name, MapShapes.Count);
    }

    // ---- Local filters -------------------------------------------------------------------------

    /// <summary>Text any cell of a shown row contains (filters the loaded rows, no query).</summary>
    [ObservableProperty]
    public partial string QuickFilter { get; set; } = string.Empty;

    partial void OnQuickFilterChanged(string value) => ApplyLocalFilters();

    public bool HasLocalFilters => _columnFilters.Count > 0 || QuickFilter.Length > 0;

    /// <summary>"name: ~ada · price: &gt;10", or null.</summary>
    public string? LocalFilterText => _columnFilters.Count == 0 || Buffer is null
        ? null
        : string.Join(" · ", _columnFilters.Select(f => $"{Buffer.Columns[f.Key].Name}: {f.Value}"));

    private bool Shown(EditRow row) =>
        row.State == RowState.Inserted || (LocalFilter.Matches(row.Values, ShownText, QuickFilter, _columnFilters) && FindMatches(row));

    private string ShownText(object? value) => GridRow.Text(value, CultureInfo.CurrentCulture);

    /// <summary>Asks for a condition on the current column and hides loaded rows that do not meet it.</summary>
    public async Task FilterColumnLocallyAsync()
    {
        if (CurrentColumn is not { } column)
        {
            return;
        }

        if (await Ask("Table.LocalFilterPrompt", _columnFilters.GetValueOrDefault(column) ?? string.Empty).ConfigureAwait(true) is { } condition)
        {
            if (condition.Trim().Length == 0)
            {
                _columnFilters.Remove(column);
            }
            else
            {
                _columnFilters[column] = condition.Trim();
            }

            ApplyLocalFilters();
        }
    }

    [RelayCommand]
    public void ClearLocalFilters()
    {
        _columnFilters.Clear();
        QuickFilter = string.Empty;
        ApplyLocalFilters();
    }

    private void ApplyLocalFilters()
    {
        if (Buffer is not null)
        {
            RebuildRows();
        }

        OnPropertyChanged(nameof(HasLocalFilters));
        OnPropertyChanged(nameof(LocalFilterText));
        RefreshGroups();
        RefreshTransposed();
    }

    // ---- Find and go to row ------------------------------------------------------------------

    [ObservableProperty]
    public partial bool IsFindOpen { get; set; }

    [ObservableProperty]
    public partial string FindText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? FindStatus { get; set; }

    /// <summary>Asks the view to select and show a cell (a find match, a row to go to).</summary>
    public event EventHandler<(GridRow Row, int Column)>? CellRequested;

    [RelayCommand]
    public void OpenFind() => IsFindOpen = true;

    [RelayCommand]
    public void CloseFind()
    {
        IsFindOpen = false;
        FindStatus = null;
    }

    /// <summary>The find compares case.</summary>
    [ObservableProperty]
    public partial bool FindMatchCase { get; set; }

    /// <summary>The find matches whole words only.</summary>
    [ObservableProperty]
    public partial bool FindWholeWord { get; set; }

    /// <summary>The find text is a regular expression.</summary>
    [ObservableProperty]
    public partial bool FindRegex { get; set; }

    /// <summary>The find (and Replace all) stays in the cells selected when this was switched on.</summary>
    [ObservableProperty]
    public partial bool FindInSelection { get; set; }

    /// <summary>Only rows with a match are shown.</summary>
    [ObservableProperty]
    public partial bool FindFilterRows { get; set; }

    /// <summary>What replaces a match.</summary>
    [ObservableProperty]
    public partial string ReplaceText { get; set; } = string.Empty;

    /// <summary>Earlier finds of this grid, newest first.</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> FindHistory { get; } = [];

    /// <summary>An earlier find picked from the history: it becomes the find text.</summary>
    [ObservableProperty]
    public partial string? FindHistoryChoice { get; set; }

    partial void OnFindHistoryChoiceChanged(string? value)
    {
        if (value is not null)
        {
            FindText = value;
        }
    }

    private HashSet<(GridRow Row, int Column)> _findScope = [];

    partial void OnFindInSelectionChanged(bool value) => _findScope = value ? [.. SelectedCells] : [];

    partial void OnFindFilterRowsChanged(bool value) => ApplyLocalFilters();

    partial void OnFindTextChanged(string value)
    {
        if (FindFilterRows)
        {
            ApplyLocalFilters();
        }
    }

    partial void OnFindMatchCaseChanged(bool value) => OnFindTextChanged(FindText);

    partial void OnFindWholeWordChanged(bool value) => OnFindTextChanged(FindText);

    partial void OnFindRegexChanged(bool value) => OnFindTextChanged(FindText);

    private GridFindOptions FindOptions => new(FindMatchCase, FindWholeWord, FindRegex);

    /// <summary>A row has a match in one of its shown columns (rows hidden by the find's filter have none).</summary>
    private bool FindMatches(EditRow row) =>
        !FindFilterRows || FindText.Length == 0 || GridFind.Pattern(FindText, FindOptions) is not { } pattern
        || VisibleColumns.Any(c => row.Values[c.Ordinal] is { } value && pattern.IsMatch(ShownText(value)));

    [RelayCommand]
    public void FindNext() => Find(forward: true);

    [RelayCommand]
    public void FindPrevious() => Find(forward: false);

    private void Find(bool forward)
    {
        if (FindText.Length > 0)
        {
            FindHistory.Remove(FindText);
            FindHistory.Insert(0, FindText);
        }

        var columns = VisibleColumns.Select(c => c.Ordinal).ToList();
        var rows = Rows.ToList();
        (int, int)? from = CurrentRow is { } current && CurrentColumn is { } column && rows.IndexOf(current) is >= 0 and var index && columns.IndexOf(column) is >= 0 and var at
            ? (index, at)
            : null;
        if (GridFind.Pattern(FindText, FindOptions) is null)
        {
            FindStatus = Loc.Instance["Table.BadPattern"];
            return;
        }

        Func<int, int, bool>? scope = FindInSelection ? (r, c) => _findScope.Contains((rows[r], c)) : null;
        var match = GridFind.Next([.. rows.Select(r => (IReadOnlyList<object?>)r.Row.Values)], columns, ShownText, FindText, from, forward, FindOptions, scope);
        if (match is { } found)
        {
            FindStatus = null;
            CellRequested?.Invoke(this, (rows[found.Row], columns[found.Column]));
        }
        else
        {
            FindStatus = Loc.Instance["Table.NoMatch"];
        }
    }

    /// <summary>Replaces the matches in the selected cell (or cells), then finds the next one.</summary>
    [RelayCommand]
    public void Replace()
    {
        if (Guard() && FindText.Length > 0 && GridFind.Pattern(FindText, FindOptions) is { } pattern)
        {
            ReplaceIn(Matching(SelectedCells, pattern), pattern);
        }

        Find(forward: true);
    }

    /// <summary>Replaces every match in the shown rows (or in the selection the find keeps to); the changes wait for Submit.</summary>
    [RelayCommand]
    public void ReplaceAll()
    {
        if (!Guard() || FindText.Length == 0)
        {
            return;
        }

        if (GridFind.Pattern(FindText, FindOptions) is not { } pattern)
        {
            FindStatus = Loc.Instance["Table.BadPattern"];
            return;
        }

        var cells = Matching(
            from row in Rows.ToList()
            from column in VisibleColumns.Select(c => c.Ordinal)
            where !FindInSelection || _findScope.Contains((row, column))
            select (row, column),
            pattern);
        ReplaceIn(cells, pattern);
        FindStatus = Loc.Instance.Format("Table.Replaced", cells.Count);
    }

    /// <summary>The cells whose shown text has a match, with that text.</summary>
    private List<(GridRow Row, int Column, string Text)> Matching(IEnumerable<(GridRow Row, int Column)> cells, System.Text.RegularExpressions.Regex pattern) =>
        [.. from cell in cells
            let value = cell.Row.Row.Values[cell.Column]
            where value is not null && pattern.IsMatch(ShownText(value))
            select (cell.Row, cell.Column, ShownText(value))];

    private void ReplaceIn(List<(GridRow Row, int Column, string Text)> cells, System.Text.RegularExpressions.Regex pattern)
    {
        foreach (var (row, column, text) in cells)
        {
            Buffer!.SetValue(row.Row, column, GridFind.Replace(text, pattern, ReplaceText, FindOptions));
        }
    }

    /// <summary>Asks for a row number (counted over the whole result) and shows that row, loading its page when needed.</summary>
    [RelayCommand]
    public async Task GoToRowAsync()
    {
        if (await Ask("Table.GoToRowPrompt", (Offset + 1).ToString(CultureInfo.CurrentCulture)).ConfigureAwait(true) is not { } text)
        {
            return;
        }

        if (!long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var number) || number < 1)
        {
            Status = Loc.Instance["Table.BadRowNumber"];
            StatusIsError = true;
            return;
        }

        if (PageSize > 0 && (number <= Offset || number > Offset + PageSize))
        {
            await GoAsync(() => Offset = (number - 1) / PageSize * PageSize).ConfigureAwait(true);
        }

        var unchanged = Buffer?.Rows.Where(r => r.State != RowState.Inserted).ToList() ?? [];
        var index = (int)(number - 1 - Offset);
        if (index >= unchanged.Count || Rows.FirstOrDefault(r => r.Row == unchanged[index]) is not { } row)
        {
            Status = Loc.Instance["Table.BadRowNumber"];
            StatusIsError = true;
            return;
        }

        CellRequested?.Invoke(this, (row, CurrentColumn ?? VisibleColumns[0].Ordinal));
    }

    // ---- Groups --------------------------------------------------------------------------------

    /// <summary>The column the groups panel groups by.</summary>
    [ObservableProperty]
    public partial ColumnInfo? GroupColumn { get; set; }

    /// <summary>The column whose sum, average, minimum and maximum each group shows (null: the grouped column).</summary>
    [ObservableProperty]
    public partial ColumnInfo? GroupValueColumn { get; set; }

    [ObservableProperty]
    public partial bool DuplicatesOnly { get; set; }

    public ObservableCollection<GroupLine> Groups { get; } = [];

    partial void OnGroupColumnChanged(ColumnInfo? value) => RefreshGroups();

    partial void OnGroupValueColumnChanged(ColumnInfo? value) => RefreshGroups();

    partial void OnDuplicatesOnlyChanged(bool value) => RefreshGroups();

    /// <summary>Groups the loaded rows by the current cell's column and opens the groups panel.</summary>
    public void GroupByCurrentColumn()
    {
        if (CurrentColumn is { } ordinal)
        {
            GroupColumn = Columns.First(c => c.Ordinal == ordinal);
            Panel = EditorPanel.Groups;
        }
    }

    private void RefreshGroups()
    {
        Groups.Clear();
        if (GroupColumn is not { } key || Panel != EditorPanel.Groups)
        {
            return;
        }

        string Text(object? value) => value is null ? string.Empty : GridRow.Text(value, CultureInfo.CurrentCulture);
        foreach (var group in Grouping.Of(Rows.Select(r => (IReadOnlyList<object?>)r.Row.Values), key.Ordinal, GroupValueColumn?.Ordinal, DuplicatesOnly))
        {
            Groups.Add(new GroupLine(group.Key, GridRow.Text(group.Key, CultureInfo.CurrentCulture), group.Count, Text(group.Sum), Text(group.Average is { } a ? Math.Round(a, 4) : null), Text(group.Min), Text(group.Max)));
        }
    }

    /// <summary>Keeps only the loaded rows of a group (a local filter on the grouped column).</summary>
    [RelayCommand]
    public void ShowGroup(GroupLine? group)
    {
        if (group is not null && GroupColumn is { } key)
        {
            _columnFilters[key.Ordinal] = group.Key is null ? "NULL" : "=" + group.Value;
            ApplyLocalFilters();
        }
    }

    // ---- Transposed view ----------------------------------------------------------------------

    /// <summary>Shows rows as columns (one line per column), for wide tables.</summary>
    [ObservableProperty]
    public partial bool IsTransposed { get; set; }

    public const int TransposedRowLimit = 100;

    public ObservableCollection<TransposedRow> TransposedRows { get; } = [];

    partial void OnIsTransposedChanged(bool value)
    {
        RefreshTransposed();
        OnPropertyChanged(nameof(ShowsGrid));
        OnPropertyChanged(nameof(ShowsRecord));
    }

    /// <summary>The grid is shown (not the record or text view).</summary>
    public bool ShowsGrid => !IsTransposed && !IsTextView;

    /// <summary>The record (transposed) view is shown.</summary>
    public bool ShowsRecord => IsTransposed && !IsTextView;

    private void RefreshTransposed()
    {
        TransposedRows.Clear();
        if (!IsTransposed)
        {
            return;
        }

        var rows = Rows.Take(TransposedRowLimit).ToList();
        foreach (var column in VisibleColumns)
        {
            TransposedRows.Add(new TransposedRow(column.Name, [.. rows.Select(r => r.Display[column.Ordinal])]));
        }
    }

    // ---- References -----------------------------------------------------------------------------

    public ObservableCollection<ReferenceLink> References { get; } = [];

    private void RefreshReferences()
    {
        References.Clear();
        if (Panel != EditorPanel.References || CurrentRow is not { } row || Buffer is not { } buffer)
        {
            return;
        }

        foreach (var link in Links(row, buffer))
        {
            References.Add(link);
        }
    }

    /// <summary>The parents (through this table's foreign keys) and children (other tables' foreign keys to it) of a row.</summary>
    private IEnumerable<ReferenceLink> Links(GridRow row, EditBuffer buffer)
    {
        object? ValueOf(string column) => buffer.Columns.FirstOrDefault(c => c.Name == column) is { } c ? row.Row.Values[c.Ordinal] : null;
        string? Condition(IReadOnlyList<string> targets, IReadOnlyList<string> sources)
        {
            var values = sources.Select(ValueOf).ToList();
            return values.Any(v => v is null) ? null : TableDataSql.And([.. targets.Select((t, i) => TableDataSql.EqualTo(t, values[i], Dialect))]);
        }

        foreach (var key in _model?.ChildrenOf(ObjectKind.ForeignKey).Select(k => k.Key).OfType<KeyDetails>() ?? [])
        {
            if (key.ReferencedTable is { } table && Condition(key.ReferencedColumns, key.Columns) is { } where)
            {
                yield return new ReferenceLink(Loc.Instance.Format("Table.ParentLink", table, where), new TableRef(key.ReferencedSchema, table), where, true, key.Columns);
            }
        }

        foreach (var child in _root?.Descendants().Where(o => o.Kind == ObjectKind.ForeignKey && o.Key?.ReferencedTable == Table.Name && o.Key.ReferencedSchema == Table.Schema) ?? [])
        {
            // A foreign key is a table's, in a schema (the detail links read the same keys so when the rows load).
            var owner = child.Ancestor(ObjectKind.Table)!;
            if (Condition(child.Key!.Columns, child.Key.ReferencedColumns) is { } where)
            {
                yield return new ReferenceLink(Loc.Instance.Format("Table.ChildLink", owner.Name, where), new TableRef(owner.Ancestor(ObjectKind.Schema)!.Name, owner.Name), where, false, child.Key.Columns);
            }
        }
    }

    // ---- Master/detail -------------------------------------------------------------------------

    /// <summary>Tables whose foreign keys refer to this one (from the metadata).</summary>
    public ObservableCollection<DetailLink> DetailLinks { get; } = [];

    /// <summary>Shows the detail grid under the table.</summary>
    [ObservableProperty]
    public partial bool IsDetailOpen { get; set; }

    /// <summary>The referencing table whose rows the detail grid shows.</summary>
    [ObservableProperty]
    public partial DetailLink? DetailLink { get; set; }

    /// <summary>The detail grid: a data editor of the referencing table, filtered to the selected row's children.</summary>
    [ObservableProperty]
    public partial TableEditorViewModel? Detail { get; private set; }

    public bool HasDetailLinks => DetailLinks.Count > 0;

    private void LoadDetailLinks()
    {
        DetailLinks.Clear();
        foreach (var key in _root?.Descendants().Where(o => o.Kind == ObjectKind.ForeignKey && o.Key?.ReferencedTable == Table.Name && o.Key.ReferencedSchema == Table.Schema) ?? [])
        {
            var owner = key.Ancestor(ObjectKind.Table)!;
            DetailLinks.Add(new DetailLink(new TableRef(owner.Ancestor(ObjectKind.Schema)!.Name, owner.Name), key.Key!.Columns, key.Key.ReferencedColumns));
        }

        OnPropertyChanged(nameof(HasDetailLinks));
    }

    partial void OnIsDetailOpenChanged(bool value)
    {
        if (value && DetailLink is null)
        {
            DetailLink = DetailLinks.FirstOrDefault();
        }

        _ = FollowDetailAsync();
    }

    partial void OnDetailLinkChanged(DetailLink? value)
    {
        Detail = value is null ? null : new TableEditorViewModel(_services, Source, value.Table, _metadata)
        {
            AskText = AskText,
            Confirm = Confirm,
            PickFile = PickFile,
        };
        _detailWhere = null;
        _ = FollowDetailAsync();
    }

    private string? _detailWhere;

    /// <summary>Filters the detail grid to the rows that refer to the selected row (none when no row is selected).</summary>
    private Task FollowDetailAsync()
    {
        if (!IsDetailOpen || Detail is not { } detail || DetailLink is not { } link || Buffer is not { } buffer)
        {
            return Task.CompletedTask;
        }

        var row = CurrentRow;
        var values = link.ReferencedColumns.Select(c => row is null ? null : row.Row.Values[buffer.Columns.First(i => i.Name == c).Ordinal]).ToList();
        var where = values.Any(v => v is null)
            ? "1 = 0"
            : TableDataSql.And([.. link.Columns.Select((c, i) => TableDataSql.EqualTo(c, values[i], Dialect))])!;
        if (where == _detailWhere)
        {
            return Task.CompletedTask;
        }

        _detailWhere = where;
        detail.Where = where;
        return detail.ApplyFilterAsync();
    }

    [RelayCommand]
    public void OpenReference(ReferenceLink? link)
    {
        if (link is not null)
        {
            OpenTableRequested?.Invoke(this, (link.Table, link.Where));
        }
    }

    /// <summary>Opens the row the current cell's foreign key points to.</summary>
    public void OpenReferencedRow()
    {
        if (CurrentRow is { } row && Buffer is { } buffer && CurrentColumn is { } ordinal
            && Links(row, buffer).FirstOrDefault(l => l.IsParent && l.Columns.Contains(buffer.Columns[ordinal].Name)) is { } link)
        {
            OpenReference(link);
        }
        else
        {
            Status = Loc.Instance["Table.NoReference"];
            StatusIsError = true;
        }
    }

    /// <summary>The values a column can take, for a drop-down editor: true/false, or an enum's labels; null for other columns.</summary>
    public IReadOnlyList<string>? ChoicesFor(ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (column.ClrType == typeof(bool))
        {
            return ["true", "false"];
        }

        if (MemberList(column, "enum") is { } members)
        {
            return members;
        }

        var name = column.TypeName.Split('.')[^1].Trim('"');
        var type = _root?.Descendants().FirstOrDefault(o => o.Kind == ObjectKind.Type && o.Subtype == "enum" && o.Name == name);
        return type is null ? null : type.Properties["labels"].Split(", ");
    }

    /// <summary>The members of a MySQL SET column (any of which a value may hold), or null for other columns.</summary>
    public IReadOnlyList<string>? SetMembersFor(ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return MemberList(column, "set");
    }

    /// <summary>The values of a MySQL ENUM or SET column of the table (from its type, e.g. <c>enum('a','b')</c>), or null.</summary>
    private IReadOnlyList<string>? MemberList(ColumnInfo column, string kind) =>
        _model?.ChildrenOf(ObjectKind.Column).FirstOrDefault(c => c.Name == (column.Source?.Column ?? column.Name)) is { Column.DataType: var type, Properties: var properties }
            && type.StartsWith(kind + "(", StringComparison.OrdinalIgnoreCase) && properties.TryGetValue("values", out var values)
            ? QuotedList(values)
            : null;

    /// <summary>The strings of a list as MySQL writes it: <c>'a','it''s'</c> becomes a and it's.</summary>
    internal static IReadOnlyList<string> QuotedList(string list)
    {
        var items = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < list.Length; i++)
        {
            var c = list[i];
            if (!quoted)
            {
                quoted = c == '\'';
            }
            else if (c == '\\' && i + 1 < list.Length)
            {
                current.Append(list[++i]);
            }
            else if (c != '\'')
            {
                current.Append(c);
            }
            else if (i + 1 < list.Length && list[i + 1] == '\'')
            {
                current.Append(c);
                i++;
            }
            else
            {
                items.Add(current.ToString());
                current.Clear();
                quoted = false;
            }
        }

        return items;
    }

    // ---- Foreign key values -------------------------------------------------------------------

    /// <summary>The foreign key (one column) a column refers through, or null.</summary>
    internal KeyDetails? ForeignKeyOf(int ordinal) =>
        Buffer is { } buffer && _model?.ChildrenOf(ObjectKind.ForeignKey).Select(k => k.Key).OfType<KeyDetails>()
            .FirstOrDefault(k => k.Columns is [var only] && only == buffer.Columns[ordinal].Name && k.ReferencedColumns.Count == 1) is { } key
            ? key
            : null;

    /// <summary>
    /// Values the referenced table offers for a foreign-key column (its key and, when it has one, its first text
    /// column as a label), at most 200, narrowed by text either contains.
    /// </summary>
    public Task<IReadOnlyList<LookupItem>> LookupAsync(int ordinal, string filter) => LookupAsync(ordinal, filter, null);

    /// <summary>A type holding text on any engine (text, ntext, longtext, char, varchar, nvarchar, character varying…).</summary>
    private static bool IsCharacterType(string type) =>
        type.Contains("char", StringComparison.OrdinalIgnoreCase) || type.Contains("text", StringComparison.OrdinalIgnoreCase);

    /// <param name="keys">When given, only the rows with these keys (relation hints) instead of the first 200.</param>
    private async Task<IReadOnlyList<LookupItem>> LookupAsync(int ordinal, string filter, IEnumerable<object?>? keys)
    {
        if (ForeignKeyOf(ordinal) is not { ReferencedTable: { } table } key || await TryConnectAsync().ConfigureAwait(true) is not { } connection)
        {
            return [];
        }

        var target = new TableRef(key.ReferencedSchema, table);
        // A foreign key comes from the table's metadata, so the metadata's root is there.
        var label = _root!.Descendants().FirstOrDefault(o => o.Kind == ObjectKind.Table && o.Name == table && o.Ancestor(ObjectKind.Schema)?.Name == key.ReferencedSchema)?
            .ChildrenOf(ObjectKind.Column).OrderBy(c => c.Column!.Position).FirstOrDefault(c => IsCharacterType(c.Column!.DataType))?.Name;
        var keyColumn = key.ReferencedColumns[0];
        var columns = label is null ? Dialect.QuoteIfNeeded(keyColumn) : Dialect.ColumnList([keyColumn, label]);
        var where = filter.Trim().Length == 0 ? null : label is null
            ? TableDataSql.Contains(keyColumn, filter.Trim(), Dialect)
            : $"({TableDataSql.Contains(keyColumn, filter.Trim(), Dialect)} OR {TableDataSql.Contains(label, filter.Trim(), Dialect)})";
        where = keys is null ? where : TableDataSql.In(keyColumn, keys, Dialect);
        var top = keys is null && ObjectSql.IsSqlServer(Dialect) ? "TOP (200) " : string.Empty;
        var sql = $"SELECT {top}{columns} FROM {target.ToSql(Dialect)}{(where is null ? string.Empty : " WHERE " + where)} ORDER BY 1{(keys is null && top.Length == 0 ? " LIMIT 200" : string.Empty)}";
        var items = new List<LookupItem>();
        await foreach (var e in connection.Session.ExecuteAsync(sql).ConfigureAwait(true))
        {
            if (e is RowsChunk chunk)
            {
                items.AddRange(chunk.Rows.Select(r => new LookupItem(r[0], GridRow.Text(r[0], CultureInfo.CurrentCulture) + (label is null ? string.Empty : " · " + GridRow.Text(r[1], CultureInfo.CurrentCulture)))));
            }
        }

        return items;
    }

    /// <summary>The columns of the row the foreign-key column <paramref name="ordinal"/> refers to with <paramref name="value"/>, as text.</summary>
    internal async Task<IReadOnlyList<ReferencedField>> ReferencedRowAsync(int ordinal, object? value)
    {
        if (ForeignKeyOf(ordinal) is not { ReferencedTable: { } table } key || await TryConnectAsync().ConfigureAwait(true) is not { } connection)
        {
            return [];
        }

        var sql = $"SELECT * FROM {new TableRef(key.ReferencedSchema, table).ToSql(Dialect)} WHERE {TableDataSql.In(key.ReferencedColumns[0], [value], Dialect)}";
        IReadOnlyList<ColumnInfo> columns = [];
        var fields = new List<ReferencedField>();
        await foreach (var e in connection.Session.ExecuteAsync(sql, new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
        {
            switch (e)
            {
                case ResultSetStarted started:
                    columns = started.Columns;
                    break;
                case RowsChunk chunk: // one row at most (MaxRows = 1)
                    fields.AddRange(chunk.Rows.Take(1).SelectMany(row => columns.Select((c, i) => new ReferencedField(c.Name, row[i] is null ? "NULL" : CellValues.FullText(row[i]!)))));
                    break;
            }
        }

        return fields;
    }

    // ---- Saved views ----------------------------------------------------------------------------

    private TableViewStore ViewStore => new(Path.Combine(_services.Paths.Config, "table-views.json"));

    private string ViewKey => $"{Source.Id:N}:{Table.Schema}.{Table.Name}";

    /// <summary>Names of this table's saved views (filter, order, page size and columns).</summary>
    public ObservableCollection<string> SavedViews { get; } = [];

    /// <summary>The saved view chosen in the list; choosing one applies it.</summary>
    [ObservableProperty]
    public partial string? SavedView { get; set; }

    partial void OnSavedViewChanged(string? value)
    {
        if (value is not null && ViewStore.Views(ViewKey).FirstOrDefault(v => v.Name == value) is { } view)
        {
            _ = ApplyViewAsync(view);
        }
    }

    private void LoadSavedViews()
    {
        SavedViews.Clear();
        foreach (var view in ViewStore.Views(ViewKey))
        {
            SavedViews.Add(view.Name);
        }
    }

    /// <summary>Asks for a name and saves how the table is shown now under it.</summary>
    [RelayCommand]
    public async Task SaveViewAsync()
    {
        if (await Ask("Table.SaveViewPrompt", SavedView ?? string.Empty).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        ViewStore.Save(ViewKey, new TableView(name.Trim(), Where, OrderBy, PageSize,
            [.. ColumnSettings.Select(c => new ColumnView(c.Name, c.IsVisible, c.IsPinned, c.Format, c.Heatmap))]));
        LoadSavedViews();
        SavedView = name.Trim();
    }

    [RelayCommand]
    public void DeleteView()
    {
        if (SavedView is { } name)
        {
            ViewStore.Delete(ViewKey, name);
            SavedView = null;
            LoadSavedViews();
        }
    }

    /// <summary>Shows the table as a saved view had it: columns (order, visibility, pins, formats, heatmaps), then the filter and page.</summary>
    private Task ApplyViewAsync(TableView view)
    {
        foreach (var (column, index) in view.Columns.Select((c, i) => (c, i)))
        {
            if (ColumnSettings.FirstOrDefault(s => s.Name == column.Name) is { } setting)
            {
                ColumnSettings.Move(ColumnSettings.IndexOf(setting), Math.Min(index, ColumnSettings.Count - 1));
                setting.IsVisible = column.Visible;
                setting.IsPinned = column.Pinned;
                setting.Format = column.Format;
                setting.Heatmap = column.Heatmap;
            }
        }

        OnColumnSettingChanged(ColumnSettings[0], true);
        PageSize = view.PageSize;
        return GoAsync(() =>
        {
            Where = view.Where;
            OrderBy = view.OrderBy;
            Sort.Clear();
            Offset = 0;
            TotalRows = null;
        });
    }

    // ---- Text view, columns, statistics, batch edits ---------------------------------------------

    /// <summary>Shows the loaded rows as aligned plain text instead of the grid.</summary>
    [ObservableProperty]
    public partial bool IsTextView { get; set; }

    [ObservableProperty]
    public partial string TextView { get; private set; } = string.Empty;

    async partial void OnIsTextViewChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsGrid));
        OnPropertyChanged(nameof(ShowsRecord));
        await ShowTextAsync().ConfigureAwait(true);
    }

    /// <summary>The text view's format: aligned text, JSON or XML.</summary>
    public static IReadOnlyList<ExportFormat> TextFormats { get; } = [ExportFormat.Text, ExportFormat.Json, ExportFormat.Xml];

    [ObservableProperty]
    public partial ExportFormat TextFormat { get; set; } = ExportFormat.Text;

    async partial void OnTextFormatChanged(ExportFormat value) => await ShowTextAsync().ConfigureAwait(true);

    private async Task ShowTextAsync() =>
        TextView = IsTextView ? await RowExporter.ToTextAsync(Buffer?.Columns ?? [], Rows.Select(r => Masked(r.Row.Values)),
            new ExportOptions { Format = TextFormat, Columns = [.. VisibleColumns.Select(c => c.Ordinal)] }).ConfigureAwait(true) : string.Empty;

    /// <summary>The WHERE text worked (true), failed (false) or is empty (null): the box is tinted accordingly.</summary>
    [ObservableProperty]
    public partial bool? WhereIsValid { get; private set; }

    /// <summary>Asks for a column name and moves to it in the current row.</summary>
    [RelayCommand]
    public async Task JumpToColumnAsync()
    {
        var names = VisibleColumns.Select(c => c.Name).ToList();
        if (await Ask("Table.JumpPrompt", string.Empty, text => names.Where(n => n.Contains(text, StringComparison.OrdinalIgnoreCase))).ConfigureAwait(true) is { } name
            && VisibleColumns.FirstOrDefault(c => c.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } column && (CurrentRow ?? Rows.FirstOrDefault()) is { } row)
        {
            CellRequested?.Invoke(this, (row, column.Ordinal));
        }
    }

    /// <summary>Counts, distinct values, NULLs, extremes and the most frequent values of the current column (loaded rows).</summary>
    public void ShowColumnStatistics()
    {
        if (CurrentColumn is not { } ordinal)
        {
            return;
        }

        var values = Rows.Select(r => r.Row.Values[ordinal]).ToList();
        var stats = CellStatistics.Of(values);
        var top = string.Join(", ", values.Where(v => v is not null).GroupBy(v => GridRow.Text(v, CultureInfo.CurrentCulture)).OrderByDescending(g => g.Count()).Take(3).Select(g => $"{g.Key} ×{g.Count()}"));
        Status = Loc.Instance.Format("Table.StatsText", Columns.First(c => c.Ordinal == ordinal).Name, stats.Count, stats.Distinct, stats.Nulls, stats.Min, stats.Max, top);
        StatusIsError = false;
    }

    /// <summary>Asks for a value and sets every selected cell to it.</summary>
    public async Task SetSelectedCellsAsync()
    {
        if (Guard() && SelectedCells.Count > 0 && await Ask("Table.SetValuePrompt", string.Empty).ConfigureAwait(true) is { } value)
        {
            SetCells(new CellAssignment(string.Empty, value));
        }
    }

    /// <summary>Changes the text of the selected cells (upper or lower case, trimmed); other values stay.</summary>
    public void TransformCells(Func<string, string> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!Guard())
        {
            return;
        }

        foreach (var (row, column) in SelectedCells.Where(c => c.Row[c.Column] is string).ToList())
        {
            SetCell(row, column, change((string)row[column]!));
        }
    }

    /// <summary>Each word with a capital first letter and the rest in lower case ("ada LOVELACE" → "Ada Lovelace").</summary>
    public static string Capitalize(string text) => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(CultureInfo.CurrentCulture));

    /// <summary>Gives the selected cells new random UUIDs.</summary>
    public void SetNewUuids()
    {
        foreach (var (row, column) in SelectedCells.ToList())
        {
            SetCell(row, column, Guid.NewGuid().ToString());
        }
    }

    // ---- Group striping and highlight rules -----------------------------------------------------

    /// <summary>Column whose changes of value alternate the row background, or null.</summary>
    public int? StripeColumn { get; private set; }

    private readonly List<(int Column, string Condition)> _highlights = [];

    /// <summary>Stripes rows by the current column's value (again: stops); sorts by it when nothing is sorted.</summary>
    public async Task ToggleStripeCurrentColumnAsync()
    {
        if (CurrentColumn is not { } ordinal)
        {
            return;
        }

        StripeColumn = StripeColumn == ordinal ? null : ordinal;
        if (StripeColumn is not null && Sort.Count == 0)
        {
            await ToggleSortAsync(Columns.First(c => c.Ordinal == ordinal).Name, add: false).ConfigureAwait(true);
        }

        Mark();
    }

    /// <summary>Asks for a condition on the current column (as in local filters); matching rows are highlighted.</summary>
    public async Task AddHighlightAsync()
    {
        if (CurrentColumn is { } ordinal && await Ask("Table.HighlightPrompt", string.Empty).ConfigureAwait(true) is { } condition && condition.Trim().Length > 0)
        {
            _highlights.Add((ordinal, condition.Trim()));
            Mark();
        }
    }

    public void ClearHighlights()
    {
        _highlights.Clear();
        Mark();
    }

    /// <summary>Sets each shown row's band and highlight.</summary>
    private void Mark()
    {
        var band = false;
        object? previous = null;
        for (var i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            if (StripeColumn is { } column)
            {
                band ^= i > 0 && !Equals(row.Row.Values[column], previous);
                previous = row.Row.Values[column];
            }

            row.Band = band;
            row.Odd = Appearance.StripedRows && i % 2 == 1;
            row.Highlighted = _highlights.Exists(h => LocalFilter.Condition(row.Row.Values[h.Column], ShownText, h.Condition));
            row.Refresh();
        }
    }

    /// <summary>The grid appearance settings (font, stripes, type colours, header types, double-click).</summary>
    public Core.Settings.DataEditorSettings Appearance => _services.Settings.Current.DataEditor;

    /// <summary>A header's second line: the column's type, and its comment when it has one.</summary>
    public string TypeLineOf(string name)
    {
        var column = Columns.First(c => c.Name == name);
        var comment = _model?.ChildrenOf(ObjectKind.Column).FirstOrDefault(c => c.Name == name)?.Comment;
        return comment is null ? column.TypeName : $"{column.TypeName} · {comment}";
    }

    /// <summary>Copies the current cell's value as text.</summary>
    public async Task CopyCellAsync()
    {
        if (CurrentRow is { } row && CurrentColumn is { } column && WriteClipboard is not null)
        {
            await WriteClipboard(GridRow.Text(Masked(row.Row.Values)[column], CultureInfo.CurrentCulture)).ConfigureAwait(true);
        }
    }

    /// <summary>Names of the saved data format profiles, offered in the toolbar.</summary>
    public IReadOnlyList<string> FormatProfiles => [.. Appearance.Profiles.Select(p => p.Name)];

    /// <summary>The format profile chosen in the toolbar: its formats become the current ones and the cells are shown again.</summary>
    public string? FormatProfile
    {
        get;
        set
        {
            field = value;
            if (Appearance.Profiles.Find(p => p.Name == value) is { } profile)
            {
                Appearance.Use(profile);
                _services.Settings.Save();
                foreach (var row in Rows)
                {
                    row.Refresh();
                }
            }

            OnPropertyChanged();
        }
    }

    // ---- Format profile and hints -----------------------------------------------------------------

    /// <summary>Labels of referenced rows by foreign key column and key text (relation hints).</summary>
    private readonly Dictionary<int, Dictionary<string, string>> _relations = [];

    /// <summary>A cell's text by the format profile, with hints when they are on; null when neither applies.</summary>
    private string? ProfileText(int ordinal, object? value)
    {
        var settings = _services.Settings.Current.DataEditor;
        var culture = CultureInfo.CurrentCulture;
        if (settings.DecimalSeparator.Length + settings.GroupSeparator.Length > 0)
        {
            culture = (CultureInfo)culture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = settings.DecimalSeparator.Length > 0 ? settings.DecimalSeparator : culture.NumberFormat.NumberDecimalSeparator;
            culture.NumberFormat.NumberGroupSeparator = settings.GroupSeparator.Length > 0 ? settings.GroupSeparator : culture.NumberFormat.NumberGroupSeparator;
        }

        string? text;
        try
        {
            text = value switch
            {
                DateTime or DateTimeOffset or DateOnly when settings.DateFormat.Length > 0 => ((IFormattable)value).ToString(settings.DateFormat, culture),
                IFormattable number when ValueDisplay.Number(value) is not null && settings.NumberFormat.Length + settings.DecimalSeparator.Length > 0 =>
                    number.ToString(settings.NumberFormat.Length > 0 ? settings.NumberFormat : null, culture),
                _ => null,
            };
        }
        catch (FormatException)
        {
            text = null; // a pattern .NET does not understand leaves the value as read
        }
        if (!settings.ShowHints || value is null)
        {
            return text;
        }

        text ??= GridRow.Text(value, culture);
        return value switch
        {
            byte[] bytes => $"{text}  ({bytes.Length:N0} B)",
            Array array => $"{text}  [{array.Length}]",
            _ when _relations.TryGetValue(ordinal, out var labels) && labels.TryGetValue(GridRow.Text(value, CultureInfo.InvariantCulture), out var label) => $"{text} · {label}",
            _ => text,
        };
    }

    /// <summary>Reads the descriptive text of the rows that the shown foreign key values reference.</summary>
    private async Task LoadRelationHintsAsync()
    {
        _relations.Clear();
        if (!_services.Settings.Current.DataEditor.ShowHints || Buffer is not { } buffer)
        {
            return;
        }

        foreach (var column in buffer.Columns)
        {
            if (ForeignKeyOf(column.Ordinal) is null)
            {
                continue;
            }

            var labels = _relations[column.Ordinal] = [];
            var keys = Rows.Select(r => r.Row.Values[column.Ordinal]).Where(v => v is not null).Distinct().ToList();
            foreach (var item in keys.Count == 0 ? [] : await LookupAsync(column.Ordinal, string.Empty, keys).ConfigureAwait(true))
            {
                if (item.Label.IndexOf(" · ", StringComparison.Ordinal) is var at and > 0)
                {
                    labels[GridRow.Text(item.Value, CultureInfo.InvariantCulture)] = item.Label[(at + 3)..];
                }
            }
        }

        foreach (var row in Rows)
        {
            row.Refresh();
        }
    }

    // ---- Auto-refresh -------------------------------------------------------------------------

    /// <summary>Seconds between automatic reloads (0 = off); paused while there are unsaved changes.</summary>
    [ObservableProperty]
    public partial int AutoRefreshSeconds { get; set; }

    partial void OnAutoRefreshSecondsChanged(int value)
    {
        StopAutoRefresh();
        if (value > 0)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(value) };
            _timer.Tick += async (_, _) => await AutoRefreshAsync().ConfigureAwait(true);
            _timer.Start();
        }
    }

    /// <summary>One automatic reload, skipped while edits are pending or a load runs.</summary>
    public Task AutoRefreshAsync() => HasChanges || IsBusy ? Task.CompletedTask : ReloadAsync();

    /// <summary>Ends the automatic reloads of this grid and of its detail grid.</summary>
    public void EndAutoRefresh()
    {
        AutoRefreshSeconds = 0;
        Detail?.EndAutoRefresh();
    }

    private void StopAutoRefresh()
    {
        _timer?.Stop();
        _timer = null;
    }

    /// <summary>Label of an auto-refresh interval: "Off" or "10 s".</summary>
    public static string IntervalText(int seconds) => seconds == 0 ? Loc.Instance["Table.AutoRefreshOff"] : Loc.Instance.Format("Monitor.Seconds", seconds);

    // ---- Compare -------------------------------------------------------------------------------

    /// <summary>The user asked to compare this table's rows with another table's.</summary>
    public event EventHandler<TableRef>? CompareRequested;

    /// <summary>Asks for another table ("schema.table") and opens the comparison.</summary>
    public async Task CompareWithAsync()
    {
        var current = Dialect.Qualify(Table.Schema, Table.Name);
        if (await Ask("Table.ComparePrompt", current).ConfigureAwait(true) is not { Length: > 0 } text)
        {
            return;
        }

        var parts = text.Trim().Split('.', 2);
        CompareRequested?.Invoke(this, parts.Length == 2 ? new TableRef(parts[0], parts[1]) : new TableRef(Table.Schema, parts[0]));
    }
}
