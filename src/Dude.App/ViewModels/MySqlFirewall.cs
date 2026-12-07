using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Dialects;

namespace Dude.App.ViewModels;

/// <summary>A firewall profile: a group of accounts, or one account (the plugin's account profiles).</summary>
public sealed record FirewallProfile(string Name, bool IsGroup, string Mode)
{
    public string KindText => Loc.Instance[IsGroup ? "EntFirewall.Group" : "EntFirewall.Account"];

    public override string ToString() => Name;

    /// <summary>The function that sets the profile's mode in memory.</summary>
    internal string ModeFunction => IsGroup ? "set_firewall_group_mode" : "set_firewall_mode";

    /// <summary>The function that loads one rule into memory.</summary>
    internal string ReadFunction => IsGroup ? "read_firewall_group_allowlist" : "read_firewall_whitelist";

    /// <summary>The table that keeps profiles across restarts, its key column, and the rules' table.</summary>
    internal (string Profiles, string Key, string Rules) Tables => IsGroup ? ("firewall_groups", "NAME", "firewall_group_allowlist") : ("firewall_users", "USERHOST", "firewall_whitelist");

    /// <summary>The rules in memory (what the firewall uses now).</summary>
    internal string MemoryRules => IsGroup ? "performance_schema.firewall_group_allowlist" : "information_schema.MYSQL_FIREWALL_WHITELIST";
}

/// <summary>
/// MySQL Enterprise Firewall: installs or checks it (the component, or the older plugin with account profiles), its
/// group and account profiles with their modes (off, recording, protecting, detecting), group members, the allowlist of
/// each profile (view, add, remove), record-then-protect, the counters and the statements it blocked or found suspicious.
/// Changes go to the firewall in memory and to its tables, so they last across restarts.
/// </summary>
public sealed partial class MySqlFirewallViewModel : AdminDocument
{
    public const string KindName = "enterprise-firewall";

