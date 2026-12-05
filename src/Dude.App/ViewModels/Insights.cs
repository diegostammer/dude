using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A bar as the chart draws it: its label, value, width and colour.</summary>
public sealed record InsightBarView(string Label, string Value, double Width, IBrush Brush)
{
    /// <summary>The width of the longest bar.</summary>
    public const double Longest = 260;
}

/// <summary>A widget of the dashboard that ran: its count, bars or table, or the error its query gave.</summary>
public sealed partial class InsightWidgetView(InsightWidget widget, Action<InsightWidgetView> details) : ObservableObject
{
    private static readonly IBrush Accent = new SolidColorBrush(Avalonia.Media.Color.Parse("#E8743B"));

    public InsightWidget Widget { get; } = widget;

    public string Title => Widget.Name;

    public bool IsCount => Widget.Type == "count";

    public bool IsBar => Widget.Type == "bar";

    public bool IsTable => Widget.Type == "table";

    public bool HasDetails => Widget.Details.Trim().Length > 0;

    public string DetailsLabel => Loc.Instance.Format("Insights.DetailsOf", Widget.Name);

    [ObservableProperty]
    public partial string Count { get; private set; } = string.Empty;

    /// <summary>The count's colour: the widget's first hex colour, else the theme's text colour.</summary>
    public IBrush? CountBrush => Widget.Colors.Count > 0 && Insights.Color(Widget.Colors[0]) is { } hex ? Brush(hex) : null;

    public ObservableCollection<InsightBarView> Bars { get; } = [];

    [ObservableProperty]
    public partial TextTable Table { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    internal static IBrush Brush(string hex) => new SolidColorBrush(Avalonia.Media.Color.Parse(hex));

    /// <summary>Shows what the query gave.</summary>
    internal void Show(TextTable table)
    {
        Error = null;
        Table = table;
        Count = table.Rows.Count > 0 && table.Columns.Count > 0 ? table.Rows[0][0] : string.Empty;
        Bars.Clear();
        foreach (var bar in Insights.Bars(table.Columns, table.Rows, Widget.Colors))
        {
            Bars.Add(new InsightBarView(bar.Label, bar.Text, Math.Max(2, bar.Length * InsightBarView.Longest), bar.Color is { } hex ? Brush(hex) : Accent));
        }
    }

    internal void Fail(string message)
    {
        Error = message;
        Table = TextTable.Empty;
        Count = string.Empty;
        Bars.Clear();
    }

    [RelayCommand]
    public void ShowDetails() => details(this);
}

/// <summary>
/// The insights dashboard of a SQL Server data source: tabs of widgets whose T-SQL queries show as counts, bar charts
/// or tables, a details panel per widget, the built-in sessions, slowest queries (Query Store) and space per table,
/// tabs and widgets kept as JSON settings the user edits, and a toolbar for a new query, a backup and a restore.
/// </summary>
public sealed partial class InsightsViewModel : SqlServerToolDocument
{
    public const string KindName = "sqlserver-insights";

    public InsightsViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "Insights.Title")
    {
        SettingsFile = Path.Combine(services.Paths.Config, "sqlserver-insights.json");
    }

    /// <summary>Where the dashboards are kept (the built-in ones until the user saves others).</summary>
    public string SettingsFile { get; init; }

    /// <summary>Opens an administration tab of the server (backup or restore) for a database.</summary>
    public Action<string, string?>? OpenAdmin { get; set; }

    public ObservableCollection<InsightTab> Tabs { get; } = [];

    [ObservableProperty]
    public partial InsightTab? SelectedTab { get; set; }

    public ObservableCollection<InsightWidgetView> Widgets { get; } = [];

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    /// <summary>The widget whose details show in the side panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails))]
    public partial InsightWidgetView? DetailsOf { get; private set; }

    public bool HasDetails => DetailsOf is not null;

    [ObservableProperty]
    public partial TextTable Details { get; private set; } = TextTable.Empty;

    /// <summary>The JSON settings while they are edited.</summary>
    [ObservableProperty]
    public partial bool IsEditingSettings { get; private set; }

    [ObservableProperty]
    public partial string SettingsJson { get; set; } = string.Empty;

    /// <summary>The built-in dashboards in the user's language.</summary>
    internal static IReadOnlyList<InsightTab> BuiltIn() => Insights.Default(key => Loc.Instance["Insights.BuiltIn." + key]);

    private bool _quiet;

    partial void OnSelectedTabChanged(InsightTab? value)
    {
        if (!_quiet)
        {
            _ = Run();
        }
    }

