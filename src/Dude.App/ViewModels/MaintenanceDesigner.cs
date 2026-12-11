using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A task placed on a subplan's canvas: a card at a position, which arrows leave from its right-hand dot.</summary>
public sealed partial class MaintenanceTaskNode(string task, double x, double y) : ObservableObject
{
    public const double Width = 168;

    public const double Height = 58;

    /// <summary>How far from the right-hand dot's centre a press still takes the dot.</summary>
    public const double PortRadius = 9;

    public string Task => task;

    [ObservableProperty]
    public partial double X { get; set; } = x;

    [ObservableProperty]
    public partial double Y { get; set; } = y;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public double CentreX => X + (Width / 2);

    public double CentreY => Y + (Height / 2);

    /// <summary>The dot arrows are drawn from.</summary>
    public (double X, double Y) Port => (X + Width, Y + (Height / 2));

    public bool Contains(double x, double y) => x >= X && x <= X + Width && y >= Y && y <= Y + Height;

    public bool OnPort(double x, double y) => Math.Abs(x - Port.X) <= PortRadius && Math.Abs(y - Port.Y) <= PortRadius;

    /// <summary>Where the line from the card's centre towards a point leaves the card.</summary>
    public (double X, double Y) Edge(double towardsX, double towardsY)
    {
        var dx = towardsX - CentreX;
        var dy = towardsY - CentreY;
        var scale = Math.Min(Math.Min(Width / 2 / Math.Max(Math.Abs(dx), 1e-9), Height / 2 / Math.Max(Math.Abs(dy), 1e-9)), 1);
        return (CentreX + (dx * scale), CentreY + (dy * scale));
    }
}

/// <summary>An arrow from one task to the next, followed when the first succeeds, fails or either.</summary>
public sealed partial class MaintenanceArrow(MaintenanceTaskNode from, MaintenanceTaskNode to, MaintenanceLinkKind kind) : ObservableObject
{
    public MaintenanceTaskNode From => from;

    public MaintenanceTaskNode To => to;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindText))]
    public partial MaintenanceLinkKind Kind { get; set; } = kind;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string KindText => KindName(Kind);

    public static string KindName(MaintenanceLinkKind kind) => Loc.Instance["Ms.Designer.Kind." + kind];

    /// <summary>The ends of the arrow: where it leaves its first card and reaches the second.</summary>
    public ((double X, double Y) Start, (double X, double Y) End) Ends => (From.Edge(To.CentreX, To.CentreY), To.Edge(From.CentreX, From.CentreY));

    /// <summary>Whether a point is on (or within a few pixels of) the arrow.</summary>
    public bool Near(double x, double y)
    {
        var ((x1, y1), (x2, y2)) = Ends;
        var dx = x2 - x1;
        var dy = y2 - y1;
        var length = (dx * dx) + (dy * dy);
        var t = Math.Clamp((((x - x1) * dx) + ((y - y1) * dy)) / Math.Max(length, 1e-9), 0, 1);
        var px = x1 + (t * dx) - x;
        var py = y1 + (t * dy) - y;
        return (px * px) + (py * py) <= 36;
    }

    public MaintenanceLink Link => new(From.Task, To.Task, Kind);
}

/// <summary>
/// A subplan as the designer edits it: its name, databases, schedule, folders and email, and the task cards and arrows
/// on its canvas. <see cref="Changed"/> fires on every change (the canvas redraws, the script follows).
/// </summary>
public sealed partial class MaintenanceSubplanDesign : ObservableObject
{
    public MaintenanceSubplanDesign(string name, IEnumerable<string> databases, IEnumerable<string> chosen)
    {
        Name = name;
        var ticked = chosen.ToHashSet(StringComparer.Ordinal);
        foreach (var database in databases)
        {
            var choice = new RoleChoice(database, ticked.Contains(database));
            choice.PropertyChanged += (_, _) => OnChanged();
            Databases.Add(choice);
        }

        PropertyChanged += (_, _) => OnChanged();
    }

    public event EventHandler? Changed;

    /// <summary>The job it was loaded from (dropped when the subplan is renamed or removed).</summary>
    public string? LoadedJob { get; init; }

    [ObservableProperty]
    public partial string Name { get; set; }

