using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>One permission of a securable for a principal: granted, granted with grant option, or denied.</summary>
public sealed partial class MsPermission : ObservableObject
{
    public MsPermission(string name, string state)
    {
        Name = name;
        State = state;
        Grant = state is "G" or "W";
        WithGrant = state == "W";
        Deny = state == "D";
    }

    public string Name { get; }

    /// <summary>As loaded: G, W (with grant option), D, or empty.</summary>
    public string State { get; }

    [ObservableProperty]
    public partial bool Grant { get; set; }

    [ObservableProperty]
    public partial bool WithGrant { get; set; }

    [ObservableProperty]
    public partial bool Deny { get; set; }

    /// <summary>As edited.</summary>
    public string Wanted => Deny ? "D" : WithGrant ? "W" : Grant ? "G" : string.Empty;

    partial void OnGrantChanged(bool value)
    {
        if (value)
        {
            Deny = false;
        }
        else
        {
            WithGrant = false;
        }
    }

    partial void OnWithGrantChanged(bool value)
    {
        if (value)
        {
            Grant = true;
        }
    }

    partial void OnDenyChanged(bool value)
    {
        if (value)
        {
            Grant = false;
        }
    }
}

/// <summary>
/// The permissions grid of SQL Server: a principal of the server or of a database, a securable (the server, the
/// database, a schema or an object, found by search), each permission of that securable granted, granted with grant
/// option, denied or revoked, and the principal's effective permissions on it.
/// </summary>
public sealed partial class MsPermissionsViewModel : AdminDocument
{
    public const string KindName = "mssql-permissions";

    /// <summary>The scope of server principals and server permissions.</summary>
    public const string ServerScope = "SERVER";

    public MsPermissionsViewModel(AppServices services, DataSource source, string? database = null, string? principal = null, string? securable = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{database}:{principal}:{securable}", Loc.Instance.Format("MsPermissions.Title", source.Name))
    {
        _scope = database ?? ServerScope;
        _principal = principal;
        _securable = securable;
    }

    public override string ObjectKey => Id;

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("MsPermissions.Title", source.Name);

    private string _scope;
    private string? _principal;
    private string? _securable;
    private bool _quiet = true;
    private List<string> _allSecurables = [];

    /// <summary>SERVER, then every database.</summary>
    public ObservableCollection<string> Scopes { get; } = [];

    public string? Scope
    {
        get => _scope;
        set
        {
            if (value is not null && SetProperty(ref _scope, value))
            {
                _principal = null;
                _securable = null;
                Reload(principals: true);
            }
        }
    }

    public bool IsServer => _scope == ServerScope;

    public ObservableCollection<string> Principals { get; } = [];

    public string? Principal
    {
        get => _principal;
        set
        {
            if (SetProperty(ref _principal, value))
            {
                Reload(principals: false);
            }
        }
    }

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    public ObservableCollection<string> Securables { get; } = [];

    public string? Securable
    {
        get => _securable;
        set
        {
            if (SetProperty(ref _securable, value))
            {
                Reload(principals: false);
            }
        }
    }

    public ObservableCollection<MsPermission> Permissions { get; } = [];

    [ObservableProperty]
    public partial TextTable Effective { get; private set; } = TextTable.Empty;

    public event EventHandler<string>? CopyRequested;

    partial void OnSearchChanged(string value) => Filter();

    private void Filter()
    {
        Securables.Clear();
        foreach (var securable in _allSecurables.Where(s => s.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            Securables.Add(securable);
        }
    }

    private void Reload(bool principals)
    {
        if (!_quiet)
        {
            if (principals)
            {
                Principals.Clear();
            }

            OnPropertyChanged(nameof(IsServer));
            _ = RefreshAsync();
        }
    }

    /// <summary>The class of a securable as fn_builtin_permissions and fn_my_permissions name it, and its name for fn_my_permissions.</summary>
    internal static (string Class, string? Name) ClassOf(string securable) => securable switch
    {
        ServerScope => ("SERVER", null),
        "DATABASE" => ("DATABASE", null),
        _ when securable.StartsWith("SCHEMA::", StringComparison.Ordinal) => ("SCHEMA", Unbracket(securable[8..])),
        _ => ("OBJECT", Unbracket(securable[8..])),
    };

    private static string Unbracket(string name) => name.Replace("[", string.Empty, StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal);

    private string Use => IsServer ? "USE master;" : $"USE {Q(_scope)};";

    private async Task<TextTable> TableAsync(string sql) => await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true), $"{Use}\n{sql}").ConfigureAwait(true);

