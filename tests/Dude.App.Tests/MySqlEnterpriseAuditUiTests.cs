using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Testing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// MySQL Enterprise Audit and Enterprise Firewall as a DBA uses them from the explorer: installing them (the components,
/// or the older plugins on a second server), audit filters and the accounts they apply to, reading the audit log page by
/// page with filters and exporting it; firewall profiles recorded then protecting, their allowlists and members, the
/// counters and the statements the firewall blocked.
/// </summary>
[Collection(MySqlEnterpriseUiCollection.Name)]
public class MySqlEnterpriseAuditUiTests(EnterpriseServers servers)
{
    private void RequireImage() => Assert.SkipWhen(servers.Missing is not null, servers.Missing ?? string.Empty);

    internal static DataSource Add(Harness h, string name, string host, int port)
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            DriverId = "mysql",
            Host = host,
            Port = port,
            Database = "shop",
            User = "root",
            Tls = new TlsSettings { Mode = TlsMode.Disable },
        });
        h.Services.Secrets.Set(source.SecretKey, EnterpriseServers.RootPassword);
        return source;
    }

    internal static async Task<TDocument> Open<TDocument>(Harness h, User u, string source, string item)
        where TDocument : AdminDocument
    {
        await u.ExpandSource(h, source);
        u.ChooseFromSubmenu(u.TreeRow(source), T("Explorer.AdminMenu"), T("Explorer.Enterprise"), T(item));
        var document = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TDocument>();
        await Until(() => !document.IsBusy && document.Status is { Length: > 0 }, "the document to load", 60);
        return document;
    }

    /// <summary>Clicks a button whose statements the user confirms, and waits for them to run.</summary>
    internal static async Task Confirmed(User u, Harness h, AdminDocument document, string button, string? expect = null)
    {
        var answered = false;
        void Watch(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => answered |= e.PropertyName == nameof(AdminDocument.Status);
        u.Click(T(button));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
        if (expect is not null)
        {
            h.ViewModel.Confirm.Message.ShouldContain(expect);
        }

        document.PropertyChanged += Watch;
        try
        {
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => answered && !document.IsBusy, "the statements to run", 60);
        }
        finally
        {
            document.PropertyChanged -= Watch;
        }
    }

    /// <summary>A statement of the application account; the server's refusal, or null when it ran.</summary>
    internal static async Task<string?> AppAsync(string host, int port, string sql)
    {
        await using var connection = new MySqlConnector.MySqlConnection(
            $"Server={host};Port={port};User ID={EnterpriseServers.AppUser};Password={EnterpriseServers.AppPassword};Database=shop;Pooling=false;SSL Mode=None;Allow Public Key Retrieval=true");
        try
        {
            await connection.OpenAsync();
            await using var command = new MySqlConnector.MySqlCommand(sql, connection);
            await command.ExecuteScalarAsync();
            return null;
        }
        catch (MySqlConnector.MySqlException e)
        {
            return e.Message;
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0067")]
    public async Task The_audit_component_is_installed_filtered_per_account_read_page_by_page_and_exported()
    {
        RequireImage();
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        Add(h, "Audited", servers.Host, servers.Port);
        var audit = await Open<MySqlAuditViewModel>(h, u, "Audited", "Explorer.AuditInspector");
        audit.Status.ShouldBe(T("EntAudit.State.None"));

        // Installed as the component: its tables, the component, and the right to use its functions.
        u.Pick(T("Enterprise.InstallAs"), T("Enterprise.Component"));
        await Confirmed(u, h, audit, "EntAudit.Install", "INSTALL COMPONENT 'file://component_audit_log'");
        audit.Installed.ShouldBe(AuditInstall.Component, audit.Status);
        u.Tab("EntAudit.Settings");
        var settings = u.Find<ListBox>(T("EntAudit.Settings"));
        settings.Items.Cast<string>().ShouldContain(s => s.StartsWith("audit_log.file", StringComparison.Ordinal));
        u.ClickRow(settings, settings.Items.Cast<string>().First(s => s.StartsWith("audit_log.file", StringComparison.Ordinal)));
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !audit.IsBusy, "the inspector to reload");
        audit.Installed.ShouldBe(AuditInstall.Component);

        // Filters: from a preset, under another name, a definition that is not JSON, one removed.
        u.Tab("EntAudit.Filters");
        u.Pick(T("EntAudit.Preset"), "log_all");
        await Confirmed(u, h, audit, "EntAudit.SaveFilter", "audit_log_filter_set_filter('log_all'");
        u.Pick(T("EntAudit.Preset"), "log_connections");
        u.Fill(T("EntAudit.FilterName"), "connections_only");
        await Confirmed(u, h, audit, "EntAudit.SaveFilter");
        audit.Filters.Select(f => f.Name).ShouldBe(["connections_only", "log_all"]);
        u.Fill(T("EntAudit.Definition"), "{ \"filter\": ");
        u.Click(T("EntAudit.SaveFilter"));
        audit.StatusIsError.ShouldBeTrue();
        audit.Status.ShouldStartWith(T("EntAudit.BadJson").Split('{')[0]);
        u.ClickRow(u.Find<ListBox>(T("EntAudit.FilterList")), "connections_only");
        audit.FilterDefinition.ShouldContain("connection");
        await Confirmed(u, h, audit, "EntAudit.RemoveFilter", "audit_log_filter_remove_filter('connections_only')");
        audit.Filters.Select(f => f.Name).ShouldBe(["log_all"]);
        h.Screenshot("mysql-audit-filters");

        // Accounts: every account logs everything; one assignment made and taken back.
        u.Tab("EntAudit.Assignments");
        u.Pick(T("EntAudit.AssignFilter"), "log_all");
        u.Fill(T("EntAudit.Account"), "%");
        await Confirmed(u, h, audit, "EntAudit.Assign", "audit_log_filter_set_user('%', 'log_all')");
        u.Fill(T("EntAudit.Account"), $"{EnterpriseServers.AppUser}@%");
        await Confirmed(u, h, audit, "EntAudit.Assign");
        audit.Assignments.Select(a => a.Account).ShouldBe(["%", $"{EnterpriseServers.AppUser}@%"]);
        u.ClickCell(u.Find<DataGrid>(T("EntAudit.Assignments")), 1, T("EntAudit.Account"));
        await Confirmed(u, h, audit, "EntAudit.Unassign", $"audit_log_filter_remove_user('{EnterpriseServers.AppUser}@%')");
        audit.Assignments.Select(a => a.Account).ShouldBe(["%"]);

        // A filter someone else removed meanwhile: the audit function's refusal is shown.
        u.Tab("EntAudit.Filters");
        u.Pick(T("EntAudit.Preset"), "log_none");
        await Confirmed(u, h, audit, "EntAudit.SaveFilter");
        u.Tab("EntAudit.Assignments");
        u.Pick(T("EntAudit.AssignFilter"), "log_none");
        await servers.SqlAsync("SELECT audit_log_filter_remove_filter('log_none')");
        await Confirmed(u, h, audit, "EntAudit.Assign");
        audit.StatusIsError.ShouldBeTrue();
        audit.Status.ShouldNotBeNull().ShouldContain("log_none");

        // An application's statements land in the log.
        var start = DateTime.UtcNow.AddSeconds(-2).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        for (var i = 0; i < 3; i++)
        {
            (await AppAsync(servers.Host, servers.Port, $"SELECT 'audit-me-{i}'")).ShouldBeNull();
        }

        // Read from a start time, two events a page; the pages read stay available.
        u.Tab("Backup.Log");
        u.Fill(T("EntAudit.Start"), start);
        u.Number(T("EntAudit.PageSize"), 2);
        u.Click(T("EntAudit.ReadLog"));
        await Until(() => !audit.IsBusy, "the first page");
        audit.StatusIsError.ShouldBeFalse(audit.Status);
        audit.Events.Count.ShouldBe(2);
        audit.HasPrevious.ShouldBeFalse();
        var first = audit.Events[0];
        while (audit.HasNext)
        {
            u.Click(u.Find<Button>(T("Table.NextPage")));
            await Until(() => !audit.IsBusy, "the next page");
        }

        audit.Page.ShouldBeGreaterThan(1);
        u.Click(u.Find<Button>(T("Table.PreviousPage")));
        u.Click(u.Find<Button>(T("Table.NextPage")));
        await Until(() => !audit.IsBusy, "a page read before");
        u.Click(u.Find<Button>(T("Table.PreviousPage")));
        while (audit.HasPrevious)
        {
            u.Click(u.Find<Button>(T("Table.PreviousPage")));
        }

        audit.Events[0].ShouldBe(first);

        // Everything from the start in one page, then narrowed by account, class and statement text.
        u.Number(T("EntAudit.PageSize"), 1000);
        u.Click(T("EntAudit.ReadLog"));
        await Until(() => !audit.IsBusy, "the log");
        u.Fill(T("DataSource.User"), EnterpriseServers.AppUser);
        u.Pick(T("EntAudit.Class"), "general");
        u.Fill(T("EntAudit.Statement"), "audit-me");
        audit.Events.Select(e => e.Statement).ShouldBe(["SELECT 'audit-me-0'", "SELECT 'audit-me-1'", "SELECT 'audit-me-2'"], ignoreOrder: true);
        u.Fill(T("EntAudit.End"), "2000-01-01 00:00:00");
        audit.Events.ShouldBeEmpty();
        u.Fill(T("EntAudit.End"), string.Empty);
        u.ClickCell(u.Find<DataGrid>(T("EntAudit.Events")), 0, T("QueryLog.Time"));
        u.Find<TextBox>(T("EntAudit.EventJson")).Text.ShouldNotBeNull().ShouldContain("\"class\":\"general\"");
        u.Click(u.Find<TextBox>(T("EntAudit.EventJson")));
        h.Screenshot("mysql-audit-log");

        // Exported as CSV and as JSON; a cancelled export writes nothing.
        var folder = Path.Combine(servers.Folder, "audit");
        Directory.CreateDirectory(folder);
        dialogs.SaveAs.Enqueue(Path.Combine(folder, "audit.csv"));
        u.Click(T("EntAudit.Export"));
        await Until(() => File.Exists(Path.Combine(folder, "audit.csv")), "the CSV file");
        var csv = await File.ReadAllLinesAsync(Path.Combine(folder, "audit.csv"));
        csv[0].ShouldBe("time,class,event,connection,user,host,statement,status");
        csv.Length.ShouldBe(4);
        csv.ShouldContain(l => l.Contains(",SELECT 'audit-me-1',", StringComparison.Ordinal));
        dialogs.SaveAs.Enqueue(Path.Combine(folder, "audit.json"));
        u.Click(T("EntAudit.Export"));
        await Until(() => File.Exists(Path.Combine(folder, "audit.json")), "the JSON file");
        System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "audit.json")))!.AsArray().Count.ShouldBe(3);
        audit.Status.ShouldBe(T("EntAudit.Exported").Replace("{0}", "3", StringComparison.Ordinal).Replace("{1}", Path.Combine(folder, "audit.json"), StringComparison.Ordinal));
        u.Click(T("EntAudit.Export"));
        dialogs.Asked.Count.ShouldBe(3);

        // A start the server cannot read says so.
        u.Fill(T("EntAudit.Start"), "yesterday");
        u.Click(T("EntAudit.ReadLog"));
        await Until(() => !audit.IsBusy, "the refusal");
        audit.StatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("ADMN-0067", "ADMN-0068")]
    public async Task The_older_audit_and_firewall_plugins_are_installed_and_used_with_account_profiles()
    {
        RequireImage();
        var (host, port) = await servers.PluginServerAsync();
        using var h = new Harness();
        var u = new User(h);
        Add(h, "Plugins", host, port);

        // The audit plugin: its functions and the JSON format it reads (from the next start); filters work at once.
        var audit = await Open<MySqlAuditViewModel>(h, u, "Plugins", "Explorer.AuditInspector");
        u.Pick(T("Enterprise.InstallAs"), T("Enterprise.Plugin"));
        await Confirmed(u, h, audit, "EntAudit.Install", "SET PERSIST_ONLY audit_log_format = 'JSON'");
        audit.Installed.ShouldBe(AuditInstall.Plugin, audit.Status);
        audit.InstallState.ShouldBe(T("EntAudit.State.Plugin"));
        u.Tab("EntAudit.Filters");
        u.Pick(T("EntAudit.Preset"), "log_queries");
        await Confirmed(u, h, audit, "EntAudit.SaveFilter");
        audit.Filters.Select(f => f.Name).ShouldBe(["log_queries"]);
        u.Fill(T("EntAudit.FilterName"), "odd");
        u.Fill(T("EntAudit.Definition"), "{ \"filter\": { \"nonsense\": 1 } }");
        await Confirmed(u, h, audit, "EntAudit.SaveFilter");
        audit.StatusIsError.ShouldBeTrue();
        audit.Status.ShouldNotBeNull().ShouldStartWith("ERROR: 'nonsense'");
        u.Tab("Backup.Log");
        u.Click(T("EntAudit.ReadLog"));
        await Until(() => !audit.IsBusy, "the refusal");
        audit.StatusIsError.ShouldBeTrue();
        audit.Status.ShouldNotBeNull().ShouldContain("JSON");

        // No Enterprise Backup ran on this server: no history to show or restore from.
        var history = await Open<EnterpriseBackupHistoryViewModel>(h, u, "Plugins", "Explorer.BackupHistory");
        history.HasHistory.ShouldBeFalse();
        history.Status.ShouldBe(T("MebHistory.None"));
        history.Type = "FULL"; // a kind chosen before that the server no longer has
        await history.RefreshAsync();
        history.Type.ShouldBe(history.Types[0]);
        u.ChooseFromSubmenu(u.TreeRow("Plugins"), T("Explorer.AdminMenu"), T("Explorer.Enterprise"), T("Explorer.EnterpriseRestore"));
        var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<EnterpriseRestoreViewModel>();
        u.Click(T("MebRestore.LoadBackups"));
        await Until(() => !restore.IsBusy && restore.StatusIsError, "the missing history");
        restore.Backups.ShouldBeEmpty();

        // The firewall plugin, with an account profile recorded then protecting.
        var firewall = await Open<MySqlFirewallViewModel>(h, u, "Plugins", "Explorer.Firewall");
        firewall.Status.ShouldBe(T("EntFirewall.State.None"));
        u.Pick(T("Enterprise.InstallAs"), T("Enterprise.Plugin"));
        await Confirmed(u, h, firewall, "EntFirewall.Install", "INSTALL PLUGIN mysql_firewall SONAME 'firewall.so'");
        firewall.Installed.ShouldBe(AuditInstall.Plugin, firewall.Status);
        u.Fill(T("EntFirewall.NewName"), $"{EnterpriseServers.AppUser}@%");
        u.Check(T("EntFirewall.IsGroup"), false);
        u.Pick(T("EntFirewall.NewMode"), "RECORDING");
        await Confirmed(u, h, firewall, "EntFirewall.Create", $"set_firewall_mode('{EnterpriseServers.AppUser}@%', 'RECORDING')");
        (await AppAsync(host, port, "SELECT id FROM shop.items WHERE id = 1")).ShouldBeNull();
        u.ClickCell(u.Find<DataGrid>(T("EntFirewall.Profiles")), 0, T("DataSource.Name"));
        await Until(() => firewall.Rules.Count > 0, "the recorded rules");
        firewall.Selected!.KindText.ShouldBe(T("EntFirewall.Account"));
        firewall.IsGroupSelected.ShouldBeFalse();
        await Confirmed(u, h, firewall, "EntFirewall.Protect", "INSERT INTO `mysql`.firewall_whitelist");
        firewall.Selected!.Mode.ShouldBe("PROTECTING");
        (await AppAsync(host, port, "SELECT id FROM shop.items WHERE id = 2")).ShouldBeNull();
        (await AppAsync(host, port, "SELECT COUNT(*) FROM shop.items")).ShouldNotBeNull().ShouldContain("Firewall");

        // A rule added, then taken away again.
        u.Fill(T("EntFirewall.NewRule"), "SELECT COUNT(*) FROM shop.items");
        await Confirmed(u, h, firewall, "EntFirewall.AddRule", "read_firewall_whitelist(");
        (await AppAsync(host, port, "SELECT COUNT(*) FROM shop.items")).ShouldBeNull();
        await Until(() => firewall.Rules.Contains("SELECT COUNT ( * ) FROM `shop` . `items`"), "the new rule");
        u.ClickRow(u.Find<ListBox>(T("EntFirewall.Rules")), "SELECT COUNT ( * ) FROM `shop` . `items`");
        await Confirmed(u, h, firewall, "EntFirewall.RemoveRule");
        (await AppAsync(host, port, "SELECT COUNT(*) FROM shop.items")).ShouldNotBeNull();
        (await AppAsync(host, port, "SELECT id FROM shop.items WHERE id = 3")).ShouldBeNull();
        u.Tab("EntFirewall.Activity");
        u.Find<ListBox>(T("EntFirewall.Counters")).Items.Cast<string>().ShouldContain(c => c.StartsWith("Firewall_access_denied = ", StringComparison.Ordinal) && !c.EndsWith(" 0", StringComparison.Ordinal));
        await Confirmed(u, h, firewall, "EntFirewall.LogOn", "SET PERSIST mysql_firewall_trace = ON");
        firewall.LogsBlocked.ShouldBeTrue();
        await Confirmed(u, h, firewall, "EntFirewall.LogOff");
        firewall.LogsBlocked.ShouldBeFalse();
        u.Tab("EntFirewall.Profiles");

        // Reset forgets the rules; the plugin goes away again.
        await Confirmed(u, h, firewall, "EntFirewall.Reset");
        firewall.Profiles.Single().Mode.ShouldBe("OFF");
        u.ClickCell(u.Find<DataGrid>(T("EntFirewall.Profiles")), 0, T("DataSource.Name"));
        await Until(() => firewall.Selected is not null, "the profile");
        firewall.Rules.ShouldBeEmpty();
        await Confirmed(u, h, firewall, "EntFirewall.Record", $"set_firewall_mode('{EnterpriseServers.AppUser}@%', 'RECORDING')");
        await Until(() => firewall.Profiles.Single().Mode == "RECORDING", "the profile to record again");
        await Confirmed(u, h, firewall, "EntFirewall.Uninstall", "UNINSTALL PLUGIN mysql_firewall");
        firewall.Installed.ShouldBe(AuditInstall.None);
    }
}