    public ObservableCollection<RoleChoice> Databases { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Timed))]
    public partial string Schedule { get; set; } = "ON DEMAND";

    public bool Timed => Schedule != "ON DEMAND";

    [ObservableProperty]
    public partial string At { get; set; } = "02:00";

    [ObservableProperty]
    public partial string BackupFolder { get; set; } = "/var/opt/mssql/data/backups";

    [ObservableProperty]
    public partial string KeepDays { get; set; } = "28";

    [ObservableProperty]
    public partial string ReportFolder { get; set; } = "/var/opt/mssql/log/maintenance";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOperator))]
    public partial string Operator { get; set; } = string.Empty;

    public bool HasOperator => Operator.Length > 0;

    [ObservableProperty]
    public partial bool EmailOnFailure { get; set; }

    /// <summary>
    /// The target servers of a multiserver subplan (set in the plan's form, not here): kept, so a save from the designer
    /// does not make it a local job.
    /// </summary>
    public IReadOnlyList<string> Targets { get; set; } = [];

    public ObservableCollection<MaintenanceTaskNode> Nodes { get; } = [];

    public ObservableCollection<MaintenanceArrow> Arrows { get; } = [];

    public override string ToString() => Name;

    /// <summary>Tells the canvas and the script something changed (a card moved, an arrow's kind changed).</summary>
    public void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>The task's card, put at a point; a task already on the canvas keeps its card.</summary>
    public MaintenanceTaskNode Add(string task, double x, double y)
    {
        if (Nodes.FirstOrDefault(n => n.Task == task) is { } existing)
        {
            return existing;
        }

        var node = new MaintenanceTaskNode(task, Math.Max(0, x), Math.Max(0, y));
        node.PropertyChanged += (_, _) => OnChanged();
        Nodes.Add(node);
        OnChanged();
        return node;
    }

    /// <summary>A free place for a card added without a position: rows of five, left to right.</summary>
    public (double X, double Y) NextPlace() => (30 + (Nodes.Count % 5 * 200), 40 + (Nodes.Count / 5 * 110));

    /// <summary>An arrow between two cards (none from a card to itself, and one per pair: an existing one is kept).</summary>
    public MaintenanceArrow? Connect(MaintenanceTaskNode from, MaintenanceTaskNode to, MaintenanceLinkKind kind)
    {
        if (from == to)
        {
            return null;
        }

        if (Arrows.FirstOrDefault(a => a.From == from && a.To == to) is { } existing)
        {
            return existing;
        }

        var arrow = new MaintenanceArrow(from, to, kind);
        arrow.PropertyChanged += (_, _) => OnChanged();
        Arrows.Add(arrow);
        OnChanged();
        return arrow;
    }

    /// <summary>Takes a card off the canvas with its arrows.</summary>
    public void Remove(MaintenanceTaskNode node)
    {
        foreach (var arrow in Arrows.Where(a => a.From == node || a.To == node).ToList())
        {
            Arrows.Remove(arrow);
        }

        Nodes.Remove(node);
        OnChanged();
    }

    public void Remove(MaintenanceArrow arrow)
    {
        Arrows.Remove(arrow);
        OnChanged();
    }

    /// <summary>The card at a point (the topmost: the last drawn), if any.</summary>
    public MaintenanceTaskNode? NodeAt(double x, double y) => Nodes.LastOrDefault(n => n.Contains(x, y));

    /// <summary>The card whose right-hand dot is at a point, if any.</summary>
    public MaintenanceTaskNode? PortAt(double x, double y) => Nodes.LastOrDefault(n => n.OnPort(x, y));

    public MaintenanceArrow? ArrowAt(double x, double y) => Arrows.LastOrDefault(a => a.Near(x, y));

    /// <summary>The tasks left to right (top to bottom where they line up): the order a job's steps take where the arrows allow.</summary>
    public IReadOnlyList<string> Tasks => [.. Nodes.OrderBy(n => n.X).ThenBy(n => n.Y).Select(n => n.Task)];

    public IReadOnlyList<MaintenanceLink> Links => [.. Arrows.Select(a => a.Link)];

    /// <summary>
    /// Lays the cards out in columns: a task one column right of the furthest task with an arrow into it, cards of a
    /// column one under the other.
    /// </summary>
    public void Arrange()
    {
        var columns = new Dictionary<MaintenanceTaskNode, int>();
        var rows = new Dictionary<int, int>();
        foreach (var task in MaintenancePlans.Order(Tasks, Links))
        {
            var node = Nodes.First(n => n.Task == task);
            var column = Arrows.Where(a => a.To == node && columns.ContainsKey(a.From)).Select(a => columns[a.From] + 1).DefaultIfEmpty(0).Max();
            columns[node] = column;
            var row = rows.GetValueOrDefault(column);
            rows[column] = row + 1;
            node.X = 30 + (column * 220);
            node.Y = 40 + (row * 100);
        }
    }

    /// <summary>The subplan as <see cref="MaintenancePlans"/> makes its job.</summary>
    public MaintenanceSubplan ToSubplan(string plan) => new()
    {
        Plan = plan,
        Name = Name.Trim(),
        Tasks = Tasks,
        Links = Links,
        Databases = [.. Databases.Where(d => d.IsChecked).Select(d => d.Name)],
        Schedule = Schedule,
        At = TimeSpan.TryParse(At, CultureInfo.InvariantCulture, out var at) ? at : TimeSpan.Zero,
        BackupFolder = BackupFolder,
        KeepDays = int.TryParse(KeepDays, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days > 0 ? days : 28,
        ReportFolder = ReportFolder,
        Operator = Operator,
        EmailOnFailure = EmailOnFailure,
        Targets = Targets,
    };

    /// <summary>
    /// A subplan read back from its job's steps (rows of <see cref="MaintenancePlans.DesignQuery"/>): its tasks and
    /// arrows, laid out in columns, its databases, schedule, folders and email.
    /// </summary>
    public static MaintenanceSubplanDesign Load(string plan, IReadOnlyList<string[]> steps, IReadOnlyList<string> databases)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(steps);
        var first = steps[0];
        var design = new MaintenanceSubplanDesign(first[0][(plan.Length + 1)..], databases, MaintenancePlans.DatabasesOf(first[3]))
        {
            LoadedJob = first[0],
        };
        var (folder, days) = MaintenancePlans.SettingsOf(steps.Select(s => s[3]));
        (design.Schedule, design.At) = MaintenancePlans.ScheduleOf(first[9]);
        design.BackupFolder = folder.Length > 0 ? folder : design.BackupFolder;
        design.KeepDays = days.ToString(CultureInfo.InvariantCulture);
        design.ReportFolder = MaintenancePlans.FolderOf(first[8]);
        design.Operator = first[10];
        design.EmailOnFailure = first[11] == "2";
        design.Targets = first[12].Split(", ", StringSplitOptions.RemoveEmptyEntries);
        foreach (var step in steps)
        {
            design.Add(step[2], 0, 0);
        }

        static StepAction Action(string value) => (StepAction)int.Parse(value, CultureInfo.InvariantCulture);
        static int Number(string value) => int.Parse(value, CultureInfo.InvariantCulture);
        foreach (var link in MaintenancePlans.LinksOf([.. steps.Select(s => (s[2], Action(s[4]), Number(s[5]), Action(s[6]), Number(s[7])))]))
        {
            design.Connect(design.Nodes.First(n => n.Task == link.From), design.Nodes.First(n => n.Task == link.To), link.Kind);
        }

        design.Arrange();
        return design;
    }
}

