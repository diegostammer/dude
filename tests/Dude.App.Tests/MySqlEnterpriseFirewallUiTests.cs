using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Testing;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.MySqlEnterpriseAuditUiTests;

namespace Dude.App.Tests;

/// <summary>
/// MySQL Enterprise Firewall (the component) as a DBA uses it: installed from the explorer, a group profile that records
/// an application's statements and then protects the server, its members and allowlist, detecting mode, the counters and
/// the blocked statements in the error log, and the firewall removed again.
/// </summary>
[Collection(MySqlEnterpriseUiCollection.Name)]
public class MySqlEnterpriseFirewallUiTests(EnterpriseServers servers)
{
    private void RequireImage() => Assert.SkipWhen(servers.Missing is not null, servers.Missing ?? string.Empty);

    private Task<string?> App(string sql) => AppAsync(servers.Host, servers.Port, sql);

    [AvaloniaFact]
    [Feature("ADMN-0068")]
    public async Task A_group_profile_records_an_application_then_protects_the_server_from_other_statements()
    {
        RequireImage();
        using var h = new Harness();
        var u = new User(h);
        Add(h, "Guarded", servers.Host, servers.Port);
        var firewall = await Open<MySqlFirewallViewModel>(h, u, "Guarded", "Explorer.Firewall");
        firewall.Status.ShouldBe(T("EntFirewall.State.None"));
        firewall.IsInstalled.ShouldBeFalse();

        // Installed as the component, with its tables in mysql and the right to use its functions.
        await Confirmed(u, h, firewall, "EntFirewall.Install", "GRANT FIREWALL_ADMIN ON *.* TO CURRENT_USER()");
        firewall.Installed.ShouldBe(AuditInstall.Component, firewall.Status);
        firewall.HasAccounts.ShouldBeFalse();
        firewall.Database.ShouldBe("mysql");

        // A group that records; the application's account joins it.
        u.Click(T("EntFirewall.Create"));
        firewall.Status.ShouldBe(T("EntFirewall.NoName"));
        u.Fill(T("EntFirewall.NewName"), "shop_app");
        u.Pick(T("EntFirewall.NewMode"), "RECORDING");
        await Confirmed(u, h, firewall, "EntFirewall.Create", "set_firewall_group_mode('shop_app', 'RECORDING')");
        u.ClickCell(u.Find<DataGrid>(T("EntFirewall.Profiles")), 0, T("DataSource.Name"));
        await Until(() => firewall.Selected is not null, "the group");
        firewall.IsGroupSelected.ShouldBeTrue();
        firewall.Selected!.KindText.ShouldBe(T("EntFirewall.Group"));
        u.Fill(T("EntFirewall.NewMember"), $"{EnterpriseServers.AppUser}@%");
        await Confirmed(u, h, firewall, "EntFirewall.AddMember", $"firewall_group_enlist('shop_app', '{EnterpriseServers.AppUser}@%')");
        await Until(() => firewall.Members.Count == 1, "the member");

        // What the application runs while recording becomes the allowlist.
        (await App("SELECT name FROM shop.customers WHERE id = 1")).ShouldBeNull();
        (await App("SELECT total FROM shop.orders WHERE customer_id = 2")).ShouldBeNull();
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !firewall.IsBusy && firewall.Rules.Count >= 2, "the recorded statements");
        firewall.Rules.ShouldContain("SELECT `total` FROM `shop` . `orders` WHERE `customer_id` = ?");
        h.Screenshot("mysql-firewall-recording");

        // Protecting: the recorded statements run (with other values), anything else is refused, and the rules are kept in the table.
        await Confirmed(u, h, firewall, "EntFirewall.Protect", "INSERT INTO `mysql`.firewall_group_allowlist (NAME, RULE) SELECT");
        firewall.Selected!.Mode.ShouldBe("PROTECTING");
        (await App("SELECT name FROM shop.customers WHERE id = 3")).ShouldBeNull();
        (await App("SELECT * FROM shop.customers")).ShouldNotBeNull();
        (await servers.ScalarAsync("SELECT COUNT(*) FROM mysql.firewall_group_allowlist WHERE NAME = 'shop_app'")).ShouldNotBe(0L);

