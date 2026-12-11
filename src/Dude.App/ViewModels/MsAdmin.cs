using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>What a field of a SQL Server task form edits.</summary>
public enum MsFieldKind
{
    Text,
    Secret,
    Lines,
    Check,
    Choice,
    Items,
}

/// <summary>A name ticked or not in a list field (roles of a login, databases it maps to, action groups).</summary>
public sealed partial class MsItem(string name, bool isChecked = false) : ObservableObject
{
    public string Name => name;

    /// <summary>As loaded, to know what changed.</summary>
    public bool WasChecked { get; } = isChecked;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isChecked;
}

/// <summary>
/// A field of a task form. Its label is a localization key or, for a field that sets one T-SQL clause, the clause's own
/// keyword (CHECK_POLICY, COMPRESSION), which reads the same in every language.
/// </summary>
public sealed partial class MsField : ObservableObject
{
    public MsField(string key, MsFieldKind kind, string label, string text = "", IEnumerable<string>? options = null)
    {
        Key = key;
        Kind = kind;
        Label = Loc.Instance[label];
        Text = text;
        foreach (var option in options ?? [])
        {
            Options.Add(option);
        }

        Choice = kind == MsFieldKind.Choice ? (Options.Contains(text) ? text : Options.FirstOrDefault()) : null;
    }

    public string Key { get; }

    public MsFieldKind Kind { get; }

    public string Label { get; }

    public bool IsText => Kind == MsFieldKind.Text;

    public bool IsSecret => Kind == MsFieldKind.Secret;

    public bool IsLines => Kind == MsFieldKind.Lines;

    public bool IsCheck => Kind == MsFieldKind.Check;

    public bool IsChoice => Kind == MsFieldKind.Choice;

    public bool IsItems => Kind == MsFieldKind.Items;

    [ObservableProperty]
    public partial string Text { get; set; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    public partial string? Choice { get; set; }

    [ObservableProperty]
    public partial bool IsShown { get; set; } = true;

    public ObservableCollection<string> Options { get; } = [];

    public ObservableCollection<MsItem> Items { get; } = [];

    /// <summary>When the field applies (a password only for logins with one).</summary>
    public Func<MsTask, bool>? ShownWhen { get; private set; }

    public MsField When(Func<MsTask, bool> shown)
    {
        ShownWhen = shown;
        return this;
    }

    /// <summary>The choices follow other fields (the compute sizes of the service tier picked).</summary>
    public Func<MsTask, IReadOnlyList<string>>? OptionsWhen { get; private set; }

    public MsField OptionsFrom(Func<MsTask, IReadOnlyList<string>> options)
    {
        OptionsWhen = options;
        return this;
    }

    /// <summary>The names listed follow other fields (the columns of the table picked).</summary>
    public Func<MsTask, IReadOnlyList<string>>? ItemsWhen { get; private set; }

    public MsField ItemsFrom(Func<MsTask, IReadOnlyList<string>> names)
    {
        ItemsWhen = names;
        return this;
    }

    /// <summary>Lists new names, none ticked, unless they are the ones listed; true when they changed.</summary>
    internal bool Refill(IReadOnlyList<string> names)
    {
        if (Items.Select(i => i.Name).SequenceEqual(names))
        {
            return false;
        }

        Items.Clear();
        foreach (var name in names)
        {
            Items.Add(new MsItem(name));
        }

        return true;
    }

    /// <summary>Puts in new choices; the choice stays when it is one of them, else the first is chosen.</summary>
    internal void Offer(IReadOnlyList<string> options)
    {
        if (Options.SequenceEqual(options))
        {
            return;
        }

        var choice = Choice;
        Options.Clear();
        foreach (var option in options)
        {
            Options.Add(option);
        }

        Choice = choice is not null && options.Contains(choice) ? choice : options.FirstOrDefault();
    }

    /// <summary>The value as text: the choice, the text trimmed, or True/False for a check.</summary>
    internal string Value => Kind switch
    {
        MsFieldKind.Check => IsChecked.ToString(),
        MsFieldKind.Choice => Choice ?? string.Empty,
        _ => Text.Trim(),
    };

    public MsField Checked(bool value = true)
    {
        IsChecked = value;
        return this;
    }

    public MsField With(IEnumerable<string> names, IEnumerable<string>? ticked = null)
    {
        var on = new HashSet<string>(ticked ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            Items.Add(new MsItem(name, on.Contains(name)));
        }

        return this;
    }
}

/// <summary>
/// A task form: fields, and the T-SQL statements they make, shown as the user types and run after asking.
/// </summary>
public sealed partial class MsTask : ObservableObject
{
    private readonly Func<MsTask, IEnumerable<string>> _build;
    private readonly Dictionary<string, string> _initial;