/// <summary>
/// The maintenance plan designer: a plan's subplans as tabs, each a canvas of task cards dragged from a toolbox and
/// joined by arrows followed on success, failure or completion, with the subplan's databases, schedule, folders and
/// email beside it. Saving makes each subplan's Agent job with <see cref="MaintenancePlans"/>, as the form editor of the
/// administration tab does (an arrow that skips ahead is a step's "go to step"); an existing plan is loaded from its
/// jobs.
/// </summary>
public sealed partial class MaintenanceDesignerViewModel : AdminDocument
{
    public const string KindName = "mssql-maintenance-designer";

    private readonly HashSet<string> _loadedJobs = new(StringComparer.Ordinal);

    private string? _plan;

    public MaintenanceDesignerViewModel(AppServices services, DataSource source, string? plan = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{plan}", Loc.Instance.Format("Ms.Designer.Title", source.Name))
    {
        _plan = plan;
        PlanName = _plan ?? "MaintenancePlan";
    }

    /// <summary>The plan a designer tab's id names (restored tabs load it again).</summary>
    public static string? PlanOf(string id) => id.Split(':', 3) is [_, _, { Length: > 0 } plan] ? plan : null;

    public override string ObjectKey => Id;

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Ms.Designer.Title", source.Name);

    public event EventHandler<string>? ScriptRequested;

    /// <summary>Something the canvas shows changed (a card, an arrow, the selection or the subplan shown).</summary>
    public event EventHandler? Redrawn;

    /// <summary>The tasks the toolbox offers.</summary>
    public IReadOnlyList<string> Toolbox => MaintenancePlans.Tasks;

    public IReadOnlyList<string> Schedules => MaintenancePlans.Schedules;

    /// <summary>The kinds of arrow, as the lists show them (in <see cref="MaintenanceLinkKind"/> order).</summary>
    public IReadOnlyList<string> Kinds { get; } = [.. Enum.GetValues<MaintenanceLinkKind>().Select(MaintenanceArrow.KindName)];

    /// <summary>The kind of the selected arrow, as an index of <see cref="Kinds"/>.</summary>
    public int ArrowKindIndex
    {
        get => (int)(SelectedArrow?.Kind ?? MaintenanceLinkKind.Success);
        set
        {
            // The list also writes its first entry back as it appears, with no arrow selected.
            if (SelectedArrow is { } arrow)
            {
                arrow.Kind = (MaintenanceLinkKind)Math.Max(0, value);
            }
        }
    }

    /// <summary>The kind new arrows get, as an index of <see cref="Kinds"/>.</summary>
    public int NewKindIndex
    {
        get => (int)NewArrowKind;
        set => NewArrowKind = (MaintenanceLinkKind)Math.Max(0, value);
    }

    public ObservableCollection<string> Operators { get; } = [string.Empty];

    public ObservableCollection<MaintenanceSubplanDesign> Subplans { get; } = [];

    private List<string> _databases = [];

    [ObservableProperty]
    public partial string PlanName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubplan))]
    public partial MaintenanceSubplanDesign? Subplan { get; set; }

    public bool HasSubplan => Subplan is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNode), nameof(HasSelection))]
    public partial MaintenanceTaskNode? SelectedNode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArrow), nameof(HasSelection), nameof(ArrowKindIndex))]
    public partial MaintenanceArrow? SelectedArrow { get; set; }

    public bool HasNode => SelectedNode is not null;

    public bool HasArrow => SelectedArrow is not null;

    public bool HasSelection => HasNode || HasArrow;

    /// <summary>The kind new arrows get.</summary>
    [ObservableProperty]
    public partial MaintenanceLinkKind NewArrowKind { get; set; } = MaintenanceLinkKind.Success;

    /// <summary>The script saving runs, or what keeps the plan from being saved.</summary>
    [ObservableProperty]
    public partial string Script { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; set; } = string.Empty;

    public bool HasProblem => Problem.Length > 0;

    partial void OnPlanNameChanged(string value) => Update();

    partial void OnSubplanChanged(MaintenanceSubplanDesign? value) => Select(null);

    protected override async Task LoadAsync()
    {
        _databases = [.. (await QueryAsync("SELECT name FROM sys.databases WHERE name <> N'tempdb' AND state = 0 ORDER BY name").ConfigureAwait(true)).Select(r => Text(r[0]))];
        var operators = await QueryAsync("SELECT name FROM msdb.dbo.sysoperators ORDER BY name").ConfigureAwait(true);
        Operators.Clear();
        Operators.Add(string.Empty);
        foreach (var row in operators)
        {
            Operators.Add(Text(row[0]));
        }

        var rows = _plan is { } plan ? await QueryAsync(MaintenancePlans.DesignQuery(plan)).ConfigureAwait(true) : [];
        Subplans.Clear();
        _loadedJobs.Clear();
        foreach (var job in rows.Select(r => r.Select(Text).ToArray()).GroupBy(r => r[0], StringComparer.Ordinal))
        {
            _loadedJobs.Add(job.Key);
            Watch(MaintenanceSubplanDesign.Load(_plan!, [.. job], _databases));
        }

        if (Subplans.Count == 0)
        {
            AddSubplan();
        }

        Subplan = Subplans[0];
        Update();
    }

    private MaintenanceSubplanDesign Watch(MaintenanceSubplanDesign subplan)
    {
        subplan.Changed += (_, _) => Update();
        Subplans.Add(subplan);
        return subplan;
    }

    /// <summary>A new empty subplan, shown.</summary>
    [RelayCommand]
    public void AddSubplan()
    {
        var number = 1;
        while (Subplans.Any(s => s.Name == $"Subplan_{number}"))
        {
            number++;
        }

        Subplan = Watch(new MaintenanceSubplanDesign($"Subplan_{number}", _databases, []));
        Update();
    }

    /// <summary>The shown subplan taken out of the plan (its job is dropped when the plan is saved).</summary>
    [RelayCommand]
    public void RemoveSubplan()
    {
        var index = Subplans.IndexOf(Subplan!);
        Subplans.Remove(Subplan!);
        Subplan = Subplans.Count == 0 ? null : Subplans[Math.Min(index, Subplans.Count - 1)];
        Update();
    }

    /// <summary>A task dropped from the toolbox at a point of the canvas (or clicked: the next free place), selected.</summary>
    public void Drop(string task, double? x = null, double? y = null)
    {
        var subplan = Subplan!;
        var place = subplan.NextPlace();
        Select(subplan.Add(task, x ?? place.X, y ?? place.Y));
    }

    [RelayCommand]
    public void AddTask(string task) => Drop(task);

    /// <summary>An arrow drawn from one card to another, of the kind new arrows get, selected.</summary>
    public void Connect(MaintenanceTaskNode from, MaintenanceTaskNode to) => Select(Subplan!.Connect(from, to, NewArrowKind));

    /// <summary>Selects a card, an arrow, or nothing.</summary>
    public void Select(object? item)
    {
        if (SelectedNode is { } node)
        {
            node.IsSelected = false;
        }

        if (SelectedArrow is { } arrow)
        {
            arrow.IsSelected = false;
        }

        SelectedNode = item as MaintenanceTaskNode;
        SelectedArrow = item as MaintenanceArrow;
        if (SelectedNode is { } selectedNode)
        {
            selectedNode.IsSelected = true;
        }

        if (SelectedArrow is { } selectedArrow)
        {
            selectedArrow.IsSelected = true;
        }

        Subplan?.OnChanged();
    }

    /// <summary>Deletes the selected card (with its arrows) or arrow.</summary>
    [RelayCommand]
    public void DeleteSelected()
    {
        if (SelectedNode is { } node)
        {
            Subplan!.Remove(node);
        }
        else if (SelectedArrow is { } arrow)
        {
            Subplan!.Remove(arrow);
        }

        Select(null);
    }

    /// <summary>Lays the shown subplan's cards out in columns along the arrows.</summary>
    [RelayCommand]
    public void Arrange() => Subplan!.Arrange();

    /// <summary>Follows a change: the script, or the first thing that keeps the plan from being saved.</summary>
    private void Update()
    {
        var (problem, statements) = Build();
        Problem = problem;
        Script = string.Join("\nGO\n", statements);
        Redrawn?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The statements saving runs: the jobs of subplans removed or renamed (or of the whole plan, renamed) dropped, then
    /// each subplan's job made; or the first problem.
    /// </summary>
    internal (string Problem, IReadOnlyList<string> Statements) Build()
    {
        var plan = PlanName.Trim();
        if (plan.Length == 0)
        {
            return (Loc.Instance["Ms.Designer.NoPlanName"], []);
        }

        if (Subplans.Count == 0)
        {
            return (Loc.Instance["Ms.Designer.NoSubplans"], []);
        }

        var statements = new List<string>();
        var jobs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var design in Subplans)
        {
            var subplan = design.ToSubplan(plan);
            var problem = subplan.Name.Length == 0 ? "Ms.Designer.NoSubplanName"
                : !jobs.Add(subplan.Job) ? "Ms.Designer.SameName"
                : subplan.Tasks.Count == 0 ? "Ms.Designer.NoTasks"
                : MaintenancePlans.Problem(subplan.Tasks, subplan.Links!) is var flow and not MaintenanceFlowProblem.None ? "Ms.Designer." + flow
                : subplan.Databases.Count == 0 ? "Ms.Designer.NoDatabases"
                : null;
            if (problem is not null)
            {
                return (Loc.Instance.Format(problem, subplan.Name), []);
            }

            statements.AddRange(MaintenancePlans.Create(subplan));
        }

        return (string.Empty, [.. _loadedJobs.Where(j => !jobs.Contains(j)).Order(StringComparer.Ordinal).Select(MaintenancePlans.Drop), .. statements]);
    }

    /// <summary>Saves the plan: shows the statements, asks, runs them and loads the plan again from its jobs.</summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        var (problem, statements) = Build();
        if (problem.Length > 0)
        {
            Status = problem;
            StatusIsError = true;
            return;
        }

        var loaded = _plan;
        _plan = PlanName.Trim();
        if (!await RunAsync(statements, "Ms.Designer.Save").ConfigureAwait(true))
        {
            _plan = loaded;
        }
    }

    /// <summary>Opens the script saving runs in a console.</summary>
    [RelayCommand]
    public void OpenScript() => ScriptRequested!.Invoke(this, Script); // the main window listens to every designer it opens
}
