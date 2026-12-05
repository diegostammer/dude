using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Drivers.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>
/// A SQL Server showplan in a tab of its own (a .sqlplan file, a cached plan, a live plan): DUDE's plan view of it,
/// saved as .sqlplan, and compared with another plan side by side or one above the other. A live plan reads itself
/// again every second while it is shown, until its query ends.
/// </summary>
public sealed partial class SqlPlanViewModel : DudeDocument
{
    public const string KindName = "sql-plan";

    /// <summary>The extension of showplan files.</summary>
    public const string Extension = ".sqlplan";

    private readonly DispatcherTimer _timer;

    /// <param name="reload">For a live plan: reads the plan again, null once its query has ended.</param>
    public SqlPlanViewModel(string title, string xml, Func<Task<string?>>? reload = null)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", title)
    {
        Xml = xml;
        Plan = new PlanViewModel(SqlServerSession.ParseShowplan(xml));
        Reload = reload;
        IsLive = reload is not null;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync().ConfigureAwait(true);
        Status = IsLive ? Loc.Instance["SqlPlan.Live"] : null;
    }

    private Func<Task<string?>>? Reload { get; }

    /// <summary>The plan follows a running query.</summary>
    [ObservableProperty]
    public partial bool IsLive { get; private set; }

    /// <summary>The tab is on screen (a live plan follows its query) or not (it rests).</summary>
    public void Shown(bool shown) => _timer.IsEnabled = shown && IsLive;

    /// <summary>Reads the live plan again; when its query has ended, the plan keeps its last counts.</summary>
    internal async Task TickAsync()
    {
        _timer.Stop();
        try
        {
            if (await Reload!().ConfigureAwait(true) is { } xml)
            {
                Xml = xml;
                Plan = new PlanViewModel(SqlServerSession.ParseShowplan(xml));
                _timer.Start();
                return;
            }

            Status = Loc.Instance["SqlPlan.Finished"];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
        }

        IsLive = false;
    }

    /// <summary>The plan of a .sqlplan file, titled by the file's name.</summary>
    public static SqlPlanViewModel Open(string path) => new(System.IO.Path.GetFileName(path), File.ReadAllText(path)) { Path = path };

    /// <summary>The file the plan came from or was saved to.</summary>
    public string? Path { get; private set; }

    public override string ObjectKey => Path ?? Id;

    /// <summary>The showplan XML.</summary>
    public string Xml { get; private set; }

    [ObservableProperty]
    public partial PlanViewModel Plan { get; private set; }

    /// <summary>The plan compared with this one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComparing))]
    public partial PlanViewModel? Other { get; set; }

    [ObservableProperty]
    public partial string? OtherTitle { get; set; }

    /// <summary>The compared plans one above the other instead of side by side.</summary>
    [ObservableProperty]
    public partial bool Stacked { get; set; }

    public bool IsComparing => Other is not null;

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>Chooses a file to save to (title, suggested name); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? SaveFile { get; set; }

    /// <summary>Chooses files to open (title, several); empty when cancelled.</summary>
    public Func<string, bool, Task<IReadOnlyList<string>>>? PickFiles { get; set; }

    /// <summary>Puts text on the clipboard.</summary>
    public Action<string>? Copy { get; set; }

    /// <summary>Copies a plan's showplan XML.</summary>
    public void CopyRaw(PlanViewModel plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Copy?.Invoke(plan.RawText);
    }

    /// <summary>Saves the showplan XML as a .sqlplan file.</summary>
    [RelayCommand]
    public async Task Save()
    {
        if (SaveFile is not null && await SaveFile(Loc.Instance["SqlPlan.Save"], System.IO.Path.GetFileNameWithoutExtension(Path ?? "plan") + Extension).ConfigureAwait(true) is { } path)
        {
            await File.WriteAllTextAsync(path, Xml).ConfigureAwait(true);
            Path = path;
            Status = Loc.Instance.Format("Reports.Saved", path);
        }
    }

    /// <summary>Opens another .sqlplan file beside this plan.</summary>
    [RelayCommand]
    public async Task Compare()
    {
        if (PickFiles is null || (await PickFiles(Loc.Instance["SqlPlan.Compare"], false).ConfigureAwait(true)).FirstOrDefault() is not { } path)
        {
            return;
        }

        try
        {
            CompareWith(System.IO.Path.GetFileName(path), await File.ReadAllTextAsync(path).ConfigureAwait(true));
            Status = null;
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidOperationException)
        {
            Status = Loc.Instance["SqlPlan.NotAPlan"];
        }
    }

    /// <summary>Shows another plan beside this one.</summary>
    public void CompareWith(string title, string xml)
    {
        var other = new PlanViewModel(SqlServerSession.ParseShowplan(xml));
        OtherTitle = title; // titled before it is shown
        Other = other;
    }

    [RelayCommand]
    public void CloseCompare()
    {
        Other = null;
        OtherTitle = null;
    }
}