    public MsTask(string title, string? database, Func<MsTask, IEnumerable<string>> build, params MsField[] fields)
    {
        Title = title;
        Database = database;
        _build = build;
        Fields = fields;
        _initial = fields.ToDictionary(f => f.Key, f => f.Value);
        foreach (var field in fields)
        {
            field.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(MsField.IsShown))
                {
                    Update();
                }
            };
            foreach (var item in field.Items)
            {
                item.PropertyChanged += (_, _) => Update();
            }
        }

        Update();
    }

    /// <summary>The form's heading, set by the tab from what opened it.</summary>
    public string Title { get; internal set; }

    /// <summary>The database the statements run in (null: master).</summary>
    public string? Database { get; }

    public IReadOnlyList<MsField> Fields { get; }

    public IReadOnlyList<string> Statements { get; private set; } = [];

    [ObservableProperty]
    public partial string Script { get; private set; } = string.Empty;

    /// <summary>Runs after the statements succeed (a file written, a tab opened).</summary>
    public Func<Task>? After { get; init; }

    /// <summary>A line under the title (what the form will do, what it needs).</summary>
    public string Hint { get; init; } = string.Empty;

    /// <summary>The statements are a query whose rows are shown; nothing changes.</summary>
    public bool IsQuery { get; init; }

    /// <summary>The statements run elsewhere (other replicas): the form gives the script, it does not run it.</summary>
    public bool ScriptOnly { get; init; }

    /// <summary>
    /// Runs instead of the statements once the user agreed to them: work that is not only T-SQL (a certificate file
    /// written first, rows copied through an Always Encrypted connection).
    /// </summary>
    public Func<MsAdminViewModel, Task>? Execute { get; init; }

    /// <summary>A field's value as the form opened.</summary>
    public string Initial(string key) => _initial[key];

    public MsField Field(string key) => Fields.First(f => f.Key == key);

    /// <summary>The trimmed text, or the choice, of a field.</summary>
    public string this[string key] => Field(key) is { Kind: MsFieldKind.Choice } field ? field.Choice ?? string.Empty : Field(key).Text.Trim();

    public bool On(string key) => Field(key).IsChecked;

    public IEnumerable<MsItem> Ticked(string key) => Field(key).Items.Where(i => i.IsChecked);

    /// <summary>Items ticked now that were not (added) and the other way round (removed).</summary>
    public (IEnumerable<string> Added, IEnumerable<string> Removed) Changes(string key) =>
        (Field(key).Items.Where(i => i.IsChecked && !i.WasChecked).Select(i => i.Name), Field(key).Items.Where(i => !i.IsChecked && i.WasChecked).Select(i => i.Name));

    private bool _updating;

    private void Update()
    {
        if (_updating)
        {
            return; // a choice that changed while choices were offered; this update sees it
        }

        _updating = true;
        try
        {
            foreach (var field in Fields)
            {
                if (field.OptionsWhen is { } options)
                {
                    field.Offer(options(this));
                }

                if (field.ItemsWhen is { } names && field.Refill(names(this)))
                {
                    foreach (var item in field.Items)
                    {
                        item.PropertyChanged += (_, _) => Update();
                    }
                }
            }
        }
        finally
        {
            _updating = false;
        }

        foreach (var field in Fields)
        {
            field.IsShown = field.ShownWhen?.Invoke(this) ?? true;
        }

        Statements = [.. _build(this)];
        Script = string.Join("\nGO\n", Statements);
    }
}

/// <summary>An object of a category, as its list query gives it: the first column names it.</summary>
public sealed record MsRow(IReadOnlyList<string> Columns, IReadOnlyList<string> Values)
{
    public string Name => Values[0];

    public string Detail => string.Join("  ·  ", Values.Skip(1).Where(v => v.Length > 0));

    public string this[string column] => Values[Columns.ToList().FindIndex(c => string.Equals(c, column, StringComparison.OrdinalIgnoreCase))];
}