    protected override async Task LoadAsync()
    {
        _quiet = true;
        try
        {
            if (Scopes.Count == 0)
            {
                Scopes.Add(ServerScope);
                foreach (var row in (await TableAsync("SELECT name FROM sys.databases WHERE state = 0 AND source_database_id IS NULL AND HAS_DBACCESS(name) = 1 ORDER BY name").ConfigureAwait(true)).Rows)
                {
                    Scopes.Add(row[0]);
                }

                OnPropertyChanged(nameof(Scope));
            }

            if (Principals.Count == 0)
            {
                var principals = await TableAsync(IsServer
                    ? "SELECT name FROM sys.server_principals WHERE type IN ('S', 'U', 'G', 'E', 'X', 'R', 'C', 'K') AND name NOT LIKE '##%' AND name <> 'sa' ORDER BY name"
                    : "SELECT name FROM sys.database_principals WHERE type IN ('S', 'U', 'G', 'E', 'X', 'R', 'A', 'C', 'K') AND is_fixed_role = 0 AND name NOT IN ('dbo', 'guest', 'INFORMATION_SCHEMA', 'sys') ORDER BY name").ConfigureAwait(true);
                foreach (var row in principals.Rows)
                {
                    Principals.Add(row[0]);
                }

                _allSecurables = IsServer ? [ServerScope] : ["DATABASE", .. (await TableAsync("""
                    SELECT CONCAT('SCHEMA::', QUOTENAME(name)) FROM sys.schemas WHERE schema_id < 16384 AND name NOT IN ('sys', 'INFORMATION_SCHEMA', 'guest')
                    UNION ALL SELECT CONCAT('OBJECT::', QUOTENAME(SCHEMA_NAME(schema_id)), '.', QUOTENAME(name)) FROM sys.objects
                    WHERE is_ms_shipped = 0 AND type IN ('U', 'V', 'P', 'FN', 'IF', 'TF', 'SN', 'SO')
                    """).ConfigureAwait(true)).Rows.Select(r => r[0]).Order()];
                Filter();
                _principal = _principal is { } p && Principals.Contains(p) ? p : Principals.FirstOrDefault();
                _securable = _securable is { } s && _allSecurables.Contains(s) ? s : _allSecurables.FirstOrDefault();
                OnPropertyChanged(nameof(Principal));
                OnPropertyChanged(nameof(Securable));
            }

            Permissions.Clear();
            Effective = TextTable.Empty;
            if (_principal is { } principal && _securable is { } securable)
            {
                var (kind, name) = ClassOf(securable);
                var where = kind switch
                {
                    "SERVER" => "p.class = 100",
                    "DATABASE" => "p.class = 0",
                    "SCHEMA" => $"p.class = 3 AND p.major_id = SCHEMA_ID({S(name!)})",
                    _ => $"p.class = 1 AND p.major_id = OBJECT_ID({S(securable[8..])}) AND p.minor_id = 0",
                };
                var granted = (await TableAsync(IsServer
                    ? $"SELECT p.permission_name, p.state FROM sys.server_permissions p WHERE p.grantee_principal_id = SUSER_ID({S(principal)}) AND {where}"
                    : $"SELECT p.permission_name, p.state FROM sys.database_permissions p WHERE p.grantee_principal_id = DATABASE_PRINCIPAL_ID({S(principal)}) AND {where}").ConfigureAwait(true))
                    .Rows.ToDictionary(r => r[0], r => r[1]);
                var all = await TableAsync($"SELECT DISTINCT permission_name FROM sys.fn_builtin_permissions({S(kind)}) ORDER BY permission_name").ConfigureAwait(true);
                foreach (var row in all.Rows)
                {
                    var permission = new MsPermission(row[0], granted.GetValueOrDefault(row[0], string.Empty));
                    permission.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Script));
                    Permissions.Add(permission);
                }
            }
        }
        finally
        {
            _quiet = false;
        }

        OnPropertyChanged(nameof(Script));
        Status = Loc.Instance.Format("MsPermissions.Count", Permissions.Count(p => p.State.Length > 0));
    }

    public string Script => string.Join("\n", Statements);

    /// <summary>The GRANT, DENY and REVOKE statements that turn the loaded permissions into the edited ones.</summary>
    public IReadOnlyList<string> Statements
    {
        get
        {
            if (_principal is not { } principal || _securable is not { } securable)
            {
                return [];
            }

            var on = ClassOf(securable).Class is "SERVER" or "DATABASE" ? string.Empty : $" ON {securable}";
            var to = Q(principal);
            List<string> statements = [];
            foreach (var p in Permissions.Where(p => p.Wanted != p.State))
            {
                statements.Add((p.State, p.Wanted) switch
                {
                    (_, "") => $"REVOKE {p.Name}{on} FROM {to}{(p.State == "W" ? " CASCADE" : string.Empty)};",
                    (_, "D") => $"DENY {p.Name}{on} TO {to}{(p.State == "W" ? " CASCADE" : string.Empty)};",
                    ("W", "G") => $"REVOKE GRANT OPTION FOR {p.Name}{on} FROM {to} CASCADE;",
                    (_, "G") => $"GRANT {p.Name}{on} TO {to};",
                    _ => $"GRANT {p.Name}{on} TO {to} WITH GRANT OPTION;",
                });
            }

            return statements;
        }
    }

    [RelayCommand]
    public async Task Apply()
    {
        var statements = Statements;
        if (statements.Count == 0)
        {
            Status = Loc.Instance["Admin.NoChanges"];
            StatusIsError = false;
            return;
        }

        await RunAsync([Use, .. statements], "MsPermissions.Apply").ConfigureAwait(true);
    }

    /// <summary>What the principal can really do on the securable, roles and group memberships included.</summary>
    [RelayCommand]
    public async Task ShowEffective()
    {
        if (_principal is not { } principal || _securable is not { } securable)
        {
            return;
        }

        var (kind, name) = ClassOf(securable);
        IsBusy = true;
        try
        {
            Effective = await TableAsync($"""
                EXECUTE AS {(IsServer ? "LOGIN" : "USER")} = {S(principal)};
                SELECT permission_name FROM sys.fn_my_permissions({(name is null ? "NULL" : S(name))}, {S(kind)}) ORDER BY permission_name;
                REVERT;
                """).ConfigureAwait(true);
            Status = Loc.Instance.Format("MsPermissions.EffectiveCount", Effective.Rows.Count);
            StatusIsError = false;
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
    public void CopyScript() => CopyRequested?.Invoke(this, Script);
}