        // An allowed statement added by hand, then removed again.
        u.Fill(T("EntFirewall.NewRule"), "SELECT * FROM shop.customers");
        await Confirmed(u, h, firewall, "EntFirewall.AddRule", "STATEMENT_DIGEST_TEXT('SELECT * FROM shop.customers')");
        (await App("SELECT * FROM shop.customers")).ShouldBeNull();
        u.ClickRow(u.Find<ListBox>(T("EntFirewall.Rules")), "SELECT * FROM `shop` . `customers`");
        await Confirmed(u, h, firewall, "EntFirewall.RemoveRule", "DELETE FROM `mysql`.firewall_group_allowlist");
        (await App("SELECT * FROM shop.customers")).ShouldNotBeNull();
        (await App("SELECT name FROM shop.customers WHERE id = 2")).ShouldBeNull("the other rules came back");

        // A member someone else removed meanwhile: the firewall's refusal stops the change and says why.
        u.Fill(T("EntFirewall.NewMember"), "batch@%");
        await Confirmed(u, h, firewall, "EntFirewall.AddMember");
        await Until(() => firewall.Members.Contains("batch@%"), "the second member");
        u.ClickRow(u.Find<ListBox>(T("EntFirewall.Members")), "batch@%");
        await servers.SqlAsync("SELECT firewall_group_delist('shop_app', 'batch@%')");
        await Confirmed(u, h, firewall, "EntFirewall.RemoveMember");
        firewall.StatusIsError.ShouldBeTrue();
        firewall.Status.ShouldBe("ERROR: account not found.");

        // Blocked statements in the error log, once the firewall writes them there.
        u.Tab("EntFirewall.Activity");
        await Confirmed(u, h, firewall, "EntFirewall.LogOn", "SET PERSIST component_firewall.trace = ON");
        firewall.LogsBlocked.ShouldBeTrue();
        (await App("SELECT id FROM shop.orders")).ShouldNotBeNull();
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !firewall.IsBusy && firewall.Blocked.Any(b => b.Contains("ACCESS DENIED", StringComparison.Ordinal)), "the blocked statement");
        var counters = u.Find<ListBox>(T("EntFirewall.Counters"));
        u.ClickRow(counters, counters.Items.Cast<string>().First(c => c.StartsWith("firewall_access_denied = ", StringComparison.OrdinalIgnoreCase)));
        u.ClickRow(u.Find<ListBox>(T("EntFirewall.Blocked")), firewall.Blocked.First(b => b.Contains("ACCESS DENIED", StringComparison.Ordinal)));
        h.Screenshot("mysql-firewall-activity");

        // Detecting lets everything through but notes what is not in the allowlist.
        u.Tab("EntFirewall.Profiles");
        await Confirmed(u, h, firewall, "EntFirewall.Detect");
        (await App("SELECT customer_id FROM shop.orders")).ShouldBeNull();
        u.Tab("EntFirewall.Activity");
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !firewall.IsBusy && firewall.Blocked.Any(b => b.Contains("SUSPICIOUS", StringComparison.Ordinal)), "the suspicious statement");
        await Confirmed(u, h, firewall, "EntFirewall.LogOff", "SET PERSIST log_error_verbosity = 2");
        firewall.LogsBlocked.ShouldBeFalse();

        // The member leaves; off; reset forgets the rules; the component goes.
        u.Tab("EntFirewall.Profiles");
        u.ClickCell(u.Find<DataGrid>(T("EntFirewall.Profiles")), 0, T("DataSource.Name"));
        await Until(() => firewall.Members.Count == 1, "the member");
        u.ClickRow(u.Find<ListBox>(T("EntFirewall.Members")), $"{EnterpriseServers.AppUser}@%");
        await Confirmed(u, h, firewall, "EntFirewall.RemoveMember", "firewall_group_delist(");
        await Confirmed(u, h, firewall, "EntFirewall.Off");
        firewall.Selected!.Mode.ShouldBe("OFF");
        await Confirmed(u, h, firewall, "EntFirewall.Reset", "DELETE FROM `mysql`.firewall_group_allowlist WHERE NAME = 'shop_app'");
        await Until(() => firewall.Selected is not null && firewall.Rules.Count == 0, "the rules to go");
        await Confirmed(u, h, firewall, "EntFirewall.Uninstall", "UNINSTALL COMPONENT 'file://component_firewall'");
        firewall.Installed.ShouldBe(AuditInstall.None);
        firewall.Profiles.ShouldBeEmpty();
    }
}
