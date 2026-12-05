using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A MySQL account (or MariaDB role) in the list: user name and host pattern.</summary>
public sealed record AccountItem(string User, string Host, bool IsRole = false)
{
    public string Label => IsRole && Host.Length == 0 ? User : $"{User}@{Host}";
}

/// <summary>A privilege ticked or not (as loaded, to know what changed).</summary>
public sealed partial class GrantChoice(string name, bool granted, string group = "") : ObservableObject
{
    public string Name => name;

    /// <summary>"Object", "DDL" or "Other" for schema privileges.</summary>
    public string Group => group;

    /// <summary>The check box's accessible name (schema privileges say so, to stay apart from the global ones).</summary>
    public string AutomationName => group.Length == 0 ? name : Loc.Instance.Format("Accounts.SchemaPrivilege", name);

    public bool WasGranted { get; set; } = granted;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = granted;
}

/// <summary>Privileges on the schemas a name pattern matches ("shop", "shop%", "%" for all).</summary>
public sealed class SchemaGrant(string pattern, bool isNew)
{
    public string Pattern => pattern;

    public bool IsNew => isNew;

    public ObservableCollection<GrantChoice> Privileges { get; } = [];

    public IEnumerable<GrantChoice> ObjectRights => Privileges.Where(p => p.Group == "Object");

    public IEnumerable<GrantChoice> DdlRights => Privileges.Where(p => p.Group == "DDL");

    public IEnumerable<GrantChoice> OtherRights => Privileges.Where(p => p.Group == "Other");
}

/// <summary>A bundle of global privileges for a kind of administrator; ticking it ticks them all.</summary>
public sealed partial class RolePreset(string key, IReadOnlyList<string> privileges) : ObservableObject
{
    public string Key => key;

    public string Title => Loc.Instance[key];

    public IReadOnlyList<string> Privileges => privileges;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>When an account's password expires.</summary>
public enum ExpiryPolicy
{
    Default,
    Never,
    Interval,
}

/// <summary>
/// MySQL and MariaDB accounts: login (name, host, authentication plugin, password), password expiry, account lock and
/// failed-login lock, TLS requirement, resource limits, administrative presets and global privileges, schema
/// privileges by name or pattern, and roles; every change shown as SQL and run after asking.
/// </summary>
public sealed partial class MySqlUsersViewModel : AdminDocument
{
    public const string KindName = "accounts";

    /// <summary>Privileges a schema entry offers, by group.</summary>
    internal static readonly (string Group, string[] Names)[] SchemaPrivileges =
    [
        ("Object", ["SELECT", "INSERT", "UPDATE", "DELETE", "EXECUTE", "SHOW VIEW"]),
        ("DDL", ["CREATE", "ALTER", "REFERENCES", "INDEX", "CREATE VIEW", "CREATE ROUTINE", "ALTER ROUTINE", "EVENT", "DROP", "TRIGGER"]),
        ("Other", ["GRANT OPTION", "CREATE TEMPORARY TABLES", "LOCK TABLES"]),
    ];

    /// <summary>The administrative presets (DUDE's own bundles) and the global privileges each one ticks.</summary>
    internal static readonly (string Key, string[] Privileges)[] Presets =
    [
        ("Accounts.Preset.Administrator", ["*"]),
        ("Accounts.Preset.Maintenance", ["RELOAD", "SHUTDOWN", "PROCESS", "SYSTEM_VARIABLES_ADMIN"]),
        ("Accounts.Preset.Processes", ["PROCESS", "CONNECTION_ADMIN"]),
        ("Accounts.Preset.UserManager", ["CREATE USER", "RELOAD", "ROLE_ADMIN"]),
        ("Accounts.Preset.Monitoring", ["PROCESS", "REPLICATION CLIENT"]),
        ("Accounts.Preset.Backup", ["SELECT", "LOCK TABLES", "SHOW VIEW", "EVENT", "TRIGGER", "RELOAD", "PROCESS", "REPLICATION CLIENT", "BACKUP_ADMIN"]),
        ("Accounts.Preset.Designer", ["CREATE", "ALTER", "DROP", "INDEX", "REFERENCES", "CREATE VIEW", "SHOW VIEW", "CREATE ROUTINE", "ALTER ROUTINE", "EVENT", "TRIGGER", "CREATE TEMPORARY TABLES"]),
        ("Accounts.Preset.DataEditor", ["SELECT", "INSERT", "UPDATE", "DELETE", "LOCK TABLES", "EXECUTE"]),
        ("Accounts.Preset.Replication", ["REPLICATION SLAVE", "REPLICATION CLIENT", "REPLICATION_SLAVE_ADMIN"]),
    ];

