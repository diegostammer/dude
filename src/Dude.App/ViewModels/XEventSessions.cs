using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>
/// Extended Events of a SQL Server: the sessions started, stopped, dropped and watched; the XEvent Profiler's quick
/// sessions; a new session made in a dialog or step by step in a wizard, from a template or from the event library;
/// .xel files on the server opened; and Profiler traces run on Extended Events.
/// </summary>
public sealed partial class XEventSessionsViewModel : SqlServerToolDocument
{
    public const string KindName = "xevents";

    /// <summary>The wizard's pages: general, events, data storage, advanced.</summary>
    public const int LastPage = 3;

    private List<string> _catalog = [];
    private List<RoleChoice> _actions = [];
    private string _logFolder = "/var/opt/mssql/log/";

    public XEventSessionsViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "XEvents.Title")
    {
    }

    public ObservableCollection<XeSessionRow> Sessions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSession))]
    public partial XeSessionRow? SelectedSession { get; set; }

    public bool HasSession => SelectedSession is not null;

    /// <summary>The templates, Blank first.</summary>
    public static IReadOnlyList<Choice<XeTemplate?>> Templates { get; } =
        [new(null, Loc.Instance["XEvents.Template.Blank"]), .. ExtendedEvents.Templates.Select(t => new Choice<XeTemplate?>(t, Loc.Instance["XEvents.Template." + t.Key]))];

    /// <summary>The templates of a trace (a trace needs events).</summary>
    public static IReadOnlyList<Choice<XeTemplate?>> TraceTemplates { get; } = [.. Templates.Skip(1)];

    protected override async Task LoadAsync()
    {
        var log = TSql.Text((await QueryAsync("SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('ErrorLogFileName'))").ConfigureAwait(true))[0][0]) ?? string.Empty;
        _logFolder = log[..(log.LastIndexOfAny(['/', '\\']) + 1)];
        var name = SelectedSession?.Name;
        var sessions = (await QueryAsync(ExtendedEvents.SessionsQuery).ConfigureAwait(true)).Select(ExtendedEvents.Session).ToList();
        Sessions.Clear();
        foreach (var session in sessions)
        {
            Sessions.Add(session);
        }

        SelectedSession = Sessions.FirstOrDefault(s => s.Name == name);
        Status = Loc.Instance.Format("XEvents.Loaded", Sessions.Count);
    }

    private Task Act(Func<string, string> script, string doneKey) => SelectedSession is not { } session ? Task.CompletedTask
        : TryAsync(async () =>
        {
            await QueryAsync(script(session.Name)).ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);
        }, Loc.Instance.Format(doneKey, session.Name));

    [RelayCommand]
    public Task StartSession() => Act(ExtendedEvents.Start, "XEvents.Started");

    [RelayCommand]
    public Task StopSession() => Act(ExtendedEvents.Stop, "XEvents.Stopped");

    [RelayCommand]
    public async Task DropSession()
    {
        if (SelectedSession is { } session
            && (Confirm is not { } confirm || await confirm(Loc.Instance["Agent.Delete"], Loc.Instance.Format("Agent.DeleteConfirm", session.Name)).ConfigureAwait(true)))
        {
            await Act(ExtendedEvents.Drop, "XEvents.Dropped").ConfigureAwait(true);
        }
    }

    /// <summary>Watches the selected session: its ring buffer live, or else the files of its event_file target.</summary>
    [RelayCommand]
    public Task Watch() => SelectedSession is not { } session ? Task.CompletedTask
        : TryAsync(async () =>
        {
            if (session.Targets.Contains("ring_buffer", StringComparison.Ordinal))
            {
                OpenViewer(session.Name, null, trace: false);
                return;
            }

            var file = (await QueryAsync(ExtendedEvents.FileTargetQuery(session.Name)).ConfigureAwait(true)).Select(r => TSql.Text(r[0])).FirstOrDefault()
                ?? throw new InvalidOperationException(Loc.Instance["XEvents.NoTarget"]);
            OpenViewer(session.Name, ExtendedEvents.FilePattern(file), trace: false);
        });

    /// <summary>Opens .xel files on the server, by a path with wildcards.</summary>
    [RelayCommand]
    public async Task OpenFile()
    {
        if (AskText is { } ask && await ask(Loc.Instance["XEvents.OpenFilePrompt"], _logFolder + "*.xel").ConfigureAwait(true) is { Length: > 0 } path)
        {
            OpenViewer(null, ExtendedEvents.FilePattern(path), trace: false);
        }
    }

    private void OpenViewer(string? session, string? file, bool trace) => OpenDocument?.Invoke(new XEventViewerViewModel(Services, Source, session, file, trace));

    /// <summary>The XEvent Profiler's quick session of a template: made when missing, started, watched.</summary>
    [RelayCommand]
    public Task QuickSession(string template) => TryAsync(async () =>
    {
        var name = ExtendedEvents.QuickSessionName(template);
        await LoadAsync().ConfigureAwait(true);
        if (Sessions.FirstOrDefault(s => s.Name == name) is not { } session)
        {
            await QueryAsync(ExtendedEvents.Create(ExtendedEvents.FromTemplate(name, ExtendedEvents.Templates.Single(t => t.Key == template)))).ConfigureAwait(true);
            session = new XeSessionRow(name, false, false, 0, "ring_buffer");
        }

        if (!session.Running)
        {
            await QueryAsync(ExtendedEvents.Start(name)).ConfigureAwait(true);
        }

        await LoadAsync().ConfigureAwait(true);
        OpenViewer(name, null, trace: false);
    });

    // The new session editor, as a dialog (every page at once) or as a wizard (a page at a time).

    [ObservableProperty]
    public partial bool IsEditing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGeneral), nameof(ShowsEvents), nameof(ShowsStorage), nameof(ShowsOptions), nameof(CanBack), nameof(CanNext), nameof(CanFinish))]
    public partial bool IsWizard { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGeneral), nameof(ShowsEvents), nameof(ShowsStorage), nameof(ShowsOptions), nameof(CanBack), nameof(CanNext), nameof(CanFinish))]
    public partial int Page { get; private set; }

    public bool ShowsGeneral => !IsWizard || Page == 0;

    public bool ShowsEvents => !IsWizard || Page == 1;

    public bool ShowsStorage => !IsWizard || Page == 2;

    public bool ShowsOptions => !IsWizard || Page == LastPage;

    public bool CanBack => IsWizard && Page > 0;

    public bool CanNext => IsWizard && Page < LastPage;

    public bool CanFinish => !IsWizard || Page == LastPage;

    [ObservableProperty]
    public partial string SessionName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Choice<XeTemplate?> Template { get; set; } = Templates[0];

    [ObservableProperty]
    public partial string EventSearch { get; set; } = string.Empty;

    /// <summary>The event library, narrowed by the search.</summary>
    public ObservableCollection<string> AvailableEvents { get; } = [];

    [ObservableProperty]
    public partial string? SelectedAvailable { get; set; }

    public ObservableCollection<string> ChosenEvents { get; } = [];

    [ObservableProperty]
    public partial string? SelectedChosen { get; set; }

    [ObservableProperty]
    public partial string ActionSearch { get; set; } = string.Empty;

    /// <summary>The global fields (actions), narrowed by the search; ticked ones are collected with every event.</summary>
    public ObservableCollection<RoleChoice> Actions { get; } = [];

    [ObservableProperty]
    public partial string Predicate { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RingBuffer { get; set; } = true;

    [ObservableProperty]
    public partial bool ToFile { get; set; }

    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial decimal? MaxFileMb { get; set; } = 100;

    [ObservableProperty]
    public partial bool StartWithServer { get; set; }

    [ObservableProperty]
    public partial bool TrackCausality { get; set; }

    [ObservableProperty]
    public partial decimal? Latency { get; set; } = 1;

    [ObservableProperty]
    public partial bool StartNow { get; set; } = true;

    [ObservableProperty]
    public partial bool WatchNow { get; set; } = true;

    partial void OnEventSearchChanged(string value) => ShowEvents();

    partial void OnActionSearchChanged(string value) => ShowActions();

    partial void OnSessionNameChanged(string value) => FilePath = _logFolder + value + ".xel";

    partial void OnTemplateChanged(Choice<XeTemplate?> value)
    {
        ChosenEvents.Clear();
        foreach (var e in value.Value?.Events ?? [])
        {
            ChosenEvents.Add(e);
        }

        var actions = value.Value?.Actions ?? [];
        foreach (var action in _actions)
        {
            action.IsChecked = actions.Contains(action.Name);
        }
    }

    private void ShowEvents() => SqlAgentViewModel.Sync(AvailableEvents, _catalog.Where(e => e.Contains(EventSearch.Trim(), StringComparison.OrdinalIgnoreCase)));

    private void ShowActions()
    {
        Actions.Clear();
        foreach (var action in _actions.Where(a => a.Name.Contains(ActionSearch.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            Actions.Add(action);
        }
    }

    [RelayCommand]
    public Task NewSession() => Edit(wizard: false);

    [RelayCommand]
    public Task NewSessionWizard() => Edit(wizard: true);

    private Task Edit(bool wizard) => TryAsync(async () =>
    {
        if (_catalog.Count == 0)
        {
            _catalog = [.. (await QueryAsync(ExtendedEvents.CatalogQuery("event")).ConfigureAwait(true)).Select(r => TSql.Text(r[0])!)];
            _actions = [.. (await QueryAsync(ExtendedEvents.CatalogQuery("action")).ConfigureAwait(true)).Select(r => new RoleChoice(TSql.Text(r[0])!, false))];
        }

        IsWizard = wizard;
        Page = 0;
        SessionName = "session_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        Template = Templates[1];
        OnTemplateChanged(Template);
        EventSearch = string.Empty;
        ActionSearch = string.Empty;
        ShowEvents();
        ShowActions();
        Predicate = string.Empty;
        RingBuffer = true;
        ToFile = false;
        IsEditing = true;
    });

    [RelayCommand]
    public void Back() => Page = Math.Max(Page - 1, 0);

    [RelayCommand]
    public void Next() => Page = Math.Min(Page + 1, LastPage);

    [RelayCommand]
    public void CancelEdit() => IsEditing = false;

    [RelayCommand]
    public void AddEvent()
    {
        if (SelectedAvailable is { } e && !ChosenEvents.Contains(e))
        {
            ChosenEvents.Add(e);
        }
    }

    [RelayCommand]
    public void RemoveEvent()
    {
        if (SelectedChosen is { } e)
        {
            ChosenEvents.Remove(e);
        }
    }

    /// <summary>The session the editor describes.</summary>
    public XeSessionSpec Spec()
    {
        var actions = _actions.Where(a => a.IsChecked).Select(a => a.Name).ToList();
        return new XeSessionSpec(SessionName.Trim(), [.. ChosenEvents.Select(e => new XeEventSpec(e, actions, Predicate))])
        {
            RingBuffer = RingBuffer,
            FilePath = ToFile ? FilePath.Trim() : string.Empty,
            MaxFileMb = (long)(MaxFileMb ?? 100),
            MaxDispatchLatencySeconds = (long)(Latency ?? 1),
            StartWithServer = StartWithServer,
            TrackCausality = TrackCausality,
        };
    }

    /// <summary>Opens the CREATE EVENT SESSION script in a console.</summary>
    [RelayCommand]
    public void ScriptSession() => _ = TryAsync(() =>
    {
        OpenConsole?.Invoke(ExtendedEvents.Create(Spec()));
        return Task.CompletedTask;
    });

    /// <summary>Makes the session, then starts and watches it when asked to.</summary>
    [RelayCommand]
    public Task CreateSession()
    {
        var name = SessionName.Trim();
        return TryAsync(async () =>
        {
            await QueryAsync(ExtendedEvents.Create(Spec())).ConfigureAwait(true);
            if (StartNow)
            {
                await QueryAsync(ExtendedEvents.Start(name)).ConfigureAwait(true);
            }

            IsEditing = false;
            await LoadAsync().ConfigureAwait(true);
            SelectedSession = Sessions.First(s => s.Name == name);
            if (StartNow && WatchNow)
            {
                await Watch().ConfigureAwait(true);
            }
        }, Loc.Instance.Format("XEvents.Created", name));
    }

    // Profiler traces: a template's events, filtered, in a session of their own that goes when the trace stops.

    [ObservableProperty]
    public partial bool IsTracing { get; private set; }

    [ObservableProperty]
    public partial Choice<XeTemplate?> TraceTemplate { get; set; } = TraceTemplates[0];

    [ObservableProperty]
    public partial string TraceDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TraceApplication { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TraceLogin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial decimal? TraceMinDuration { get; set; }

    [RelayCommand]
    public void NewTrace()
    {
        TraceDatabase = Source.Database ?? string.Empty;
        IsTracing = true;
    }

    [RelayCommand]
    public void CancelTrace() => IsTracing = false;

    [RelayCommand]
    public Task RunTrace()
    {
        var name = "DUDE_Trace_" + Guid.NewGuid().ToString("N")[..8];
        var filters = new TraceFilters
        {
            Database = TraceDatabase.Trim(),
            Application = TraceApplication.Trim(),
            Login = TraceLogin.Trim(),
            MinDurationMs = (long)(TraceMinDuration ?? 0),
        };
        return TryAsync(async () =>
        {
            await QueryAsync(ExtendedEvents.Create(ExtendedEvents.Trace(name, TraceTemplate.Value!, filters))).ConfigureAwait(true);
            await QueryAsync(ExtendedEvents.Start(name)).ConfigureAwait(true);
            IsTracing = false;
            await LoadAsync().ConfigureAwait(true);
            OpenViewer(name, null, trace: true);
        }, Loc.Instance.Format("XEvents.TraceStarted", name));
    }
}