/// <summary>Something a user can do to an object: run statements, open a form, show a query's result or open a tab.</summary>
public sealed record MsAction(string Label)
{
    public string Text => Loc.Instance[Label];

    public Func<MsAdminViewModel, MsRow, IEnumerable<string>>? Run { get; init; }

    public Func<MsAdminViewModel, MsRow, Task<MsTask>>? Form { get; init; }

    public Func<MsAdminViewModel, MsRow, string>? Query { get; init; }

    /// <summary>T-SQL that makes the object again, opened in a console.</summary>
    public Func<MsAdminViewModel, MsRow, Task<string>>? Script { get; init; }

    /// <summary>A tab to open (the kind the main window knows: "permissions", "restore", "log").</summary>
    public string? Opens { get; init; }

    /// <summary>The name the tab opens on, when it is not the object's (a subplan opens its plan).</summary>
    public Func<MsRow, string>? OpensName { get; init; }

    public Func<MsRow, bool>? When { get; init; }
}

/// <summary>Something a category offers without an object chosen (attach a database, recommend classifications).</summary>
public sealed record MsTool(string Label)
{
    public string Text => Loc.Instance[Label];

    public Func<MsAdminViewModel, Task<MsTask>>? Form { get; init; }

    public Func<MsAdminViewModel, string>? Query { get; init; }

    /// <summary>A tab to open (the kind the main window knows), with no object named.</summary>
    public string? Opens { get; init; }
}

/// <summary>A kind of object: its list query, how to make a new one and what can be done to one.</summary>
public sealed record MsCategory(string Key, bool InDatabase, string List)
{
    public string Title => Loc.Instance["Ms.Cat." + Key];

    public Func<MsAdminViewModel, Task<MsTask>>? New { get; init; }

    public IReadOnlyList<MsAction> Actions { get; init; } = [];

    public IReadOnlyList<MsTool> Tools { get; init; } = [];

    /// <summary>The oldest major version that has it (14 = 2017).</summary>
    public int MinMajor { get; init; }

    public override string ToString() => Title;
}

/// <summary>T-SQL quoting for the SQL Server tools.</summary>
/// <summary>A new Agent job asked for by a dialog: its name, the T-SQL it runs and the database it runs in.</summary>
public sealed record JobRequest(string Name, string Script, string Database);

public static class MsSql
{
    /// <summary>A bracket-quoted identifier.</summary>
    public static string Q(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    /// <summary>A Unicode string literal.</summary>
    public static string S(string text) => "N'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>A schema-qualified name ("dbo.t" or "t" in dbo) quoted.</summary>
    public static string Qualified(string name)
    {
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? $"[dbo].{Q(name)}" : $"{Q(name[..dot])}.{Q(name[(dot + 1)..])}";
    }

    public static string OnOff(bool value) => value ? "ON" : "OFF";

    /// <summary>The number in a field, or the fallback when it holds none.</summary>
    public static int Number(string text, int fallback) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
}

/// <summary>
/// SQL Server administration: server and database objects by category (security, server objects, databases, storage),
/// each listed from the catalog, with forms that create and change them and actions on one object; every change is
/// shown as T-SQL and run after asking.
/// </summary>
public sealed partial class MsAdminViewModel : AdminDocument
{
    public const string KindName = "mssql-admin";

    private string? _pendingCategory;

    private string? _pendingRow;

    private string? _pendingAction;

    /// <summary>The action of <see cref="Open"/> that starts a new object of the category.</summary>
    public const string NewAction = "new";

    public MsAdminViewModel(AppServices services, DataSource source, string? database = null, string? category = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Ms.Title", source.Name))
    {
        Database = database ?? source.Database;
        _pendingCategory = category;
        Dude.Tools.SqlServer.AlwaysEncrypted.Register(); // keys in DUDE's certificate files work in this tab and in consoles
        Categories = MsCategories.All;
        Category = Categories.FirstOrDefault(c => c.Key == category) ?? Categories[0];
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Ms.Title", source.Name);

    /// <summary>The server's major version (14 = 2017 … 17 = 2025).</summary>
    public int Major { get; private set; }

    /// <summary>SERVERPROPERTY('EngineEdition'): 5 is Azure SQL Database, 8 a managed instance.</summary>
    public int EngineEdition { get; internal set; }


    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    public IReadOnlyList<MsCategory> Categories { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InDatabase), nameof(CanCreate))]
    public partial MsCategory Category { get; set; }