    private Dictionary<string, string> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private bool _presetsChanging;

    /// <summary>The account to select after the next reload (a renamed or new one).</summary>
    private AccountItem? _reselect;

    public MySqlUsersViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Accounts.Title", source.Name))
    {
        ExpiryPolicies = [new(ExpiryPolicy.Default, Loc.Instance["Accounts.Expiry.Default"]), new(ExpiryPolicy.Never, Loc.Instance["Accounts.Expiry.Never"]), new(ExpiryPolicy.Interval, Loc.Instance["Accounts.Expiry.Interval"])];
        Expiry = ExpiryPolicies[0];
        TlsRequirements = ["NONE", "SSL", "X509"];
        foreach (var (key, privileges) in Presets)
        {
            var preset = new RolePreset(key, privileges);
            preset.PropertyChanged += (_, e) => PresetToggled(preset, e.PropertyName);
            RolePresets.Add(preset);
        }
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Accounts.Title", source.Name);

    public ObservableCollection<AccountItem> Accounts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial AccountItem? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    /// <summary>MariaDB (its own syntax for plugins and roles).</summary>
    [ObservableProperty]
    public partial bool IsMariaDb { get; private set; }

    /// <summary>The server has ALTER USER with expiry, lock and limits (MySQL 5.7.6+, MariaDB 10.4+).</summary>
    [ObservableProperty]
    public partial bool HasAlterUser { get; private set; }

    /// <summary>Failed-login lock and random passwords (MySQL 8.0.19+).</summary>
    [ObservableProperty]
    public partial bool HasLoginLock { get; private set; }

    /// <summary>The server has roles (MySQL 8.0+, MariaDB 10.0.5+).</summary>
    [ObservableProperty]
    public partial bool HasRoles { get; private set; }

    // ---- Login --------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string HostPattern { get; set; } = string.Empty;

    public ObservableCollection<string> Plugins { get; } = [];

    [ObservableProperty]
    public partial string? Plugin { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmPassword { get; set; } = string.Empty;

    /// <summary>The account still has a pre-4.1 password hash.</summary>
    [ObservableProperty]
    public partial bool HasOldPassword { get; private set; }

    /// <summary>The password the server generated last, to pass on to the account's owner.</summary>
    [ObservableProperty]
    public partial string GeneratedPassword { get; private set; } = string.Empty;

    // ---- Account limits and locks ---------------------------------------------------------------

    public IReadOnlyList<Choice<ExpiryPolicy>> ExpiryPolicies { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpiryInterval))]
    public partial Choice<ExpiryPolicy> Expiry { get; set; }

    public bool HasExpiryInterval => Expiry.Value == ExpiryPolicy.Interval;

    [ObservableProperty]
    public partial decimal ExpiryDays { get; set; } = 90;

    [ObservableProperty]
    public partial bool Locked { get; set; }

    [ObservableProperty]
    public partial bool PasswordExpired { get; private set; }

    /// <summary>Failed logins in a row that lock the account (0: never).</summary>
    [ObservableProperty]
    public partial decimal FailedLogins { get; set; }

    /// <summary>Days the account stays locked after them (0: until unlocked).</summary>
    [ObservableProperty]
    public partial decimal LockDays { get; set; } = 1;

    public IReadOnlyList<string> TlsRequirements { get; }

    [ObservableProperty]
    public partial string TlsRequirement { get; set; } = "NONE";

    [ObservableProperty]
    public partial decimal MaxQueries { get; set; }

    [ObservableProperty]
    public partial decimal MaxUpdates { get; set; }

    [ObservableProperty]
    public partial decimal MaxConnections { get; set; }

    [ObservableProperty]
    public partial decimal MaxUserConnections { get; set; }

    // ---- Privileges and roles -------------------------------------------------------------------

    public ObservableCollection<RolePreset> RolePresets { get; } = [];

    public ObservableCollection<GrantChoice> GlobalPrivileges { get; } = [];

