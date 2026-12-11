using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>A PostgreSQL administration tab: runs its own connection (auto-commit) and shows the SQL it runs.</summary>
public abstract partial class AdminDocument : SourceDocument
{
    private Connection? _connection;
    private bool _started;

    protected AdminDocument(AppServices services, DataSource source, string kind, string id, string title)
        : base(services, source, kind, id, title)
    {
    }

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>Asks before running changes (title, message); null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    protected async Task<IDbSession> SessionAsync()
    {
        if (_connection is not { IsStale: false } open || !open.Session.IsOpen)
        {
            _connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true);
            if (_connection.Session.TransactionMode != TransactionMode.Auto)
            {
                await _connection.Session.SetTransactionModeAsync(TransactionMode.Auto).ConfigureAwait(true);
            }
        }

        return _connection.Session;
    }

    protected async Task<List<object?[]>> QueryAsync(string sql) => await ObjectSql.QueryAsync(await SessionAsync().ConfigureAwait(true), sql).ConfigureAwait(true);

    /// <summary>Loads the first time the tab shows.</summary>
    public void EnsureStarted()
    {
        if (!_started)
        {
            _started = true;
            _ = RefreshAsync();
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        StatusIsError = false; // before loading: an error the load reports itself keeps its flag
        try
        {
            await LoadAsync().ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected abstract Task LoadAsync();

    /// <summary>Shows the statements, asks, runs them one by one and reloads; false when cancelled or failed.</summary>
    protected async Task<bool> RunAsync(IReadOnlyList<string> statements, string titleKey)
    {
        if (statements.Count == 0)
        {
            Status = Loc.Instance["Admin.NoChanges"];
            StatusIsError = false;
            return false;
        }

        var sql = string.Join("\n", statements);
        if (Confirm is { } confirm && !await confirm(Loc.Instance[titleKey], Loc.Instance.Format("Explorer.RunConfirm", sql)).ConfigureAwait(true))
        {
            return false;
        }

        try
        {
            foreach (var statement in statements)
            {
                await QueryAsync(statement).ConfigureAwait(true);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
            return false;
        }

        await RefreshAsync().ConfigureAwait(true);
        if (!StatusIsError)
        {
            Status = Loc.Instance.Format("Admin.Done", statements.Count); // a failed reload keeps its message
        }

        return true;
    }

    public async ValueTask CloseConnectionAsync()
    {
        _started = false;
        if (_connection is { } connection)
        {
            _connection = null;
            await connection.DisposeAsync().ConfigureAwait(true);
        }
    }

    protected static string Text(object? value) => string.Create(CultureInfo.InvariantCulture, $"{value}");
}

/// <summary>A role ticked or not as a member of another (role membership).</summary>
public sealed partial class RoleChoice(string name, bool isChecked) : ObservableObject
{
    public string Name => name;

    /// <summary>As loaded, to know what changed.</summary>
    public bool WasChecked { get; } = isChecked;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isChecked;
}

/// <summary>A role (user or group) with its attributes, as loaded and as edited.</summary>
public sealed partial class RoleItem : ObservableObject
{
    public required string Name { get; init; }

    public required bool[] Loaded { get; init; }

    public required string LoadedLimit { get; init; }

    public required string LoadedValidUntil { get; init; }

    [ObservableProperty]
    public partial bool CanLogin { get; set; }

    [ObservableProperty]
    public partial bool Superuser { get; set; }

    [ObservableProperty]
    public partial bool CreateDb { get; set; }

    [ObservableProperty]
    public partial bool CreateRole { get; set; }

    [ObservableProperty]
    public partial bool Replication { get; set; }

    [ObservableProperty]
    public partial bool Inherit { get; set; }

    [ObservableProperty]
    public partial string ConnectionLimit { get; set; } = "-1";

    [ObservableProperty]
    public partial string ValidUntil { get; set; } = string.Empty;

    /// <summary>A new password; empty leaves it as it is.</summary>
    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    public ObservableCollection<RoleChoice> MemberOf { get; } = [];

    public string Kind => CanLogin ? Loc.Instance["Roles.User"] : Loc.Instance["Roles.Group"];
}

/// <summary>Users, groups and roles of a PostgreSQL server: attributes, password, expiry, connection limit and membership.</summary>
public sealed partial class RolesViewModel : AdminDocument
{
    public const string KindName = "roles";

    public RolesViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Roles.Title", source.Name))
    {
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    public ObservableCollection<RoleItem> Roles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(Preview))]
    public partial RoleItem? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    /// <summary>Asks for a name (new role); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskName { get; set; }

    partial void OnSelectedChanged(RoleItem? oldValue, RoleItem? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= SelectedEdited;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += SelectedEdited;
            foreach (var choice in newValue.MemberOf)
            {
                choice.PropertyChanged += SelectedEdited;
            }
        }
    }

    private void SelectedEdited(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(Preview));

    protected override async Task LoadAsync()
    {
        var selected = Selected?.Name;
        var rows = await QueryAsync(
            "SELECT r.rolname, r.rolcanlogin, r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolinherit, r.rolconnlimit, " +
            "coalesce(to_char(r.rolvaliduntil, 'YYYY-MM-DD HH24:MI:SS'), ''), " +
            "ARRAY(SELECT b.rolname::text FROM pg_auth_members m JOIN pg_roles b ON b.oid = m.roleid WHERE m.member = r.oid ORDER BY 1) " +
            "FROM pg_roles r WHERE r.rolname !~ '^pg_' ORDER BY 1").ConfigureAwait(true);
        var names = rows.Select(r => Text(r[0])).ToList();
        Roles.Clear();
        foreach (var r in rows)
        {
            var flags = new[] { (bool)r[1]!, (bool)r[2]!, (bool)r[3]!, (bool)r[4]!, (bool)r[5]!, (bool)r[6]! };
            var item = new RoleItem
            {
                Name = Text(r[0]),
                Loaded = flags,
                LoadedLimit = Text(r[7]),
                LoadedValidUntil = Text(r[8]),
                CanLogin = flags[0],
                Superuser = flags[1],
                CreateDb = flags[2],
                CreateRole = flags[3],
                Replication = flags[4],
                Inherit = flags[5],
                ConnectionLimit = Text(r[7]),
                ValidUntil = Text(r[8]),
            };
            var memberOf = ((string[])r[9]!).ToHashSet(StringComparer.Ordinal);
            foreach (var other in names.Where(n => n != item.Name))
            {
                item.MemberOf.Add(new RoleChoice(other, memberOf.Contains(other)));
            }

            Roles.Add(item);
        }

        Selected = Roles.FirstOrDefault(r => r.Name == selected);
    }

    /// <summary>The ALTER ROLE, GRANT and REVOKE statements that would save the selected role.</summary>
    internal IReadOnlyList<string> Statements()
    {
        if (Selected is not { } role)
        {
            return [];
        }

        var dialect = Dialect;
        var name = dialect.QuoteIfNeeded(role.Name);
        var options = new List<string>();
        void Flag(bool now, bool was, string on)
        {
            if (now != was)
            {
                options.Add(now ? on : "NO" + on);
            }
        }

        Flag(role.CanLogin, role.Loaded[0], "LOGIN");
        Flag(role.Superuser, role.Loaded[1], "SUPERUSER");
        Flag(role.CreateDb, role.Loaded[2], "CREATEDB");
        Flag(role.CreateRole, role.Loaded[3], "CREATEROLE");
        Flag(role.Replication, role.Loaded[4], "REPLICATION");
        Flag(role.Inherit, role.Loaded[5], "INHERIT");
        if (role.ConnectionLimit.Trim() != role.LoadedLimit && int.TryParse(role.ConnectionLimit.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit))
        {
            options.Add($"CONNECTION LIMIT {limit.ToString(CultureInfo.InvariantCulture)}");
        }

        if (role.ValidUntil.Trim() != role.LoadedValidUntil)
        {
            options.Add(role.ValidUntil.Trim().Length == 0 ? "VALID UNTIL 'infinity'" : $"VALID UNTIL {dialect.StringLiteral(role.ValidUntil.Trim())}");
        }

        if (role.Password.Length > 0)
        {
            options.Add($"PASSWORD {dialect.StringLiteral(role.Password)}");
        }

        var statements = new List<string>();
        if (options.Count > 0)
        {
            statements.Add($"ALTER ROLE {name} WITH {string.Join(' ', options)};");
        }

        foreach (var choice in role.MemberOf.Where(c => c.IsChecked != c.WasChecked))
        {
            statements.Add(choice.IsChecked
                ? $"GRANT {dialect.QuoteIfNeeded(choice.Name)} TO {name};"
                : $"REVOKE {dialect.QuoteIfNeeded(choice.Name)} FROM {name};");
        }

        return statements;
    }

    /// <summary>The statements, as text (passwords hidden).</summary>
    public string Preview => string.Join("\n", Statements().Select(s => s.Contains(" PASSWORD '", StringComparison.Ordinal) ? s[..s.IndexOf(" PASSWORD '", StringComparison.Ordinal)] + " PASSWORD '…';" : s));

    [RelayCommand]
    public Task SaveAsync() => RunAsync(Statements(), "Roles.Save");

    [RelayCommand]
    public async Task NewRoleAsync()
    {
        if (AskName is not null && await AskName(Loc.Instance["Roles.New"], string.Empty).ConfigureAwait(true) is { Length: > 0 } name
            && await RunAsync([$"CREATE ROLE {Dialect.QuoteIfNeeded(name.Trim())};"], "Roles.New").ConfigureAwait(true))
        {
            Selected = Roles.FirstOrDefault(r => r.Name == name.Trim());
        }
    }

    [RelayCommand]
    public Task DropRoleAsync() => Selected is { } role ? RunAsync([$"DROP ROLE {Dialect.QuoteIfNeeded(role.Name)};"], "Roles.Drop") : Task.CompletedTask;
}

/// <summary>One privilege of a grantee, ticked when granted.</summary>
public sealed partial class PrivilegeChoice(string name, bool granted) : ObservableObject
{
    public string Name => name;

    public bool WasGranted { get; } = granted;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = granted;
}

/// <summary>What a role (or PUBLIC) may do on the object.</summary>
public sealed partial class GranteeRow : ObservableObject
{
    public required string Grantee { get; init; }

    public ObservableCollection<PrivilegeChoice> Privileges { get; } = [];

    public bool WasGrantable { get; init; }

    [ObservableProperty]
    public partial bool WithGrantOption { get; set; }
}

/// <summary>Who may do what on a table, view, sequence, schema, function or database: grants and revokes, shown before running.</summary>
public sealed partial class PrivilegesViewModel : AdminDocument
{
    public const string KindName = "grants";

    public PrivilegesViewModel(AppServices services, DataSource source, string objectKind, IReadOnlyList<string> path, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Grants.Title", path.Count == 0 ? string.Empty : path[^1]))
    {
        ObjectKind = objectKind;
        Path = path;
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}:{ObjectKind}:{string.Join('.', Path)}";

    /// <summary>The object's kind (ObjectKind name).</summary>
    public string ObjectKind { get; private set; }

    /// <summary>Database, schema, … object name.</summary>
    public IReadOnlyList<string> Path { get; private set; }

    public string Target => $"{ObjectKind} {string.Join('.', Path)}";

    public ObservableCollection<GranteeRow> Grantees { get; } = [];

    /// <summary>Roles that can be given privileges (PUBLIC first).</summary>
    public ObservableCollection<string> Roles { get; } = [];

    [ObservableProperty]
    public partial string? NewGrantee { get; set; }

    /// <summary>The privileges this kind of object has.</summary>
    public IReadOnlyList<string> Available => Privileges.GetValueOrDefault(ObjectKind, DatabasePrivileges);

    private static readonly string[] DatabasePrivileges = ["CONNECT", "CREATE", "TEMPORARY"];

    private static readonly string[] RelationPrivileges = ["SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER"];

    private static readonly Dictionary<string, string[]> Privileges = new(StringComparer.Ordinal)
    {
        [nameof(Sdk.Metadata.ObjectKind.Table)] = RelationPrivileges,
        [nameof(Sdk.Metadata.ObjectKind.View)] = RelationPrivileges,
        [nameof(Sdk.Metadata.ObjectKind.MaterializedView)] = RelationPrivileges,
        [nameof(Sdk.Metadata.ObjectKind.ForeignTable)] = RelationPrivileges,
        [nameof(Sdk.Metadata.ObjectKind.Sequence)] = ["USAGE", "SELECT", "UPDATE"],
        [nameof(Sdk.Metadata.ObjectKind.Schema)] = ["USAGE", "CREATE"],
        [nameof(Sdk.Metadata.ObjectKind.Function)] = ["EXECUTE"],
        [nameof(Sdk.Metadata.ObjectKind.Procedure)] = ["EXECUTE"],
    };

    /// <summary>The object as GRANT names it, and the catalog expression of its access list.</summary>
    private (string Object, string Acl) Subject()
    {
        var d = Dialect;
        var literal = d.StringLiteral(d.Qualify([.. Path.Skip(1)]));
        return ObjectKind switch
        {
            nameof(Sdk.Metadata.ObjectKind.Sequence) => ($"SEQUENCE {d.Qualify([.. Path.Skip(1)])}", $"(SELECT coalesce(relacl, acldefault('s', relowner)) FROM pg_class WHERE oid = {literal}::regclass)"),
            nameof(Sdk.Metadata.ObjectKind.Schema) => ($"SCHEMA {d.QuoteIfNeeded(Path[^1])}", $"(SELECT coalesce(nspacl, acldefault('n', nspowner)) FROM pg_namespace WHERE nspname = {d.StringLiteral(Path[^1])})"),
            nameof(Sdk.Metadata.ObjectKind.Function) or nameof(Sdk.Metadata.ObjectKind.Procedure) =>
                ($"ROUTINE {d.Qualify([.. Path.Skip(1)])}", $"(SELECT coalesce(proacl, acldefault('f', proowner)) FROM pg_proc WHERE oid = {d.StringLiteral(d.Qualify([.. Path.Skip(1)]))}::regproc)"),
            nameof(Sdk.Metadata.ObjectKind.Database) => ($"DATABASE {d.QuoteIfNeeded(Path[^1])}", $"(SELECT coalesce(datacl, acldefault('d', datdba)) FROM pg_database WHERE datname = {d.StringLiteral(Path[^1])})"),
            _ => ($"TABLE {d.Qualify([.. Path.Skip(1)])}", $"(SELECT coalesce(relacl, acldefault('r', relowner)) FROM pg_class WHERE oid = {literal}::regclass)"),
        };
    }

    protected override async Task LoadAsync()
    {
        var (_, acl) = Subject();
        var rows = await QueryAsync(
            $"SELECT CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee) END, a.privilege_type, a.is_grantable " +
            $"FROM aclexplode({acl}) a ORDER BY 1, 2").ConfigureAwait(true);
        Grantees.Clear();
        foreach (var group in rows.GroupBy(r => Text(r[0])))
        {
            var granted = group.Select(r => Text(r[1])).ToHashSet(StringComparer.Ordinal);
            var grantable = group.Any(r => (bool)r[2]!);
            var row = new GranteeRow { Grantee = group.Key, WasGrantable = grantable, WithGrantOption = grantable };
            foreach (var privilege in Available)
            {
                row.Privileges.Add(new PrivilegeChoice(privilege, granted.Contains(privilege)));
            }

            Grantees.Add(row);
        }

        Roles.Clear();
        Roles.Add("PUBLIC");
        foreach (var r in await QueryAsync("SELECT rolname FROM pg_roles WHERE rolname !~ '^pg_' ORDER BY 1").ConfigureAwait(true))
        {
            Roles.Add(Text(r[0]));
        }
    }

    /// <summary>Adds a grantee row (nothing granted yet) to tick privileges for.</summary>
    [RelayCommand]
    public void AddGrantee()
    {
        if (NewGrantee is { } name && Grantees.All(g => g.Grantee != name))
        {
            var row = new GranteeRow { Grantee = name };
            foreach (var privilege in Available)
            {
                row.Privileges.Add(new PrivilegeChoice(privilege, false));
            }

            Grantees.Add(row);
        }
    }

    /// <summary>GRANT and REVOKE statements for what changed.</summary>
    internal IReadOnlyList<string> Statements()
    {
        var (subject, _) = Subject();
        var statements = new List<string>();
        foreach (var row in Grantees)
        {
            var grantee = row.Grantee == "PUBLIC" ? "PUBLIC" : Dialect.QuoteIfNeeded(row.Grantee);
            var grant = row.Privileges.Where(p => p.IsChecked && (!p.WasGranted || row.WithGrantOption != row.WasGrantable)).Select(p => p.Name).ToList();
            var revoke = row.Privileges.Where(p => !p.IsChecked && p.WasGranted).Select(p => p.Name).ToList();
            if (revoke.Count > 0)
            {
                statements.Add($"REVOKE {string.Join(", ", revoke)} ON {subject} FROM {grantee};");
            }

            if (!row.WithGrantOption && row.WasGrantable)
            {
                var kept = row.Privileges.Where(p => p.IsChecked && p.WasGranted).Select(p => p.Name).ToList();
                if (kept.Count > 0)
                {
                    statements.Add($"REVOKE GRANT OPTION FOR {string.Join(", ", kept)} ON {subject} FROM {grantee};");
                }

                grant.RemoveAll(kept.Contains);
            }

            if (grant.Count > 0)
            {
                statements.Add($"GRANT {string.Join(", ", grant)} ON {subject} TO {grantee}{(row.WithGrantOption ? " WITH GRANT OPTION" : string.Empty)};");
            }
        }

        return statements;
    }

    [RelayCommand]
    public Task SaveAsync() => RunAsync(Statements(), "Grants.Save");

    public override Dictionary<string, string> CaptureState() => new() { ["kind"] = ObjectKind, ["path"] = string.Join('\u001f', Path) };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ObjectKind = state.GetValueOrDefault("kind", ObjectKind);
        Path = state.GetValueOrDefault("path") is { Length: > 0 } path ? path.Split('\u001f') : Path;
        SetDefaultTitle(Loc.Instance.Format("Grants.Title", Path.Count == 0 ? string.Empty : Path[^1]));
    }
}

/// <summary>A finding of the health checks.</summary>
public sealed record HealthFinding(string Check, string Object, string Detail);

/// <summary>
/// Read-only health checks of a database: tables without a primary key, foreign keys without an index, unused,
/// duplicate and invalid indexes, sequences close to running out, and tables with many dead rows.
/// </summary>
public sealed partial class HealthViewModel : AdminDocument
{
    public const string KindName = "health";

    public HealthViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Health.Title", source.Name))
    {
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    public ObservableCollection<HealthFinding> Findings { get; } = [];

    private const string UserSchemas = "n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname !~ '^pg_toast'";

    internal static readonly (string Key, string Sql)[] Checks =
    [
        ("Health.NoPrimaryKey",
            "SELECT n.nspname || '.' || c.relname, '' FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
            $"WHERE c.relkind IN ('r', 'p') AND {UserSchemas} AND NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conrelid = c.oid AND k.contype = 'p') ORDER BY 1"),
        ("Health.UnindexedForeignKey",
            "SELECT n.nspname || '.' || c.relname, k.conname FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace " +
            $"WHERE k.contype = 'f' AND {UserSchemas} AND NOT EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = k.conrelid " +
            "AND (i.indkey::int2[])[0:array_length(k.conkey, 1) - 1] @> k.conkey AND k.conkey @> (i.indkey::int2[])[0:array_length(k.conkey, 1) - 1]) ORDER BY 1, 2"),
        ("Health.UnusedIndex",
            "SELECT s.schemaname || '.' || s.relname, s.indexrelname FROM pg_stat_user_indexes s JOIN pg_index i ON i.indexrelid = s.indexrelid " +
            "WHERE s.idx_scan = 0 AND NOT i.indisunique AND NOT i.indisprimary ORDER BY 1, 2"),
        ("Health.DuplicateIndex",
            "SELECT n.nspname || '.' || c.relname, string_agg(x.relname, ', ' ORDER BY x.relname) FROM pg_index i JOIN pg_class x ON x.oid = i.indexrelid " +
            $"JOIN pg_class c ON c.oid = i.indrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE {UserSchemas} " +
            "GROUP BY n.nspname, c.relname, i.indrelid, i.indkey::text, coalesce(pg_get_expr(i.indexprs, i.indrelid), ''), coalesce(pg_get_expr(i.indpred, i.indrelid), '') HAVING count(*) > 1 ORDER BY 1"),
        ("Health.InvalidIndex",
            "SELECT n.nspname || '.' || c.relname, x.relname FROM pg_index i JOIN pg_class x ON x.oid = i.indexrelid JOIN pg_class c ON c.oid = i.indrelid " +
            "JOIN pg_namespace n ON n.oid = c.relnamespace WHERE NOT i.indisvalid ORDER BY 1, 2"),
        ("Health.SequenceRunningOut",
            "SELECT schemaname || '.' || sequencename, round(100.0 * last_value / max_value, 1)::text || ' %' FROM pg_sequences " +
            "WHERE last_value IS NOT NULL AND increment_by > 0 AND last_value > max_value * 0.8 ORDER BY 1"),
        ("Health.DeadRows",
            "SELECT schemaname || '.' || relname, n_dead_tup::text || ' / ' || n_live_tup::text FROM pg_stat_user_tables " +
            "WHERE n_dead_tup > 1000 AND n_dead_tup > n_live_tup * 0.2 ORDER BY n_dead_tup DESC"),
    ];

    protected override async Task LoadAsync()
    {
        Findings.Clear();
        foreach (var (key, sql) in Checks)
        {
            foreach (var r in await QueryAsync(sql).ConfigureAwait(true))
            {
                Findings.Add(new HealthFinding(Loc.Instance[key], Text(r[0]), Text(r[1])));
            }
        }

        Status = Loc.Instance.Format("Health.Found", Findings.Count);
    }
}

/// <summary>An object of a schema (or a database of a server) in the object list.</summary>
public sealed record ListedObject(string Name, string Kind, long? Rows, string Size, string Owner, string Comment, long SizeBytes);

/// <summary>
/// The objects of a schema (or the databases of a data source) as a table: name, kind, rows, size, owner and comment,
/// with a filter and columns to show or hide; sorted by clicking a header.
/// </summary>
public sealed partial class ObjectListViewModel : DudeDocument
{
    public const string KindName = "objects";

    public ObjectListViewModel(string title, IEnumerable<ListedObject> items, string? id = null)
        : base(KindName, id ?? $"{KindName}:{Guid.NewGuid():N}", Loc.Instance.Format("Objects.Title", title))
    {
        All = [.. items];
        ApplyFilter();
    }

    /// <summary>Lists the objects of a schema or the databases of a server.</summary>
    public static ObjectListViewModel For(ExplorerNode node) => node switch
    {
        ObjectNode schema => new ObjectListViewModel(schema.Label, schema.Model.Children.Select(c =>
            new ListedObject(c.Name, c.Kind.ToString(), c.RowEstimate is >= 0 ? c.RowEstimate : null, c.SizeBytes is { } b ? PropertiesToolViewModel.FormatBytes(b) : string.Empty, c.Owner ?? string.Empty, c.Comment ?? string.Empty, c.SizeBytes ?? 0))),
        _ => new ObjectListViewModel(node.Label, node.SelfAndDescendants().OfType<DatabaseNode>().Select(d =>
            new ListedObject(d.Label, "Database", null, string.Empty, d.Info.Owner ?? string.Empty, d.Info.Comment ?? string.Empty, 0))),
    };

    public override string ObjectKey => Id!;

    public IReadOnlyList<ListedObject> All { get; }

    public ObservableCollection<ListedObject> Items { get; } = [];

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowRows { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowSize { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowOwner { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowComment { get; set; } = true;

    partial void OnFilterChanged(string value) => ApplyFilter();

    /// <summary>Asks for the file to write (the platform's file chooser).</summary>
    public Func<FileRequest, Task<string?>>? PickFile { get; set; }

    /// <summary>Opens a file with the system's program (the browser prints the list).</summary>
    public Func<string, bool> Launch { get; set; } = ExternalLauncher.Open;

    /// <summary>The list as an HTML page with the shown columns (for printing or keeping).</summary>
    internal string Html()
    {
        static string E(string text) => System.Net.WebUtility.HtmlEncode(text);
        var columns = new List<(string Header, Func<ListedObject, string> Value)>
        {
            (Loc.Instance["Properties.Name"], o => o.Name),
            (Loc.Instance["Properties.Kind"], o => o.Kind),
        };
        if (ShowRows)
        {
            columns.Add((Loc.Instance["Properties.Rows"], o => o.Rows?.ToString(CultureInfo.CurrentCulture) ?? string.Empty));
        }

        if (ShowSize)
        {
            columns.Add((Loc.Instance["Properties.Size"], o => o.Size));
        }

        if (ShowOwner)
        {
            columns.Add((Loc.Instance["Properties.Owner"], o => o.Owner));
        }

        if (ShowComment)
        {
            columns.Add((Loc.Instance["DataSource.Comment"], o => o.Comment));
        }

        var title = E(string.Concat(Title));
        var html = new System.Text.StringBuilder();
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(title).Append("</title>")
            .Append("<style>body{font-family:sans-serif}table{border-collapse:collapse}th,td{border:1px solid #999;padding:2px 6px;text-align:left}</style></head><body>")
            .Append("<h1>").Append(title).Append("</h1><table><tr>");
        foreach (var (header, _) in columns)
        {
            html.Append("<th>").Append(E(header)).Append("</th>");
        }

        html.Append("</tr>");
        foreach (var item in Items)
        {
            html.Append("<tr>");
            foreach (var (_, value) in columns)
            {
                html.Append("<td>").Append(E(value(item))).Append("</td>");
            }

            html.Append("</tr>");
        }

        return html.Append("</table></body></html>").ToString();
    }

    /// <summary>Writes the list (shown rows and columns) to an HTML file.</summary>
    [RelayCommand]
    public async Task ExportHtml()
    {
        if (PickFile is not null && await PickFile(new FileRequest(Loc.Instance["Objects.Export"], true, "objects.html")).ConfigureAwait(true) is { } path)
        {
            await File.WriteAllTextAsync(path, Html()).ConfigureAwait(true);
        }
    }

    /// <summary>Opens the list as a page in the browser, ready to print.</summary>
    [RelayCommand]
    public void Print()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dude-objects-{Guid.NewGuid():N}.html");
        File.WriteAllText(file, Html());
        Launch(file);
    }

    private void ApplyFilter()
    {
        Items.Clear();
        foreach (var item in All.Where(i => Filter.Length == 0 || i.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase) || i.Comment.Contains(Filter, StringComparison.OrdinalIgnoreCase)))
        {
            Items.Add(item);
        }
    }
}

/// <summary>Where a column is used.</summary>
public sealed record ColumnUsage(string Kind, string Where, string Detail);

/// <summary>Where a column is used: foreign keys pointing at it or from it, views reading it, and statements in the query history.</summary>
public sealed partial class ColumnUsagesViewModel : AdminDocument
{
    public const string KindName = "usages";

    public ColumnUsagesViewModel(AppServices services, DataSource source, IReadOnlyList<string> path, DbObject? model, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Usages.Title", path.Count == 0 ? string.Empty : path[^1]))
    {
        Path = path;
        Model = model;
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}:{string.Join('.', Path)}";

    /// <summary>Database, schema, table, column.</summary>
    public IReadOnlyList<string> Path { get; }

    /// <summary>The database model of the column's data source (for foreign keys), when loaded.</summary>
    public DbObject? Model { get; }

    public ObservableCollection<ColumnUsage> Usages { get; } = [];

    protected override async Task LoadAsync()
    {
        Usages.Clear();
        var (schema, table, column) = (Path[^3], Path[^2], Path[^1]);
        foreach (var key in Model?.Descendants().Where(o => o.Kind == ObjectKind.ForeignKey && o.Key is not null) ?? [])
        {
            var owner = key.Parent!;
            var from = owner.Name == table && owner.Ancestor(ObjectKind.Schema)?.Name == schema && key.Key!.Columns.Contains(column);
            var to = key.Key!.ReferencedTable == table && (key.Key.ReferencedSchema ?? schema) == schema && key.Key.ReferencedColumns.Contains(column);
            if (from || to)
            {
                Usages.Add(new ColumnUsage(Loc.Instance["Explorer.ForeignKeys"], $"{owner.Ancestor(ObjectKind.Schema)?.Name}.{owner.Name}", key.Name));
            }
        }

        var literal = Dialect.StringLiteral(Dialect.Qualify(schema, table));
        foreach (var r in await QueryAsync(
            "SELECT DISTINCT vn.nspname || '.' || v.relname FROM pg_depend d JOIN pg_rewrite w ON w.oid = d.objid JOIN pg_class v ON v.oid = w.ev_class " +
            "JOIN pg_namespace vn ON vn.oid = v.relnamespace JOIN pg_attribute a ON a.attrelid = d.refobjid AND a.attnum = d.refobjsubid " +
            $"WHERE d.refobjid = {literal}::regclass AND a.attname = {Dialect.StringLiteral(column)} AND v.oid <> d.refobjid ORDER BY 1").ConfigureAwait(true))
        {
            Usages.Add(new ColumnUsage(Loc.Instance["Explorer.Views"], Text(r[0]), column));
        }

        foreach (var entry in Services.History.Search(new Core.History.HistoryQuery { Text = column, DataSourceId = Source.Id, Limit = 50 })
            .Where(e => e.Sql.Contains(table, StringComparison.OrdinalIgnoreCase)))
        {
            Usages.Add(new ColumnUsage(Loc.Instance["Usages.History"], entry.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), entry.Sql));
        }

        Status = Loc.Instance.Format("Usages.Found", Usages.Count);
    }
}