    public MySqlFirewallViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("EntFirewall.Title", source.Name))
    {
        InstallChoices = [new(AuditInstall.Component, Loc.Instance["Enterprise.Component"]), new(AuditInstall.Plugin, Loc.Instance["Enterprise.Plugin"])];
        InstallChoice = InstallChoices[0];
        Modes = ["OFF", "RECORDING", "PROTECTING", "DETECTING"];
        NewMode = Modes[0];
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("EntFirewall.Title", source.Name);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(InstallState), nameof(HasAccounts))]
    public partial AuditInstall Installed { get; private set; }

    public bool IsInstalled => Installed != AuditInstall.None;

    /// <summary>Account profiles exist with the plugin only.</summary>
    public bool HasAccounts => Installed == AuditInstall.Plugin;

    public string InstallState => Loc.Instance["EntFirewall.State." + Installed];

    public IReadOnlyList<Choice<AuditInstall>> InstallChoices { get; }

    [ObservableProperty]
    public partial Choice<AuditInstall> InstallChoice { get; set; }

    /// <summary>The database that holds the firewall's tables.</summary>
    [ObservableProperty]
    public partial string Database { get; private set; } = "mysql";

    public IReadOnlyList<string> Modes { get; }

    public ObservableCollection<FirewallProfile> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(IsGroupSelected))]
    public partial FirewallProfile? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    public bool IsGroupSelected => Selected?.IsGroup == true;

    partial void OnSelectedChanged(FirewallProfile? value) => _ = LoadProfileAsync(value);

    /// <summary>The selected profile's rules in memory (normalized statements).</summary>
    public ObservableCollection<string> Rules { get; } = [];

    [ObservableProperty]
    public partial string? SelectedRule { get; set; }

    /// <summary>The accounts of the selected group.</summary>
    public ObservableCollection<string> Members { get; } = [];

    [ObservableProperty]
    public partial string? SelectedMember { get; set; }

    /// <summary>The Firewall_* status counters.</summary>
    public ObservableCollection<string> Counters { get; } = [];

    /// <summary>What the firewall wrote to the error log: statements it denied, or found suspicious in detecting mode.</summary>
    public ObservableCollection<string> Blocked { get; } = [];

    /// <summary>The firewall writes the statements it denies or finds suspicious to the error log (its trace, and notes kept).</summary>
    [ObservableProperty]
    public partial bool LogsBlocked { get; private set; }

    /// <summary>Turns the error log notes of denied and suspicious statements on (persisted).</summary>
    [RelayCommand]
    public Task LogOn() => SetLoggingAsync(true);

    [RelayCommand]
    public Task LogOff() => SetLoggingAsync(false);

    private Task SetLoggingAsync(bool on) => RunAsync(
    [
        $"SET PERSIST {(Installed == AuditInstall.Component ? "component_firewall.trace" : "mysql_firewall_trace")} = {(on ? "ON" : "OFF")}",
        $"SET PERSIST log_error_verbosity = {(on ? 3 : 2)}",
    ], "EntFirewall.Logging");

    // ---- New profile, member and rule ---------------------------------------------------------------

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    /// <summary>A new profile is a group (else an account, user@host, with the plugin).</summary>
    [ObservableProperty]
    public partial bool NewIsGroup { get; set; } = true;

    [ObservableProperty]
    public partial string NewMode { get; set; }

    /// <summary>An account to add to the selected group (user@host).</summary>
    [ObservableProperty]
    public partial string NewMember { get; set; } = string.Empty;

    /// <summary>A statement to allow (it is normalized: literals become "?").</summary>
    [ObservableProperty]
    public partial string NewRule { get; set; } = string.Empty;

    // ---- Installation ---------------------------------------------------------------------------------

    internal static IReadOnlyList<string> InstallStatements(AuditInstall how)
    {
        const string Groups = "CREATE TABLE IF NOT EXISTS mysql.firewall_groups (NAME VARCHAR(288) PRIMARY KEY, MODE ENUM('OFF','RECORDING','PROTECTING','DETECTING') NOT NULL DEFAULT 'OFF', USERHOST VARCHAR(288)) ENGINE=InnoDB";
        const string GroupRules = "CREATE TABLE IF NOT EXISTS mysql.firewall_group_allowlist (NAME VARCHAR(288) NOT NULL, RULE TEXT CHARACTER SET utf8mb3 COLLATE utf8mb3_bin NOT NULL, ID INT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY) ENGINE=InnoDB";
        const string Grant = "GRANT FIREWALL_ADMIN ON *.* TO CURRENT_USER()"; // the firewall's functions want it, even from root
        const string Membership = "CREATE TABLE IF NOT EXISTS mysql.firewall_membership (GROUP_ID VARCHAR(288), MEMBER_ID VARCHAR(288), PRIMARY KEY (GROUP_ID, MEMBER_ID)) ENGINE=InnoDB";
        return how == AuditInstall.Component
            ? [Groups, GroupRules, Membership, "INSTALL COMPONENT 'file://component_firewall' SET PERSIST component_firewall.database = 'mysql'", Grant]
            :
            [
                Groups, GroupRules, Membership,
                "CREATE TABLE IF NOT EXISTS mysql.firewall_users (USERHOST VARCHAR(288) PRIMARY KEY, MODE ENUM('OFF','RECORDING','PROTECTING','RESET','DETECTING') DEFAULT 'OFF') ENGINE=InnoDB",
                "CREATE TABLE IF NOT EXISTS mysql.firewall_whitelist (USERHOST VARCHAR(288) NOT NULL, RULE TEXT NOT NULL, ID INT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY) ENGINE=InnoDB",
                "INSTALL PLUGIN mysql_firewall SONAME 'firewall.so'", "INSTALL PLUGIN mysql_firewall_whitelist SONAME 'firewall.so'",
                "INSTALL PLUGIN mysql_firewall_users SONAME 'firewall.so'", Grant,
            ];
    }

    [RelayCommand]
    public Task Install() => RunAsync(InstallStatements(InstallChoice.Value), "EntFirewall.Install");

    /// <summary>Removes the firewall from the server (its tables stay, so a new installation finds the profiles again).</summary>
    [RelayCommand]
    public Task Uninstall() => RunAsync(Installed == AuditInstall.Component
        ? ["UNINSTALL COMPONENT 'file://component_firewall'"]
        : ["UNINSTALL PLUGIN mysql_firewall", "UNINSTALL PLUGIN mysql_firewall_whitelist", "UNINSTALL PLUGIN mysql_firewall_users"], "EntFirewall.Uninstall");

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        var component = (await MySqlQueries.TableAsync(session,
            "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'mysql' AND TABLE_NAME = 'component'").ConfigureAwait(true)).Rows[0][0] != "0"
            && (await MySqlQueries.TableAsync(session, "SELECT COUNT(*) FROM mysql.component WHERE component_urn = 'file://component_firewall'").ConfigureAwait(true)).Rows[0][0] != "0";
        var plugin = (await MySqlQueries.TableAsync(session,
            "SELECT COUNT(*) FROM information_schema.PLUGINS WHERE PLUGIN_NAME = 'MYSQL_FIREWALL' AND PLUGIN_STATUS = 'ACTIVE'").ConfigureAwait(true)).Rows[0][0] != "0";
        Installed = component ? AuditInstall.Component : plugin ? AuditInstall.Plugin : AuditInstall.None;
        Database = component
            ? (await MySqlQueries.TableAsync(session, "SELECT VARIABLE_VALUE FROM performance_schema.global_variables WHERE VARIABLE_NAME = 'component_firewall.database'")
                .ConfigureAwait(true)).Rows.Select(r => r[0]).FirstOrDefault(v => v.Length > 0) ?? "mysql"
            : "mysql";
        var selected = Selected?.Name;
        Profiles.Clear();
        Counters.Clear();
        Blocked.Clear();
        if (IsInstalled)
        {
            foreach (var row in (await MySqlQueries.TableAsync(session, "SELECT NAME, MODE FROM performance_schema.firewall_groups ORDER BY NAME").ConfigureAwait(true)).Rows)
            {
                Profiles.Add(new FirewallProfile(row[0], true, row[1]));
            }

            if (HasAccounts)
            {
                foreach (var row in (await MySqlQueries.TableAsync(session, "SELECT USERHOST, MODE FROM information_schema.MYSQL_FIREWALL_USERS ORDER BY USERHOST").ConfigureAwait(true)).Rows)
                {
                    Profiles.Add(new FirewallProfile(row[0], false, row[1]));
                }
            }

            var logging = (await MySqlQueries.TableAsync(session,
                "SELECT VARIABLE_NAME, VARIABLE_VALUE FROM performance_schema.global_variables WHERE VARIABLE_NAME IN ('component_firewall.trace', 'mysql_firewall_trace', 'log_error_verbosity')")
                .ConfigureAwait(true)).Rows.ToDictionary(r => r[0], r => r[1], StringComparer.Ordinal);
            LogsBlocked = logging.GetValueOrDefault("log_error_verbosity") == "3"
                && logging.GetValueOrDefault(Installed == AuditInstall.Component ? "component_firewall.trace" : "mysql_firewall_trace") == "ON";
            foreach (var row in (await MySqlQueries.TableAsync(session, "SHOW GLOBAL STATUS LIKE 'Firewall%'").ConfigureAwait(true)).Rows)
            {
                Counters.Add($"{row[0]} = {row[1]}");
            }

            foreach (var row in (await MySqlQueries.TableAsync(session,
                "SELECT LOGGED, DATA FROM performance_schema.error_log WHERE DATA LIKE '%ACCESS DENIED%' OR DATA LIKE '%SUSPICIOUS%' ORDER BY LOGGED DESC LIMIT 200").ConfigureAwait(true)).Rows)
            {
                Blocked.Add($"{row[0]}  {row[1]}");
            }
        }

        Status = InstallState;
        Selected = Profiles.FirstOrDefault(p => p.Name == selected);
    }

    private async Task LoadProfileAsync(FirewallProfile? profile)
    {
        Rules.Clear();
        Members.Clear();
        if (profile is null)
        {
            return;
        }

        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            var key = profile.IsGroup ? "NAME" : "USERHOST";
            foreach (var row in (await MySqlQueries.TableAsync(session,
                $"SELECT RULE FROM {profile.MemoryRules} WHERE {key} = {Dialect.StringLiteral(profile.Name)} ORDER BY RULE").ConfigureAwait(true)).Rows)
            {
                Rules.Add(row[0]);
            }

            if (profile.IsGroup)
            {
                foreach (var row in (await MySqlQueries.TableAsync(session,
                    $"SELECT MEMBER_ID FROM performance_schema.firewall_membership WHERE GROUP_ID = {Dialect.StringLiteral(profile.Name)} ORDER BY MEMBER_ID").ConfigureAwait(true)).Rows)
                {
                    Members.Add(row[0]);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
    }

    // ---- Statements ----------------------------------------------------------------------------------

    private string Table(string name) => $"{Dialect.Quote(Database)}.{name}";

    /// <summary>The statements that set a profile's mode in memory and in its table; leaving recording keeps the recorded rules.</summary>
    internal IReadOnlyList<string> ModeStatements(FirewallProfile profile, string mode)
    {
        var (profiles, key, rules) = profile.Tables;
        var name = Dialect.StringLiteral(profile.Name);
        var stored = mode == "RESET" ? "OFF" : mode;
        List<string> statements =
        [
            $"SELECT {profile.ModeFunction}({name}, {Dialect.StringLiteral(mode)})",
            $"INSERT INTO {Table(profiles)} ({key}, MODE) VALUES ({name}, '{stored}') ON DUPLICATE KEY UPDATE MODE = '{stored}'",
        ];
        if (mode == "RESET")
        {
            statements.Add($"DELETE FROM {Table(rules)} WHERE {key} = {name}");
        }
        else if (mode != "RECORDING")
        {
            statements.Add($"INSERT INTO {Table(rules)} ({key}, RULE) SELECT m.{key}, m.RULE FROM {profile.MemoryRules} m WHERE m.{key} = {name} " +
                $"AND NOT EXISTS (SELECT 1 FROM {Table(rules)} t WHERE t.{key} = m.{key} AND t.RULE = m.RULE)");
        }

        return statements;
    }

    /// <summary>Adds a rule (the statement normalized) to the table and to memory.</summary>
    internal IReadOnlyList<string> AddRuleStatements(FirewallProfile profile, string statement)
    {
        var (_, key, rules) = profile.Tables;
        var name = Dialect.StringLiteral(profile.Name);
        var normalized = $"STATEMENT_DIGEST_TEXT({Dialect.StringLiteral(statement)})";
        return
        [
            $"INSERT INTO {Table(rules)} ({key}, RULE) VALUES ({name}, {normalized})",
            $"SELECT {profile.ReadFunction}({name}, {normalized})",
        ];
    }

    /// <summary>Removes a rule from the table and reloads the profile's rules into memory (which keeps its mode).</summary>
    internal IReadOnlyList<string> RemoveRuleStatements(FirewallProfile profile, string rule)
    {
        var (_, key, rules) = profile.Tables;
        var name = Dialect.StringLiteral(profile.Name);
        return
        [
            $"DELETE FROM {Table(rules)} WHERE {key} = {name} AND RULE = {Dialect.StringLiteral(rule)}",
            $"SELECT {profile.ModeFunction}({name}, 'RESET')",
            $"SELECT {profile.ReadFunction}({key}, RULE) FROM {Table(rules)} WHERE {key} = {name}",
            $"SELECT {profile.ModeFunction}({name}, {Dialect.StringLiteral(profile.Mode)})",
        ];
    }

    /// <summary>Runs firewall statements after the user confirmed them; a function's answer other than OK stops with it.</summary>
    private async Task FirewallAsync(IReadOnlyList<string> statements, string titleKey)
    {
        var sql = string.Join("\n", statements);
        if (Confirm is { } confirm && !await confirm(Loc.Instance[titleKey], Loc.Instance.Format("Explorer.RunConfirm", sql)).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            foreach (var statement in statements)
            {
                var result = await MySqlQueries.TableAsync(session, statement).ConfigureAwait(true);
                if (result.Rows.FirstOrDefault(r => r[0].StartsWith("ERROR", StringComparison.Ordinal) || r[0] == "FAIL") is { } refused)
                {
                    throw new InvalidOperationException(refused[0]);
                }
            }

            await RefreshAsync().ConfigureAwait(true);
            (Status, StatusIsError) = (Loc.Instance.Format("Admin.Done", statements.Count), false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (e.Message, true);
        }
    }

    // ---- Commands ------------------------------------------------------------------------------------

    [RelayCommand]
    public Task CreateProfile()
    {
        if (NewName.Trim().Length == 0)
        {
            (Status, StatusIsError) = (Loc.Instance["EntFirewall.NoName"], true);
            return Task.CompletedTask;
        }

        return FirewallAsync(ModeStatements(new FirewallProfile(NewName.Trim(), NewIsGroup, NewMode), NewMode), "EntFirewall.Create");
    }

    /// <summary>Sets the selected profile's mode (RESET forgets its rules and turns it off).</summary>
    [RelayCommand]
    public Task SetMode(string mode) => Selected is { } profile ? FirewallAsync(ModeStatements(profile, mode), "EntFirewall.SetMode") : Task.CompletedTask;

    [RelayCommand]
    public Task AddMember() => Selected is { IsGroup: true } group && NewMember.Trim().Length > 0
        ? FirewallAsync(
        [
            $"SELECT firewall_group_enlist({Dialect.StringLiteral(group.Name)}, {Dialect.StringLiteral(NewMember.Trim())})",
            $"INSERT IGNORE INTO {Table("firewall_membership")} (GROUP_ID, MEMBER_ID) VALUES ({Dialect.StringLiteral(group.Name)}, {Dialect.StringLiteral(NewMember.Trim())})",
        ], "EntFirewall.AddMember")
        : Task.CompletedTask;

    [RelayCommand]
    public Task RemoveMember() => Selected is { IsGroup: true } group && SelectedMember is { } member
        ? FirewallAsync(
        [
            $"SELECT firewall_group_delist({Dialect.StringLiteral(group.Name)}, {Dialect.StringLiteral(member)})",
            $"DELETE FROM {Table("firewall_membership")} WHERE GROUP_ID = {Dialect.StringLiteral(group.Name)} AND MEMBER_ID = {Dialect.StringLiteral(member)}",
        ], "EntFirewall.RemoveMember")
        : Task.CompletedTask;

    [RelayCommand]
    public Task AddRule() => Selected is { } profile && NewRule.Trim().Length > 0
        ? FirewallAsync(AddRuleStatements(profile, NewRule.Trim()), "EntFirewall.AddRule")
        : Task.CompletedTask;

    [RelayCommand]
    public Task RemoveRule() => Selected is { } profile && SelectedRule is { } rule
        ? FirewallAsync(RemoveRuleStatements(profile, rule), "EntFirewall.RemoveRule")
        : Task.CompletedTask;
}
