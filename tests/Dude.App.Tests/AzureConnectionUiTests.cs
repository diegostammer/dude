using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Testing.Azure;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Data sources that sign in with a linked Microsoft account, and the firewall question their servers raise.</summary>
public class AzureConnectionUiTests
{
    private const string Prod = "/subscriptions/sub-prod/resourceGroups/rg-data/providers";

    [AvaloniaFact]
    [Feature("CONN-0010", "CONN-0297", "CONN-0008", "CONN-0299")]
    public async Task A_data_source_signs_in_with_a_linked_account_and_its_firewall_is_answered_from_the_test()
    {
        using var stub = new AzureStub();
        var sql = new AzureServerDriver("sqlserver", () => stub.Under(Prod + "/Microsoft.Sql/servers/contoso-sql/firewallRules").Count == 0);
        var mysql = new AzureServerDriver("mysql", () => stub.Under(Prod + "/Microsoft.DBforMySQL/flexibleServers/contoso-my/firewallRules").Count == 0, "unknown");
        using var h = new Harness(s =>
        {
            s.UseStub(stub);
            s.Drivers.Register(sql);
            s.Drivers.Register(mysql);
        });
        var u = new User(h);
        var ada = await h.Services.LinkAsync();

        // A SQL login on an Azure SQL server: the firewall asks for a rule; Azure may refuse it; giving up fails the test.
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "SQL Server");
        u.FillField(T("DataSource.Name"), "Contoso SQL");
        u.FillField(T("DataSource.Host"), "contoso-sql.database.windows.net");
        u.FillField(T("DataSource.User"), "sqladmin");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.Saved"));
        u.FillField(T("DataSource.Password"), "Pa55word!");
        u.Click(T("DataSource.Test"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FirewallRuleViewModel, "the firewall question");
        h.Services.Notifications.History.ShouldContain(n => n.Message == Localization.Loc.Instance.Format("Firewall.Blocked", "Contoso SQL", "203.0.113.7"));
        var rule = (FirewallRuleViewModel)h.ViewModel.Factory.ActiveDocument!;
        stub.Overrides.Add(("PUT", "arm.stub.test", new Regex("firewallRules"), _ => StubAnswer.Json(403,
            new JsonObject { ["error"] = new JsonObject { ["code"] = "AuthorizationFailed", ["message"] = "The client may not write firewall rules." } })));
        u.Click(T("Firewall.Add"));
        await Until(() => !rule.IsBusy, "the refused rule");
        rule.Status!.ShouldContain("may not write firewall rules");
        stub.Overrides.Clear();
        u.Click(T("Firewall.Cancel"));
        await Until(() => !editor.IsBusy, "the refused test");
        editor.StatusIsError.ShouldBeTrue();

        // MySQL with the linked account's token (Azure's own client id and browser options do not apply): the server
        // did not say which address it saw, so the user types it.
        u.Pick(T("DataSource.Driver"), "MySQL");
        u.FillField(T("DataSource.Name"), "Contoso MySQL");
        u.FillField(T("DataSource.Host"), "contoso-my.mysql.database.azure.com");
        u.FillField(T("DataSource.User"), "ada@contoso.com");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.AzureEntra"));
        u.Find<TextBox>(T("Azure.Client")).ShouldNotBeNull();
        u.Pick(T("Azure.LinkedAccount"), "ada@contoso.com (Stub)");
        u.TryFind<TextBox>(T("Azure.Client")).ShouldBeNull();
        u.TryFind<CheckBox>(T("Azure.Browser")).ShouldBeNull();
        u.Click(T("DataSource.Test"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FirewallRuleViewModel, "the firewall question");
        rule = (FirewallRuleViewModel)h.ViewModel.Factory.ActiveDocument!;
        h.Services.Notifications.History.ShouldContain(n => n.Message == Localization.Loc.Instance.Format("Firewall.Blocked", "Contoso MySQL", "?"));
        (rule.Scope.Account!.Id, rule.Scope.TenantId).ShouldBe((ada.Id, AzureStub.Contoso));
        u.TextOf(T("Firewall.StartIp")).ShouldBeEmpty();
        u.FillField(T("Firewall.StartIp"), "198.51.100.4");
        u.Click(T("Firewall.Add"));
        await Until(() => !editor.IsBusy, "the test after the rule");
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        stub.Under(Prod + "/Microsoft.DBforMySQL/flexibleServers/contoso-my/firewallRules").ShouldHaveSingleItem();
        mysql.Opened[^1].Password.ShouldBe(AzureStub.Token(AzureStub.Contoso, "https://ossrdbms-aad.database.windows.net/.default", "ada@contoso.com"));

        // Saved, the data source keeps its account; back on Azure's own sign-in its options show again.
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.FindByName("Contoso MySQL")!;
        saved.Cloud.AzureAccountId.ShouldBe(ada.Id);
        h.ViewModel.Factory.CloseDockable(editor);
        editor = h.ViewModel.OpenDataSourceEditor(saved);
        editor.AzureAccount.Value.ShouldBe(ada.Id);
        u.Pick(T("Azure.LinkedAccount"), T("Azure.ChainSignIn"));
        u.Find<TextBox>(T("Azure.Client")).ShouldNotBeNull();
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.FindByName("Contoso MySQL")!.Cloud.AzureAccountId.ShouldBeNull();
    }
}