    partial void OnDatabaseChanged(string? value)
    {
        if (SelectedTab?.Widgets.Any(w => w.Database) == true)
        {
            _ = Run();
        }
    }

    protected override async Task LoadAsync()
    {
        var databases = (await QueryAsync("SELECT name FROM sys.databases WHERE state = 0 ORDER BY name").ConfigureAwait(true)).Select(r => TSql.Text(r[0])!).ToList();
        SqlAgentViewModel.Sync(Databases, databases);
        Database ??= Databases.Where(d => d == Source.Database).Append("master").First();
        if (Tabs.Count == 0)
        {
            Use(File.Exists(SettingsFile) ? Insights.Parse(await File.ReadAllTextAsync(SettingsFile).ConfigureAwait(true)) : BuiltIn());
        }

        await Run().ConfigureAwait(true);
    }

    /// <summary>Shows dashboards, keeping the tab of the same name open.</summary>
    private void Use(IReadOnlyList<InsightTab> tabs)
    {
        var open = SelectedTab?.Name;
        Tabs.Clear();
        foreach (var tab in tabs)
        {
            Tabs.Add(tab);
        }

        _quiet = true;
        SelectedTab = Tabs.FirstOrDefault(t => t.Name == open) ?? Tabs.FirstOrDefault();
        _quiet = false;
        Widgets.Clear();
    }

    /// <summary>Runs every widget of the tab; one whose query fails shows its error.</summary>
    [RelayCommand]
    public Task Run()
    {
        if (SelectedTab is not { } tab)
        {
            Status = Loc.Instance["Insights.NoTabs"];
            StatusIsError = false;
            return Task.CompletedTask;
        }

        return TryAsync(async () =>
        {
            DetailsOf = null;
            Widgets.Clear();
            foreach (var widget in tab.Widgets)
            {
                var view = new InsightWidgetView(widget, view => _ = ShowDetailsAsync(view));
                Widgets.Add(view);
                try
                {
                    view.Show(await TableAsync(InDatabase(widget, widget.Query)).ConfigureAwait(true));
                }
                catch (Exception e) when (SqlServerTools.Recoverable(e))
                {
                    view.Fail(e.Message);
                }
            }

            Status = Loc.Instance.Format("Insights.Ran", tab.Name, Widgets.Count);
            StatusIsError = false;
        });
    }

    private string InDatabase(InsightWidget widget, string sql) => SqlServerReports.InDatabase(widget.Database ? Database ?? "master" : "master", sql);

    /// <summary>Opens the details panel of a widget with the rows of its details query.</summary>
    internal Task ShowDetailsAsync(InsightWidgetView view) => TryAsync(async () =>
    {
        Details = await TableAsync(InDatabase(view.Widget, view.Widget.Details)).ConfigureAwait(true);
        DetailsOf = view;
    });

    [RelayCommand]
    public void CloseDetails() => DetailsOf = null;

    /// <summary>A new console on the server, in the database picked.</summary>
    [RelayCommand]
    public void NewQuery() => OpenConsole?.Invoke(Database is { Length: > 0 } db && db != "master" ? $"USE {TSql.Name(db)};\n" : string.Empty);

    [RelayCommand]
    public void BackUp() => OpenAdmin?.Invoke("backup", Database);

    [RelayCommand]
    public void Restore() => OpenAdmin?.Invoke("restore", Database);

    /// <summary>Shows the dashboards' JSON settings to edit.</summary>
    [RelayCommand]
    public void EditSettings()
    {
        SettingsJson = Insights.Serialize([.. Tabs]);
        IsEditingSettings = true;
    }

    /// <summary>Keeps the edited settings and shows the dashboards they describe; bad settings say what is wrong.</summary>
    [RelayCommand]
    public Task ApplySettings() => TryAsync(async () =>
    {
        IReadOnlyList<InsightTab> tabs;
        try
        {
            tabs = Insights.Parse(SettingsJson);
        }
        catch (FormatException e)
        {
            throw new InvalidOperationException(Loc.Instance.Format("Insights.BadSettings", e.Message), e);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        await File.WriteAllTextAsync(SettingsFile, Insights.Serialize(tabs)).ConfigureAwait(true);
        IsEditingSettings = false;
        Use(tabs);
        await Run().ConfigureAwait(true);
    });

    /// <summary>Goes back to the built-in dashboards (the edited settings are put aside).</summary>
    [RelayCommand]
    public void ResetSettings() => SettingsJson = Insights.Serialize(BuiltIn());

    [RelayCommand]
    public void CancelSettings() => IsEditingSettings = false;
}
