using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.Admin;
using Dude.Tools.Backup;

namespace Dude.App.ViewModels;

/// <summary>An option of the options file editor: set in the file or not, and its value.</summary>
public sealed partial class OptionRow : ObservableObject
{
    public OptionRow(string name, string description, string? example, string? value)
    {
        Name = name;
        Description = description;
        Example = example ?? string.Empty;
        WasSet = value is not null;
        WasValue = value ?? string.Empty;
        IsSet = WasSet;
        Value = WasValue;
    }

    public string Name { get; }

    public string Description { get; }

    public string Example { get; }

    public bool WasSet { get; }

    public string WasValue { get; }

    [ObservableProperty]
    public partial bool IsSet { get; set; }

    [ObservableProperty]
    public partial string Value { get; set; }

    public bool IsChanged => IsSet != WasSet || (IsSet && Value != WasValue);

    public string SetName => Loc.Instance.Format("Options.SetOf", Name);

    public string ValueName => Loc.Instance.Format("Options.ValueOf", Name);

    /// <summary>Typing a value sets the option.</summary>
    partial void OnValueChanged(string value)
    {
        if (value.Length > 0)
        {
            IsSet = true;
        }
    }
}

/// <summary>A tab of the options file editor: the options of one category that match the search.</summary>
public sealed class OptionCategoryTab(OptionCategory category)
{
    public OptionCategory Category => category;

    public string Title => Loc.Instance["Options.Category." + category];

    public List<OptionRow> All { get; } = [];

    public ObservableCollection<OptionRow> Visible { get; } = [];

    internal void Show(string search)
    {
        Visible.Clear();
        foreach (var row in All.Where(r => search.Length == 0 || r.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || r.Description.Contains(search, StringComparison.OrdinalIgnoreCase)))
        {
            Visible.Add(row);
        }
    }
}

/// <summary>
/// Controls a MySQL server's host: start, stop and status commands (customisable, run locally or over ssh) with a log
/// of what they printed, and the options file edited by category. Works while the server is down: it does not connect.
/// </summary>
public sealed partial class MySqlServerControlViewModel : SourceDocument
{
    public const string KindName = "server-control";

    /// <summary>The groups a server and its clients read, offered even when the file has none of them yet.</summary>
    public static IReadOnlyList<string> CommonGroups { get; } = ["mysqld", "client", "mysql", "mysqldump", "mysqld_safe", "mariadb", "server"];

    private MySqlOptionsFile? _file;