    public ObservableCollection<SchemaGrant> SchemaGrants { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSchemaGrant))]
    public partial SchemaGrant? SelectedSchemaGrant { get; set; }

    public bool HasSchemaGrant => SelectedSchemaGrant is not null;

    /// <summary>Databases to pick a schema entry from.</summary>
    public ObservableCollection<string> Schemas { get; } = [];

    /// <summary>The schema (or pattern) of a new entry.</summary>
    [ObservableProperty]
    public partial string NewSchemaPattern { get; set; } = string.Empty;

    /// <summary>Roles the account may be given.</summary>
    public ObservableCollection<GrantChoice> Roles { get; } = [];

    /// <summary>Asks for a name (title, suggestion); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskName { get; set; }

    /// <summary>Asks for a secret (title); null when cancelled.</summary>
    public Func<string, Task<string?>>? AskSecret { get; set; }

    /// <summary>The statements that would save the account, as text (passwords hidden).</summary>
    public string Preview => string.Join("\n", Statements().Select(Hide));

    private static string Hide(string statement)
    {
        var at = statement.IndexOf(" BY '", StringComparison.Ordinal);
        at = at < 0 ? statement.IndexOf("PASSWORD('", StringComparison.Ordinal) : at + 4;
        return at < 0 ? statement : statement[..(at + (statement[at] == 'P' ? 9 : 0))] + "'…'" + statement[(statement.IndexOf('\'', at + (statement[at] == 'P' ? 10 : 1)) + 1)..];
    }

    protected override async void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Selected) && Selected is { } account)
        {
            await LoadAccountAsync(account).ConfigureAwait(true);
        }
        else if (e.PropertyName is not (nameof(Preview) or nameof(Status) or nameof(StatusIsError) or nameof(IsBusy) or nameof(Title)))
        {
            OnPropertyChanged(nameof(Preview));
        }
    }

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var server = session.Server;
        IsMariaDb = server.Product == "MariaDB";
        HasAlterUser = IsMariaDb ? server.AtLeast(10, 4) : server.Version >= new Version(5, 7, 6);
        HasLoginLock = !IsMariaDb && server.Version >= new Version(8, 0, 19);
        HasRoles = server.Supports("roles");
        var selected = Selected;
        var users = await MySqlQueries.TableAsync(session, "SELECT * FROM mysql.user ORDER BY User, Host").ConfigureAwait(true);
        var isRole = users.Columns.ToList().FindIndex(c => c.Equals("is_role", StringComparison.OrdinalIgnoreCase));
        Accounts.Clear();
        Roles.Clear();
        foreach (var row in users.Rows)
        {
            var item = new AccountItem(row[1], row[0], isRole >= 0 && row[isRole] == "Y");
            if (!item.IsRole)
            {
                Accounts.Add(item);
            }

            if (HasRoles && (item.IsRole || !IsMariaDb))
            {
                Roles.Add(new GrantChoice(item.Label, false));
            }
        }

        Plugins.Clear();
        foreach (var plugin in (await MySqlQueries.TableAsync(session,
            "SELECT PLUGIN_NAME FROM information_schema.PLUGINS WHERE PLUGIN_TYPE = 'AUTHENTICATION' AND PLUGIN_STATUS = 'ACTIVE' ORDER BY 1").ConfigureAwait(true)).Rows)
        {
            Plugins.Add(plugin[0]);
        }

        Schemas.Clear();
        foreach (var schema in (await MySqlQueries.TableAsync(session, "SHOW DATABASES").ConfigureAwait(true)).Rows)
        {
            Schemas.Add(schema[0]);
        }

        GlobalPrivileges.Clear();
        foreach (var privilege in (await MySqlQueries.TableAsync(session, "SHOW PRIVILEGES").ConfigureAwait(true)).Rows
            .Select(r => r[0].ToUpperInvariant()).Where(p => p is not ("USAGE" or "PROXY")).Distinct(StringComparer.Ordinal))
        {
            GlobalPrivileges.Add(new GrantChoice(privilege, false));
        }

        foreach (var choice in GlobalPrivileges)
        {
            choice.PropertyChanged += (_, _) => SyncPresets();
        }

        var wanted = _reselect ?? selected;
        _reselect = null;
        Selected = Accounts.FirstOrDefault(a => a == wanted) ?? (selected is null ? null : Accounts.FirstOrDefault());
        if (Selected is { } current && current == selected && current == wanted)
        {
            await LoadAccountAsync(current).ConfigureAwait(true);
        }
    }

    /// <summary>The account as SQL names it: 'user'@'host' (MariaDB roles without a host).</summary>
    internal string Name(AccountItem account) =>
        account.IsRole && account.Host.Length == 0 ? Dialect.StringLiteral(account.User) : $"{Dialect.StringLiteral(account.User)}@{Dialect.StringLiteral(account.Host)}";

    private string Grantee(AccountItem account) => $"'{account.User.Replace("'", "''", StringComparison.Ordinal)}'@'{account.Host.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>Reads everything about the account into the editor.</summary>
    private async Task LoadAccountAsync(AccountItem account)
    {
        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            var d = Dialect;
            var row = await MySqlQueries.TableAsync(session,
                $"SELECT * FROM mysql.user WHERE User = {d.StringLiteral(account.User)} AND Host = {d.StringLiteral(account.Host)}").ConfigureAwait(true);
            _loaded = row.Columns.Zip(row.Rows.Count == 0 ? row.Columns.Select(_ => string.Empty) : row.Rows[0])
                .GroupBy(p => p.First, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Second, StringComparer.OrdinalIgnoreCase);
            if (IsMariaDb && !_loaded.ContainsKey("password_lifetime"))
            {
                // MariaDB keeps the expiry policy and the lock in mysql.global_priv's JSON only (-1: the server's default).
                var priv = await MySqlQueries.TableAsync(session, $"""
                    SELECT IFNULL(JSON_VALUE(Priv, '$.password_lifetime'), -1), IF(JSON_VALUE(Priv, '$.account_locked') IN ('true', '1'), 'Y', 'N')
                    FROM mysql.global_priv WHERE User = {d.StringLiteral(account.User)} AND Host = {d.StringLiteral(account.Host)}
                    """).ConfigureAwait(true);
                if (priv.Rows.Count == 1)
                {
                    _loaded["password_lifetime"] = priv.Rows[0][0] == "-1" ? string.Empty : priv.Rows[0][0];
                    _loaded["account_locked"] = priv.Rows[0][1];
                }
            }

            UserName = account.User;
            HostPattern = account.Host;
            Plugin = _loaded.GetValueOrDefault("plugin") is { Length: > 0 } plugin ? plugin : null;
            if (Plugin is { } current && !Plugins.Contains(current))
            {
                Plugins.Add(current);
            }

            Password = string.Empty;
            ConfirmPassword = string.Empty;
            var hash = _loaded.GetValueOrDefault("authentication_string") is { Length: > 0 } auth ? auth : _loaded.GetValueOrDefault("Password") ?? string.Empty;
            HasOldPassword = Plugin == "mysql_old_password" || (Plugin is null or "" && hash.Length == 16);
            PasswordExpired = _loaded.GetValueOrDefault("password_expired") == "Y";
            Locked = _loaded.GetValueOrDefault("account_locked") == "Y";
            var lifetime = _loaded.GetValueOrDefault("password_lifetime");
            Expiry = lifetime is null or "" ? ExpiryPolicies[0] : lifetime == "0" ? ExpiryPolicies[1] : ExpiryPolicies[2];
            ExpiryDays = decimal.TryParse(lifetime, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days > 0 ? days : 90;
            TlsRequirement = _loaded.GetValueOrDefault("ssl_type") switch
            {
                "ANY" => "SSL",
                "X509" => "X509",
                _ => "NONE",
            };
            MaxQueries = Number("max_questions");
            MaxUpdates = Number("max_updates");
            MaxConnections = Number("max_connections");
            MaxUserConnections = Number("max_user_connections");
            (FailedLogins, LockDays) = LoginLock(_loaded.GetValueOrDefault("User_attributes"));

            var grantee = d.StringLiteral(Grantee(account));
            var global = (await MySqlQueries.TableAsync(session,
                $"SELECT PRIVILEGE_TYPE, IS_GRANTABLE FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = {grantee}").ConfigureAwait(true)).Rows;
            var granted = global.Select(r => r[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (global.Any(r => r[1] == "YES"))
            {
                granted.Add("GRANT OPTION");
            }

            foreach (var choice in GlobalPrivileges)
            {
                choice.WasGranted = granted.Contains(choice.Name);
                choice.IsChecked = choice.WasGranted;
            }

            SchemaGrants.Clear();
            var schemaRows = (await MySqlQueries.TableAsync(session,
                $"SELECT TABLE_SCHEMA, PRIVILEGE_TYPE, IS_GRANTABLE FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE = {grantee} ORDER BY 1").ConfigureAwait(true)).Rows;
            foreach (var schema in schemaRows.GroupBy(r => r[0], StringComparer.Ordinal))
            {
                var names = schema.Select(r => r[1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (schema.Any(r => r[2] == "YES"))
                {
                    names.Add("GRANT OPTION");
                }

                SchemaGrants.Add(NewSchemaGrant(schema.Key, names, isNew: false));
            }

            SelectedSchemaGrant = SchemaGrants.FirstOrDefault();
            if (HasRoles)
            {
                var memberships = IsMariaDb
                    ? $"SELECT Role, '' FROM mysql.roles_mapping WHERE User = {d.StringLiteral(account.User)} AND Host = {d.StringLiteral(account.Host)}"
                    : $"SELECT FROM_USER, FROM_HOST FROM mysql.role_edges WHERE TO_USER = {d.StringLiteral(account.User)} AND TO_HOST = {d.StringLiteral(account.Host)}";
                var roles = (await MySqlQueries.TableAsync(session, memberships).ConfigureAwait(true)).Rows
                    .Select(r => new AccountItem(r[0], r[1], IsMariaDb).Label).ToHashSet(StringComparer.Ordinal);
                foreach (var role in Roles)
                {
                    role.WasGranted = roles.Contains(role.Name);
                    role.IsChecked = role.WasGranted;
                }
            }

            SyncPresets();
            OnPropertyChanged(nameof(Preview));
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
        }
    }

    private decimal Number(string column) => decimal.TryParse(_loaded.GetValueOrDefault(column), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    /// <summary>Failed logins and lock days from MySQL 8's User_attributes JSON (0 and 1 when not set).</summary>
    internal static (decimal Attempts, decimal Days) LoginLock(string? attributes)
    {
        if (string.IsNullOrEmpty(attributes))
        {
            return (0, 1);
        }

        using var json = System.Text.Json.JsonDocument.Parse(attributes);
        if (!json.RootElement.TryGetProperty("Password_locking", out var locking))
        {
            return (0, 1);
        }

        var attempts = locking.TryGetProperty("failed_login_attempts", out var a) ? a.GetDecimal() : 0;
        var days = locking.TryGetProperty("password_lock_time_days", out var t) ? t.GetDecimal() : 1;
        return (attempts, days < 0 ? 0 : days);
    }

    private SchemaGrant NewSchemaGrant(string pattern, IReadOnlySet<string> granted, bool isNew)
    {
        var grant = new SchemaGrant(pattern, isNew);
        foreach (var (group, names) in SchemaPrivileges)
        {
            foreach (var name in names)
            {
                var choice = new GrantChoice(name, granted.Contains(name), group);
                choice.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Preview));
                grant.Privileges.Add(choice);
            }
        }

        return grant;
    }

    /// <summary>Ticks the presets whose privileges are all ticked.</summary>
    private void SyncPresets()
    {
        if (_presetsChanging)
        {
            return;
        }

        _presetsChanging = true;
        foreach (var preset in RolePresets)
        {
            var members = PresetMembers(preset).ToList();
            preset.IsChecked = members.Count > 0 && members.All(p => p.IsChecked);
        }

        _presetsChanging = false;
        OnPropertyChanged(nameof(Preview));
    }

    private IEnumerable<GrantChoice> PresetMembers(RolePreset preset) =>
        preset.Privileges is ["*"]
            ? GlobalPrivileges.Where(p => p.Name != "GRANT OPTION")
            : GlobalPrivileges.Where(p => preset.Privileges.Any(name => string.Equals(name, p.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Aliases.GetValueOrDefault(name), p.Name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Names MariaDB 10.5+ gives privileges the presets know by their MySQL name.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["REPLICATION CLIENT"] = "BINLOG MONITOR",
        ["REPLICATION_SLAVE_ADMIN"] = "REPLICATION SLAVE ADMIN",
    };

    private void PresetToggled(RolePreset preset, string? property)
    {
        if (property != nameof(RolePreset.IsChecked) || _presetsChanging)
        {
            return;
        }

        _presetsChanging = true;
        foreach (var privilege in PresetMembers(preset))
        {
            privilege.IsChecked = preset.IsChecked;
        }

        _presetsChanging = false;
        SyncPresets();
    }

    /// <summary>The statements that save the account as edited.</summary>
    internal IReadOnlyList<string> Statements()
    {
        if (Selected is not { } account)
        {
            return [];
        }

        var statements = new List<string>();
        var target = account;
        if (UserName.Trim() != account.User || HostPattern.Trim() != account.Host)
        {
            target = account with { User = UserName.Trim(), Host = HostPattern.Trim() };
            statements.Add($"RENAME USER {Name(account)} TO {Name(target)}");
        }

        var name = Name(target);
        var d = Dialect;
        var plugin = Plugin is { Length: > 0 } chosen && chosen != (_loaded.GetValueOrDefault("plugin") ?? string.Empty) ? chosen : null;
        if (Password.Length > 0 || plugin is not null)
        {
            statements.Add(PasswordStatement(name, plugin, Password.Length > 0 ? Password : null));
        }

        var options = new List<string>();
        if (MaxQueries != Number("max_questions"))
        {
            options.Add($"MAX_QUERIES_PER_HOUR {MaxQueries.ToString("0", CultureInfo.InvariantCulture)}");
        }

        if (MaxUpdates != Number("max_updates"))
        {
            options.Add($"MAX_UPDATES_PER_HOUR {MaxUpdates.ToString("0", CultureInfo.InvariantCulture)}");
        }

        if (MaxConnections != Number("max_connections"))
        {
            options.Add($"MAX_CONNECTIONS_PER_HOUR {MaxConnections.ToString("0", CultureInfo.InvariantCulture)}");
        }

        if (MaxUserConnections != Number("max_user_connections"))
        {
            options.Add($"MAX_USER_CONNECTIONS {MaxUserConnections.ToString("0", CultureInfo.InvariantCulture)}");
        }

        if (options.Count > 0)
        {
            statements.Add(HasAlterUser ? $"ALTER USER {name} WITH {string.Join(' ', options)}" : $"GRANT USAGE ON *.* TO {name} WITH {string.Join(' ', options)}");
        }

        var loadedTls = _loaded.GetValueOrDefault("ssl_type") switch { "ANY" => "SSL", "X509" => "X509", _ => "NONE" };
        if (TlsRequirement != loadedTls)
        {
            statements.Add(HasAlterUser ? $"ALTER USER {name} REQUIRE {TlsRequirement}" : $"GRANT USAGE ON *.* TO {name} REQUIRE {TlsRequirement}");
        }

        if (HasAlterUser)
        {
            var lifetime = _loaded.GetValueOrDefault("password_lifetime");
            var expiry = Expiry.Value switch
            {
                ExpiryPolicy.Default => lifetime is null or "" ? null : "DEFAULT",
                ExpiryPolicy.Never => lifetime == "0" ? null : "NEVER",
                _ => lifetime == ExpiryDays.ToString("0", CultureInfo.InvariantCulture) ? null : $"INTERVAL {ExpiryDays.ToString("0", CultureInfo.InvariantCulture)} DAY",
            };
            if (expiry is not null)
            {
                statements.Add($"ALTER USER {name} PASSWORD EXPIRE {expiry}");
            }

            if (Locked != (_loaded.GetValueOrDefault("account_locked") == "Y"))
            {
                statements.Add($"ALTER USER {name} ACCOUNT {(Locked ? "LOCK" : "UNLOCK")}");
            }
        }

        if (HasLoginLock && (FailedLogins, LockDays) != LoginLock(_loaded.GetValueOrDefault("User_attributes")))
        {
            statements.Add($"ALTER USER {name} FAILED_LOGIN_ATTEMPTS {FailedLogins.ToString("0", CultureInfo.InvariantCulture)} PASSWORD_LOCK_TIME " +
                (LockDays == 0 ? "UNBOUNDED" : LockDays.ToString("0", CultureInfo.InvariantCulture)));
        }

        statements.AddRange(GrantStatements(GlobalPrivileges, "*.*", name));
        foreach (var schema in SchemaGrants)
        {
            statements.AddRange(GrantStatements(schema.Privileges, $"{d.Quote(schema.Pattern)}.*", name));
        }

        foreach (var role in Roles.Where(r => r.IsChecked != r.WasGranted))
        {
            var roleName = Accounts.Concat(RoleAccounts()).First(a => a.Label == role.Name);
            statements.Add(role.IsChecked ? $"GRANT {Name(roleName)} TO {name}" : $"REVOKE {Name(roleName)} FROM {name}");
        }

        return statements;
    }

    private IEnumerable<AccountItem> RoleAccounts() => Roles.Select(r => r.Name.Contains('@', StringComparison.Ordinal)
        ? new AccountItem(r.Name[..r.Name.LastIndexOf('@')], r.Name[(r.Name.LastIndexOf('@') + 1)..])
        : new AccountItem(r.Name, string.Empty, true));

    /// <summary>GRANT for newly ticked privileges and REVOKE for unticked ones, on <paramref name="on"/>.</summary>
    private static IEnumerable<string> GrantStatements(IEnumerable<GrantChoice> privileges, string on, string name)
    {
        var list = privileges.ToList();
        var grant = list.Where(p => p.IsChecked && !p.WasGranted && p.Name != "GRANT OPTION").Select(p => p.Name).ToList();
        var revoke = list.Where(p => !p.IsChecked && p.WasGranted && p.Name != "GRANT OPTION").Select(p => p.Name).ToList();
        var option = list.FirstOrDefault(p => p.Name == "GRANT OPTION");
        if (revoke.Count > 0)
        {
            yield return $"REVOKE {string.Join(", ", revoke)} ON {on} FROM {name}";
        }

        if (option is { IsChecked: false, WasGranted: true })
        {
            yield return $"REVOKE GRANT OPTION ON {on} FROM {name}";
        }

        if (grant.Count > 0 || option is { IsChecked: true, WasGranted: false })
        {
            yield return $"GRANT {(grant.Count == 0 ? "USAGE" : string.Join(", ", grant))} ON {on} TO {name}{(option is { IsChecked: true, WasGranted: false } ? " WITH GRANT OPTION" : string.Empty)}";
        }
    }

    /// <summary>Sets a password (and authentication plugin) the way the server's version and product spell it.</summary>
    private string PasswordStatement(string name, string? plugin, string? password)
    {
        var d = Dialect;
        if (IsMariaDb)
        {
            return plugin is null
                ? $"ALTER USER {name} IDENTIFIED BY {d.StringLiteral(password!)}"
                : $"ALTER USER {name} IDENTIFIED VIA {plugin}{(password is null ? string.Empty : $" USING PASSWORD({d.StringLiteral(password)})")}";
        }

        return HasAlterUser
            ? $"ALTER USER {name} IDENTIFIED{(plugin is null ? string.Empty : " WITH " + plugin)}{(password is null ? string.Empty : " BY " + d.StringLiteral(password))}"
            : $"SET PASSWORD FOR {name} = PASSWORD({d.StringLiteral(password ?? string.Empty)})";
    }

    /// <summary>Checks the two password fields agree before saving.</summary>
    [RelayCommand]
    public Task Save()
    {
        Status = null;
        StatusIsError = false;
        if (Password != ConfirmPassword)
        {
            Status = Loc.Instance["Accounts.PasswordsDiffer"];
            StatusIsError = true;
            return Task.CompletedTask;
        }

        _reselect = Selected! with { User = UserName.Trim(), Host = HostPattern.Trim() };
        return RunAsync(Statements(), "Accounts.Save");
    }

    /// <summary>Creates an account from "name@host" (any host when none is given).</summary>
    [RelayCommand]
    public async Task NewAccount()
    {
        if (AskName is null || await AskName(Loc.Instance["Accounts.New"], "user@%").ConfigureAwait(true) is not { Length: > 0 } text)
        {
            return;
        }

        var at = text.LastIndexOf('@');
        var account = at < 0 ? new AccountItem(text.Trim(), "%") : new AccountItem(text[..at].Trim(), text[(at + 1)..].Trim());
        _reselect = account;
        await RunAsync([$"CREATE USER {Name(account)}"], "Accounts.New").ConfigureAwait(true);
    }

    /// <summary>Creates a role (MySQL 8.0+, MariaDB 10.0.5+).</summary>
    [RelayCommand]
    public async Task NewRole()
    {
        if (AskName is not null && await AskName(Loc.Instance["Accounts.NewRole"], string.Empty).ConfigureAwait(true) is { Length: > 0 } role)
        {
            await RunAsync([$"CREATE ROLE {(IsMariaDb ? Dialect.StringLiteral(role.Trim()) : Name(new AccountItem(role.Trim(), "%")))}"], "Accounts.NewRole").ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public Task DropAccount() => Selected is { } account ? RunAsync([$"DROP USER {Name(account)}"], "Accounts.Drop") : Task.CompletedTask;

    /// <summary>Makes the account choose a new password at its next login.</summary>
    [RelayCommand]
    public Task ExpirePassword() => Selected is { } account ? RunAsync([$"ALTER USER {Name(account)} PASSWORD EXPIRE"], "Accounts.Expire") : Task.CompletedTask;

    /// <summary>Takes every privilege away from the account.</summary>
    [RelayCommand]
    public Task RevokeAll() => Selected is { } account ? RunAsync([$"REVOKE ALL PRIVILEGES, GRANT OPTION FROM {Name(account)}"], "Accounts.RevokeAll") : Task.CompletedTask;

    /// <summary>Gives the account a random password and shows it (the server makes it on MySQL 8.0.18+).</summary>
    [RelayCommand]
    public Task RandomPassword() => SetRandomAsync(expire: false);

    /// <summary>Gives the account a random temporary password that must be changed at the next login.</summary>
    [RelayCommand]
    public Task ResetToExpired() => SetRandomAsync(expire: true);

    private async Task SetRandomAsync(bool expire)
    {
        if (Selected is not { } account)
        {
            return;
        }

        var name = Name(account);
        var title = Loc.Instance[expire ? "Accounts.ResetExpired" : "Accounts.RandomPassword"];
        var server = HasLoginLock;
        var password = server ? null : RandomText();
        var statement = server
            ? $"ALTER USER {name} IDENTIFIED BY RANDOM PASSWORD{(expire ? " PASSWORD EXPIRE" : string.Empty)}"
            : PasswordStatement(name, null, password);
        if (Confirm is { } confirm && !await confirm(title, Loc.Instance.Format("Explorer.RunConfirm", Hide(statement))).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            var result = await MySqlQueries.TableAsync(session, statement).ConfigureAwait(true);
            password ??= result.Rows[0][2];
            if (expire && !server)
            {
                await ObjectSql.QueryAsync(session, $"ALTER USER {name} PASSWORD EXPIRE").ConfigureAwait(true);
            }

            await RefreshAsync().ConfigureAwait(true);
            GeneratedPassword = password;
            Status = Loc.Instance.Format("Accounts.Generated", account.Label);
            StatusIsError = false;
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
        }
    }

    /// <summary>20 random letters and digits.</summary>
    internal static string RandomText() => RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 20);

    /// <summary>Replaces a pre-4.1 password hash: asks for the password and stores it with the native hashing.</summary>
    [RelayCommand]
    public async Task UpgradePassword()
    {
        if (Selected is not { } account || AskSecret is null || await AskSecret(Loc.Instance["Accounts.Upgrade"]).ConfigureAwait(true) is not { Length: > 0 } password)
        {
            return;
        }

        var name = Name(account);
        await RunAsync(IsMariaDb
            ? [$"ALTER USER {name} IDENTIFIED VIA mysql_native_password USING PASSWORD({Dialect.StringLiteral(password)})"]
            : ["SET SESSION old_passwords = 0", $"SET PASSWORD FOR {name} = PASSWORD({Dialect.StringLiteral(password)})"], "Accounts.Upgrade").ConfigureAwait(true);
    }

    /// <summary>Adds a schema entry for the database or pattern typed or picked.</summary>
    [RelayCommand]
    public void AddSchemaGrant()
    {
        var pattern = NewSchemaPattern.Trim();
        if (pattern.Length > 0 && SchemaGrants.All(s => s.Pattern != pattern))
        {
            var grant = NewSchemaGrant(pattern, new HashSet<string>(), isNew: true);
            SchemaGrants.Add(grant);
            SelectedSchemaGrant = grant;
        }
    }

    /// <summary>Takes away every privilege of the selected schema entry.</summary>
    [RelayCommand]
    public void RemoveSchemaGrant()
    {
        if (SelectedSchemaGrant is { } grant)
        {
            foreach (var privilege in grant.Privileges)
            {
                privilege.IsChecked = false;
            }

            if (grant.IsNew)
            {
                SchemaGrants.Remove(grant);
            }
        }
    }

    /// <summary>The generated password to the clipboard.</summary>
    [RelayCommand]
    public void CopyGenerated()
    {
        if (GeneratedPassword.Length > 0)
        {
            CopyRequested?.Invoke(this, GeneratedPassword);
        }
    }

    /// <summary>Raised to put text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;
}