    public bool InDatabase => Category.InDatabase;

    public bool CanCreate => Category.New is not null;

    public ObservableCollection<MsRow> Objects { get; } = [];

    /// <summary>What the category offers without an object chosen.</summary>
    public ObservableCollection<MsTool> Tools { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial MsRow? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    public ObservableCollection<MsAction> Actions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTask))]
    public partial MsTask? Task { get; set; }

    public bool HasTask => Task is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResults))]
    public partial TextTable Results { get; private set; } = TextTable.Empty;

    public bool HasResults => Results.Columns.Count > 0;

    /// <summary>Raised to open another tab for an object: (kind, database, object name).</summary>
    public event EventHandler<(string Kind, string? Database, string Name)>? OpenRequested;

    public event EventHandler<string>? CopyRequested;

    public event EventHandler<string>? ScriptRequested;

    partial void OnCategoryChanged(MsCategory value)
    {
        Tools.Clear();
        foreach (var tool in value.Tools)
        {
            Tools.Add(tool);
        }

        Task = null;
        Results = TextTable.Empty;
        if (Major > 0)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnDatabaseChanged(string? value)
    {
        if (Major > 0 && InDatabase)
        {
            Task = null;
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedChanged(MsRow? value)
    {
        Actions.Clear();
        if (value is not null)
        {
            foreach (var action in Category.Actions.Where(a => a.When?.Invoke(value) ?? true))
            {
                Actions.Add(action);
            }
        }
    }

    /// <summary>"USE [database]" for the category's scope, first in every batch the tab runs.</summary>
    public string Use(string? database = null) => $"USE {MsSql.Q(database ?? (InDatabase ? Database : null) ?? "master")};";

    /// <summary>The rows of a query run in the chosen database (or master for server objects).</summary>
    public async Task<TextTable> TableAsync(string sql, string? database = null) =>
        await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true), $"{Use(database)}\n{sql}").ConfigureAwait(true);

    /// <summary>The first column of a query's rows.</summary>
    public async Task<List<string>> NamesAsync(string sql, string? database = null) => [.. (await TableAsync(sql, database).ConfigureAwait(true)).Rows.Select(r => r[0])];

    /// <summary>The first value of a query, or empty text.</summary>
    public async Task<string> ValueAsync(string sql, string? database = null) => (await NamesAsync(sql, database).ConfigureAwait(true)).FirstOrDefault() ?? string.Empty;

    protected override async Task LoadAsync()
    {
        if (Major == 0)
        {
            var server = await TableAsync("SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int), CAST(SERVERPROPERTY('EngineEdition') AS int)", "master").ConfigureAwait(true);
            Major = MsSql.Number(server.Rows[0][0], 14);
            EngineEdition = EngineEdition == 0 ? MsSql.Number(server.Rows[0][1], 3) : EngineEdition;
            Categories = [.. MsCategories.All.Where(c => c.MinMajor <= Major)];
            OnPropertyChanged(nameof(Categories));
        }

        var databases = await NamesAsync("SELECT name FROM sys.databases WHERE source_database_id IS NULL AND state = 0 ORDER BY name", "master").ConfigureAwait(true);
        Sync(Databases, databases);
        if (Database is null || !Databases.Contains(Database))
        {
            Database = "master";
        }
        else
        {
            OnPropertyChanged(nameof(Database)); // the list filled after the choice: show it
        }

        if (_pendingCategory is not null && Categories.FirstOrDefault(c => c.Key == _pendingCategory) is { } wanted && wanted != Category)
        {
            _pendingCategory = null;
            Category = wanted; // reloads
            return;
        }

        _pendingCategory = null;
        var selected = _pendingRow ?? Selected?.Name;
        var table = await TableAsync(Category.List).ConfigureAwait(true);
        Objects.Clear();
        foreach (var row in table.Rows)
        {
            Objects.Add(new MsRow(table.Columns, row));
        }

        Selected = Objects.FirstOrDefault(o => o.Name == selected);
        Status = Loc.Instance.Format("Ms.Count", Objects.Count, Category.Title);
        var (wantedRow, action) = (_pendingRow, _pendingAction);
        (_pendingRow, _pendingAction) = (null, null);
        if (action == NewAction)
        {
            await NewObject().ConfigureAwait(true);
        }
        else if (wantedRow is not null && Selected?.Name == wantedRow && Actions.FirstOrDefault(a => a.Label == action) is { } chosen)
        {
            await Act(chosen).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Shows a category with one of its objects selected (or none) and starts an action there: <see cref="NewAction"/>
    /// or an action's label key; the explorer opens the tab this way.
    /// </summary>
    public void Open(string category, string? row, string? action)
    {
        (_pendingRow, _pendingAction) = (row, action);
        if (Major == 0)
        {
            _pendingCategory = category; // the first load picks it
        }
        else if (Categories.FirstOrDefault(c => c.Key == category) is { } wanted && wanted != Category)
        {
            Category = wanted; // reloads
        }
        else
        {
            _ = RefreshAsync();
        }
    }

    private static void Sync(ObservableCollection<string> target, List<string> names)
    {
        if (!target.SequenceEqual(names))
        {
            target.Clear();
            foreach (var name in names)
            {
                target.Add(name);
            }
        }
    }

    [RelayCommand]
    public async Task NewObject()
    {
        var task = await Category.New!(this).ConfigureAwait(true);
        task.Title = Loc.Instance.Format("Ms.NewIn", Category.Title);
        Task = task;
    }

    [RelayCommand]
    public async Task Act(MsAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var row = Selected!;
        IsBusy = true;
        try
        {
            if (action.Form is { } form)
            {
                var task = await form(this, row).ConfigureAwait(true);
                task.Title = $"{action.Text}: {row.Name}";
                Task = task;
            }
            else if (action.Query is { } query)
            {
                Results = await TableAsync(query(this, row)).ConfigureAwait(true);
                Status = Loc.Instance.Format("Ms.Rows", Results.Rows.Count);
                StatusIsError = false;
            }
            else if (action.Script is { } script)
            {
                ScriptRequested?.Invoke(this, $"{Use()}\nGO\n{await script(this, row).ConfigureAwait(true)}");
            }
            else if (action.Opens is { } kind)
            {
                OpenRequested?.Invoke(this, (kind, InDatabase ? Database : null, action.OpensName?.Invoke(row) ?? row.Name));
            }
            else
            {
                await RunCountedAsync([Use(), .. action.Run!(this, row)]).ConfigureAwait(true);
            }
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task UseTool(MsTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        IsBusy = true;
        try
        {
            if (tool.Form is { } form)
            {
                var task = await form(this).ConfigureAwait(true);
                task.Title = tool.Text;
                Task = task;
            }
            else if (tool.Opens is { } kind)
            {
                OpenRequested!.Invoke(this, (kind, null, string.Empty)); // the main window listens to every administration tab
            }
            else
            {
                Results = await TableAsync(tool.Query!(this)).ConfigureAwait(true);
                Status = Loc.Instance.Format("Ms.Rows", Results.Rows.Count);
                StatusIsError = false;
            }
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RunTask()
    {
        var task = Task!;
        if (task.Statements.Count == 0)
        {
            Status = Loc.Instance["Ms.Incomplete"];
            StatusIsError = true;
            return;
        }

        if (task.IsQuery)
        {
            try
            {
                Results = await TableAsync(string.Join("\n", task.Statements), task.Database ?? "master").ConfigureAwait(true);
                Status = Loc.Instance.Format("Ms.Rows", Results.Rows.Count);
                StatusIsError = false;
            }
            catch (InvalidOperationException e)
            {
                Status = e.Message;
                StatusIsError = true;
            }

            return;
        }

        if (task.Execute is { } execute)
        {
            await ExecuteTaskAsync(task, execute).ConfigureAwait(true);
            return;
        }

        if (await RunCountedAsync([Use(task.Database), .. task.Statements]).ConfigureAwait(true))
        {
            Task = null;
            if (task.After is { } after)
            {
                await after().ConfigureAwait(true);
            }
        }
    }

    /// <summary>Asks as for statements, then runs the form's own work and reloads.</summary>
    private async Task ExecuteTaskAsync(MsTask task, Func<MsAdminViewModel, Task> execute)
    {
        try
        {
            if (Confirm is { } confirm && !await confirm(Loc.Instance["Ms.RunTitle"], Loc.Instance.Format("Explorer.RunConfirm", task.Script)).ConfigureAwait(true))
            {
                return;
            }

            IsBusy = true;
            await execute(this).ConfigureAwait(true);
            Task = null;
            await RefreshAsync().ConfigureAwait(true);
            Status = Loc.Instance.Format("Admin.Done", task.Statements.Count);
            StatusIsError = false;
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
            Completed++;
        }
    }

    /// <summary>Runs statements one by one in a database (null: the category's), without asking.</summary>
    public async Task ExecuteAsync(IEnumerable<string> statements, string? database = null)
    {
        ArgumentNullException.ThrowIfNull(statements);
        await QueryAsync(Use(database)).ConfigureAwait(true);
        foreach (var statement in statements)
        {
            await QueryAsync(statement).ConfigureAwait(true);
        }
    }

    /// <summary>Runs work with a SqlClient connection string to a database of the tab's server.</summary>
    public Task<T> WithConnectionAsync<T>(string? database, Func<string, Task<T>> work) => SqlServerTools.WithConnectionAsync(Services, Source, database, work);

    /// <summary>How many runs ended (done, failed or declined); a test waits for it to move.</summary>
    public int Completed { get; private set; }

    private async Task<bool> RunCountedAsync(IReadOnlyList<string> statements)
    {
        try
        {
            return await RunAsync(statements, "Ms.RunTitle").ConfigureAwait(true);
        }
        finally
        {
            Completed++;
        }
    }

    [RelayCommand]
    public void CancelTask() => Task = null;

    [RelayCommand]
    public void CopyScript() => CopyRequested?.Invoke(this, Task!.Script);

    [RelayCommand]
    public void OpenScript() => ScriptRequested?.Invoke(this, $"{Use(Task!.Database)}\nGO\n{Task.Script}");

    /// <summary>Asks for a new Agent job that runs the form's statements.</summary>
    [RelayCommand]
    public void ScriptToJob() => JobRequested?.Invoke(this, new JobRequest(Task!.Title, Task.Script, Task.Database ?? (InDatabase ? Database : null) ?? "master"));

    /// <summary>A new Agent job is wanted for a script.</summary>
    public event EventHandler<JobRequest>? JobRequested;

    [RelayCommand]
    public void CloseResults() => Results = TextTable.Empty;

    /// <summary>Shows the lines a native tool wrote, as the run's result.</summary>
    public void ShowOutput(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        Results = new TextTable(["output"], [.. lines.Select(l => new[] { l })]);
    }

    /// <summary>The other SQL Server data sources, by name: servers a form also works on (targets to enlist).</summary>
    public IReadOnlyList<string> OtherSqlServers =>
        [.. Services.DataSources.All.Where(s => s.DriverId == Source.DriverId && s.Id != Source.Id).Select(s => s.Name).Order(StringComparer.CurrentCulture)];

    /// <summary>The first value a query gives on another data source (by name).</summary>
    public Task<string> ValueOnAsync(string source, string sql) =>
        SqlServerTools.WithConnectionAsync(Services, Services.DataSources.All.First(s => s.Name == source), "master", async connectionString =>
        {
            await using var connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
            await connection.OpenAsync().ConfigureAwait(true);
            await using var command = new Microsoft.Data.SqlClient.SqlCommand(sql, connection);
            return $"{await command.ExecuteScalarAsync().ConfigureAwait(true)}";
        });

    /// <summary>Runs statements one by one on another data source (by name), in a database of it.</summary>
    public Task RunOnAsync(string source, IReadOnlyList<string> statements, string? database = null) =>
        SqlServerTools.WithConnectionAsync(Services, Services.DataSources.All.First(s => s.Name == source), database, async connectionString =>
        {
            await using var connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
            await connection.OpenAsync().ConfigureAwait(true);
            foreach (var statement in statements)
            {
                await using var command = new Microsoft.Data.SqlClient.SqlCommand(statement, connection) { CommandTimeout = 0 };
                await command.ExecuteNonQueryAsync().ConfigureAwait(true);
            }

            return statements.Count;
        });

    /// <summary>Whether DUDE runs on Windows (the native tools' paths and quoting).</summary>
    public bool OnWindows => Services.Platform.Os == Dude.Core.Platform.OsFamily.Windows;

    /// <summary>Runs a native tool's process, each output line given to <paramref name="line"/>; its exit code.</summary>
    public Task<int> RunProcess(Dude.Tools.Backup.ProcessPlan plan, Action<string> line) => Dude.Tools.Backup.ProcessRunner.RunAsync(plan, line);
}