    public MySqlServerControlViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Control.Title", source.Name))
    {
        Hosts = [new(ControlHost.Local, Loc.Instance["Control.Local"]), new(ControlHost.Ssh, Loc.Instance["Control.Ssh"])];
        var settings = ServerControlSettings.FromDictionary(Services.SavedTasks.Defaults(SettingsKey), ServerControlSettings.DefaultsFor(OperatingSystem.IsWindows()));
        Host = Hosts.First(h => h.Value == settings.Host);
        SshHost = settings.SshHost.Length > 0 ? settings.SshHost : Source.Host;
        SshPort = settings.SshPort;
        SshUser = settings.SshUser;
        SshKey = settings.SshKey;
        SshKnownHosts = settings.SshKnownHosts;
        SshAcceptNewHostKeys = settings.SshAcceptNewHostKeys;
        StartLine = settings.Start;
        StopLine = settings.Stop;
        StatusLine = settings.Status;
        OptionsFile = settings.OptionsFile;
        Categories = [.. Enum.GetValues<OptionCategory>().Select(c => new OptionCategoryTab(c))];
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Control.Title", source.Name);

    private string SettingsKey => $"server-control:{Source.Id:N}";

    /// <summary>Runs a process to the end (the real runner; tests may swap it).</summary>
    internal Func<ProcessPlan, Action<string>, CancellationToken, Task<int>> Runner { get; set; } = ProcessRunner.RunAsync;

    /// <summary>Asks before stopping the server or writing the options file (title, message); null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Asks for the name of an option to add (title, initial text).</summary>
    public Func<string, string, Task<string?>>? AskName { get; set; }

    public IReadOnlyList<Choice<ControlHost>> Hosts { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSsh))]
    public partial Choice<ControlHost> Host { get; set; }

    public bool IsSsh => Host.Value == ControlHost.Ssh;

    [ObservableProperty]
    public partial string SshHost { get; set; }

    [ObservableProperty]
    public partial int SshPort { get; set; }

    [ObservableProperty]
    public partial string SshUser { get; set; }

    [ObservableProperty]
    public partial string SshKey { get; set; }

    /// <summary>The known-hosts file ssh checks the host's key against (~/.ssh/known_hosts by default).</summary>
    [ObservableProperty]
    public partial string SshKnownHosts { get; set; }

    [ObservableProperty]
    public partial bool SshAcceptNewHostKeys { get; set; }

    [ObservableProperty]
    public partial string StartLine { get; set; }

    [ObservableProperty]
    public partial string StopLine { get; set; }

    [ObservableProperty]
    public partial string StatusLine { get; set; }

    [ObservableProperty]
    public partial string OptionsFile { get; set; }

    /// <summary>Running, stopped or not known yet.</summary>
    [ObservableProperty]
    public partial string State { get; private set; } = Loc.Instance["Control.Unknown"];

    [ObservableProperty]
    public partial bool? IsServerRunning { get; private set; }

    /// <summary>What the commands printed, with the time and exit code of each.</summary>
    public ObservableCollection<string> Log { get; } = [];

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    // ---- Options file ----------------------------------------------------------------------

    public ObservableCollection<string> Groups { get; } = [];

    [ObservableProperty]
    public partial string? Group { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    public IReadOnlyList<OptionCategoryTab> Categories { get; }

    [ObservableProperty]
    public partial bool IsFileLoaded { get; private set; }

    internal ServerControlSettings Settings() => new()
    {
        Host = Host.Value,
        SshHost = SshHost,
        SshPort = SshPort,
        SshUser = SshUser,
        SshKey = SshKey,
        SshKnownHosts = SshKnownHosts,
        SshAcceptNewHostKeys = SshAcceptNewHostKeys,
        Start = StartLine,
        Stop = StopLine,
        Status = StatusLine,
        OptionsFile = OptionsFile,
    };

    [RelayCommand]
    public void SaveSettings()
    {
        Services.SavedTasks.SetDefaults(SettingsKey, Settings().ToDictionary());
        Status = Loc.Instance["Control.Saved"];
        StatusIsError = false;
    }

    [RelayCommand]
    public async Task Start()
    {
        if (await RunAsync(StartLine).ConfigureAwait(true))
        {
            await CheckStatus().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task Stop()
    {
        if (Confirm is { } ask && !await ask(Loc.Instance["Control.Stop"], Loc.Instance.Format("Control.StopConfirm", Source.Name)).ConfigureAwait(true))
        {
            return;
        }

        if (await RunAsync(StopLine).ConfigureAwait(true))
        {
            await CheckStatus().ConfigureAwait(true);
        }
    }

    /// <summary>Runs the status command: exit code 0 means the server runs.</summary>
    [RelayCommand]
    public async Task CheckStatus()
    {
        var code = await ExecuteAsync(StatusLine).ConfigureAwait(true);
        IsServerRunning = code is null ? null : code == 0;
        State = Loc.Instance[IsServerRunning switch { true => "Control.Running", false => "Control.Stopped", null => "Control.Unknown" }];
    }

    [RelayCommand]
    public void ClearLog() => Log.Clear();

    /// <summary>Runs a command; false when it could not start or exited with an error.</summary>
    private async Task<bool> RunAsync(string commandLine) => await ExecuteAsync(commandLine).ConfigureAwait(true) == 0;

    private async Task<int?> ExecuteAsync(string commandLine)
    {
        SaveSettings();
        if (commandLine.Trim().Length == 0)
        {
            Status = Loc.Instance["Control.NoCommand"];
            StatusIsError = true;
            return null;
        }

        IsBusy = true;
        Log.Add($"[{DateTime.Now.ToString("T", CultureInfo.CurrentCulture)}] $ {commandLine}");
        try
        {
            var code = await Runner(ServerControl.Command(Settings(), commandLine, OperatingSystem.IsWindows()), Log.Add, CancellationToken.None).ConfigureAwait(true);
            Log.Add(Loc.Instance.Format("Control.ExitCode", code));
            Status = Loc.Instance.Format("Control.ExitCode", code);
            StatusIsError = code != 0;
            return code;
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidOperationException)
        {
            Log.Add(e.Message);
            Status = e.Message;
            StatusIsError = true;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Options file ----------------------------------------------------------------------

    /// <summary>Reads the options file (locally, or with cat over ssh).</summary>
    [RelayCommand]
    public async Task LoadOptions()
    {
        SaveSettings();
        try
        {
            string text;
            if (IsSsh)
            {
                var lines = new List<string>();
                var code = await Runner(ServerControl.ReadRemote(Settings(), OptionsFile), lines.Add, CancellationToken.None).ConfigureAwait(true);
                if (code != 0)
                {
                    throw new IOException(string.Join('\n', lines));
                }

                text = string.Join('\n', lines);
            }
            else
            {
                text = await File.ReadAllTextAsync(OptionsFile).ConfigureAwait(true);
            }

            _file = MySqlOptionsFile.Parse(text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or FileNotFoundException)
        {
            Status = e.Message;
            StatusIsError = true;
            return;
        }

        IsFileLoaded = true;
        Groups.Clear();
        foreach (var group in _file.Groups.Concat(CommonGroups).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Groups.Add(group);
        }

        var current = Group;
        Group = Groups.FirstOrDefault(g => string.Equals(g, current, StringComparison.OrdinalIgnoreCase)) ?? Groups.First(g => g is "mysqld" or "server" or "mariadb");
        ShowGroup();
        Status = Loc.Instance.Format("Options.Loaded", OptionsFile);
        StatusIsError = false;
    }

    partial void OnGroupChanged(string? value) => ShowGroup();

    partial void OnSearchChanged(string value)
    {
        foreach (var tab in Categories)
        {
            tab.Show(value.Trim());
        }
    }

    /// <summary>The group's options in their categories; server groups also offer the common options not set yet.</summary>
    private void ShowGroup()
    {
        if (_file is not { } file || Group is not { } group)
        {
            return;
        }

        foreach (var tab in Categories)
        {
            tab.All.Clear();
        }

        var present = file.Options.Where(o => string.Equals(o.Group, group, StringComparison.OrdinalIgnoreCase))
            .GroupBy(o => MySqlOptionsFile.Normalize(o.Name)).Select(g => g.Last()).ToList();
        var server = group.StartsWith("mysqld", StringComparison.OrdinalIgnoreCase) || group is "server" or "mariadb";
        foreach (var option in present)
        {
            var known = MySqlOptionsCatalog.Options.FirstOrDefault(k => k.Name == MySqlOptionsFile.Normalize(option.Name));
            Tab(MySqlOptionsCatalog.CategoryOf(option.Name)).All.Add(new OptionRow(option.Name, known?.Description ?? string.Empty, known?.Example, option.Value ?? string.Empty));
        }

        if (server)
        {
            foreach (var known in MySqlOptionsCatalog.Options.Where(k => present.All(p => MySqlOptionsFile.Normalize(p.Name) != k.Name)))
            {
                Tab(known.Category).All.Add(new OptionRow(known.Name, known.Description, known.Example, null));
            }
        }

        foreach (var tab in Categories)
        {
            tab.All.Sort((a, b) => string.CompareOrdinal(MySqlOptionsFile.Normalize(a.Name), MySqlOptionsFile.Normalize(b.Name)));
            tab.Show(Search.Trim());
        }
    }

    private OptionCategoryTab Tab(OptionCategory category) => Categories.First(c => c.Category == category);

    /// <summary>Adds an option the catalogue does not list to the group (it shows under Other).</summary>
    [RelayCommand]
    public async Task AddOption()
    {
        if (Group is null || AskName is null || await AskName(Loc.Instance["Options.Add"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var row = new OptionRow(name.Trim(), string.Empty, null, null) { IsSet = true };
        var tab = Tab(MySqlOptionsCatalog.CategoryOf(name));
        tab.All.Add(row);
        tab.Show(Search.Trim());
    }

    /// <summary>The file with the group's changes applied (null when nothing changed).</summary>
    internal string? Changed()
    {
        if (_file is not { } file || Group is not { } group)
        {
            return null;
        }

        var rows = Categories.SelectMany(c => c.All).Where(r => r.IsChanged).ToList();
        if (rows.Count == 0)
        {
            return null;
        }

        var edited = MySqlOptionsFile.Parse(file.ToString());
        foreach (var row in rows)
        {
            if (row.IsSet)
            {
                edited.Set(group, row.Name, row.Value.Length == 0 ? null : row.Value);
            }
            else
            {
                edited.Remove(group, row.Name);
            }
        }

        return edited.ToString();
    }

    /// <summary>Writes the changed options back to the file after asking.</summary>
    [RelayCommand]
    public async Task SaveOptions()
    {
        if (Changed() is not { } text)
        {
            Status = Loc.Instance["Admin.NoChanges"];
            StatusIsError = false;
            return;
        }

        if (Confirm is { } ask && !await ask(Loc.Instance["Options.Save"], Loc.Instance.Format("Options.SaveConfirm", OptionsFile)).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            if (IsSsh)
            {
                var lines = new List<string>();
                if (await Runner(ServerControl.WriteRemote(Settings(), OptionsFile, text), lines.Add, CancellationToken.None).ConfigureAwait(true) != 0)
                {
                    throw new IOException(string.Join('\n', lines));
                }
            }
            else
            {
                await File.WriteAllTextAsync(OptionsFile, text).ConfigureAwait(true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            Status = e.Message;
            StatusIsError = true;
            return;
        }

        await LoadOptions().ConfigureAwait(true);
        Status = Loc.Instance.Format("Options.Saved", OptionsFile);
    }
}
