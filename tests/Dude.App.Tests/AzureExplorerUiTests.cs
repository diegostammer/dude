using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.CloudServices;
using Dude.Core.Connections;
using Dude.Testing.Azure;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>The Azure explorer: subscriptions' database resources, Fabric and Power BI items, connecting with the account, portals and changes.</summary>
public class AzureExplorerUiTests
{
    private const string SqlRules = "/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.Sql/servers/contoso-sql/firewallRules";

    private static string F(string key, params object[] args) => Localization.Loc.Instance.Format(key, args);

    /// <summary>The Azure explorer's row showing <paramref name="label"/> (not the database explorer's).</summary>
    private static TextBlock? Find(User u, string label)
    {
        var tree = u.Find<TreeView>(T("AzureX.Tree"));
        return tree.GetVisualDescendants().OfType<TreeViewItem>()
            .Select(i => i.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == label && t.IsEffectivelyVisible && t.FindAncestorOfType<TreeViewItem>() == i))
            .FirstOrDefault(t => t is not null);
    }

    private static bool Has(User u, string label) => Find(u, label) is not null;

    /// <summary>The row, scrolled into view as a user scrolls to it.</summary>
    private static Control Row(User u, string label)
    {
        var row = Find(u, label) ?? throw new InvalidOperationException($"The Azure explorer shows no row \"{label}\".");
        row.BringIntoView();
        Harness.Pump();
        return row;
    }

    /// <summary>Right-clicks the row and chooses the item of its menu.</summary>
    private static void Menu(User u, string label, string item)
    {
        u.CloseMenus();
        u.ChooseFromMenu(Row(u, label), item);
    }

    /// <summary>Selects the row and opens it with the right arrow key.</summary>
    private static void Expand(User u, string label)
    {
        u.Click(Row(u, label));
        u.Press(Avalonia.Input.PhysicalKey.ArrowRight);
    }

    private static StubAnswer Failure(string message) =>
        StubAnswer.Json(500, new JsonObject { ["error"] = new JsonObject { ["code"] = "InternalError", ["message"] = message } });

    [AvaloniaFact]
    [Feature("CONN-0009", "CONN-0299", "EXPL-0009", "CONN-0016", "CONN-0309", "PLAT-0001")]
    public async Task The_azure_explorer_lists_resources_fabric_and_power_bi_items_and_adds_them_as_data_sources()
    {
        using var stub = new AzureStub();
        var browserWorks = true;
        using var h = new Harness(s =>
        {
            s.UseStub(stub);
            s.Launch = url => browserWorks && stub.Browse(url);
        });
        var u = new User(h);

        // Without a linked account the explorer says where to link one.
        u.RunCommand("Cmd.AzureExplorer");
        var explorer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureExplorerViewModel>();
        u.Find<TextBlock>(T("Azure.NoAccount")).ShouldNotBeNull();
        u.Click(T("AzureX.Load"));
        explorer.Status.ShouldBe(T("Azure.NoAccount"));
        u.Click(T("AzureX.DatabaseHub"));
        explorer.StatusIsError.ShouldBeTrue();
        u.Click(T("AzureX.ManageAccounts"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AccountsViewModel>();
        await h.Services.LinkAsync();
        h.ViewModel.Factory.CloseDockable(explorer);
        u.RunCommand("Cmd.AzureExplorer");
        explorer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureExplorerViewModel>();

        // The resources of the directory chosen, Fabric's SQL items and Power BI's datamarts.
        u.Click(T("AzureX.Load"));
        await Until(() => !explorer.IsBusy, "the resources");
        explorer.StatusIsError.ShouldBeFalse(explorer.Status);
        foreach (var row in new[] { "Production", "contoso-sql", "contoso-mi", "contoso-syn", "contoso-pg", "contoso-my", "arc-sql", "arc-pg", T("AzureX.Fabric"), T("AzureX.PowerBi") })
        {
            Row(u, row).ShouldNotBeNull();
        }

        Expand(u, T("AzureX.Fabric"));
        Expand(u, "Sales");
        Row(u, "orders").ShouldNotBeNull();
        Expand(u, T("AzureX.PowerBi"));
        Expand(u, "Finance");
        Row(u, "Budget").ShouldNotBeNull();
        h.Screenshot("azure-explorer");

        // Kinds of resources, and a search that finds databases in their servers and items in their workspaces.
        u.Pick(T("AzureX.FilterKind"), T("AzureX.Filter.PostgreSql"));
        Row(u, "contoso-pg").ShouldNotBeNull();
        Has(u, "contoso-sql").ShouldBeFalse();
        Has(u, T("AzureX.Fabric")).ShouldBeFalse();
        foreach (var filter in new[] { "Sql", "ManagedInstance", "Synapse", "MySql", "Arc", "All" })
        {
            u.Pick(T("AzureX.FilterKind"), T("AzureX.Filter." + filter));
        }

        u.FillField(T("AzureX.Search"), "sales");
        Row(u, "sales").ShouldNotBeNull(); // the database, shown in its server
        Row(u, "SalesWarehouse").ShouldNotBeNull();
        Has(u, "contoso-pg").ShouldBeFalse();
        u.FillField(T("AzureX.Search"), "dwpool");
        Row(u, "dwpool").ShouldNotBeNull();
        u.FillField(T("AzureX.Search"), string.Empty);

        // PostgreSQL signs in as the account with its token; adding it again finds the same data source.
        Menu(u, "contoso-pg", T("AzureX.AddDataSource"));
        var pg = h.Services.DataSources.All.Single(d => d.Host == "contoso-pg.postgres.database.azure.com");
        (pg.DriverId, pg.User, pg.PasswordSource, pg.Folder, pg.Tls.Mode).ShouldBe(("postgresql", "ada@contoso.com", PasswordSource.AzureEntra, "Azure/Production", Dude.Sdk.Connections.TlsMode.Require));
        pg.Cloud.AzureAccountId.ShouldBe(h.Services.Azure.All.Single().Id);
        Menu(u, "contoso-pg", T("AzureX.AddDataSource"));
        h.Services.DataSources.All.Count(d => d.Host == pg.Host).ShouldBe(1);
        explorer.Status.ShouldBe(F("AzureX.Added", pg.Name));

        // A datamart and a lakehouse's SQL endpoint are read-only SQL Server data sources signing in with the token.
        Expand(u, T("AzureX.PowerBi"));
        Expand(u, "Finance");
        Menu(u, "Budget", T("AzureX.AddDataSource"));
        var budget = h.Services.DataSources.All.Single(d => d.Name == "Budget");
        (budget.DriverId, budget.Host, budget.Database, budget.ReadOnly, budget.Folder).ShouldBe(("sqlserver", "abc123.datamart.pbidedicated.windows.net", "budget-db", true, "Power BI/Finance"));
        budget.Properties["authentication"].ShouldBe("entra-token");
        Expand(u, T("AzureX.Fabric"));
        Expand(u, "Sales");
        Menu(u, "Lakehouse", T("AzureX.AddDataSource"));
        h.Services.DataSources.All.Single(d => d.Name == "Lakehouse").ShouldSatisfyAllConditions(d => d.ReadOnly.ShouldBeTrue(), d => d.Folder.ShouldBe("Fabric/Sales"));

        // Portals: the resource's page, the item's Fabric page, the Database Hub; a browser that does not open says so.
        Menu(u, "contoso-my", T("AzureX.OpenPortal"));
        stub.Browsed.ShouldContain($"{AzureStub.Portal}#@{AzureStub.Contoso}/resource/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.DBforMySQL/flexibleServers/contoso-my/overview");
        Menu(u, "orders", T("AzureX.OpenInFabric"));
        stub.Browsed.ShouldContain($"{AzureStub.FabricPortal}groups/ws-sales/sqldatabases/db-orders");
        u.Click(T("AzureX.DatabaseHub"));
        stub.Browsed.ShouldContain($"{AzureStub.FabricPortal}workloads/fdh/databaseHub");
        browserWorks = false;
        u.Click(T("AzureX.DatabaseHub"));
        explorer.Status.ShouldBe(F("AzureX.OpenFailed", $"{AzureStub.FabricPortal}workloads/fdh/databaseHub"));
        browserWorks = true;

        // A Fabric SQL database is created in a workspace (a name is asked first), then deleted (after asking).
        Menu(u, "Sales", T("AzureX.NewFabricDatabase"));
        u.AnswerPrompt(" ");
        Menu(u, "Sales", T("AzureX.NewFabricDatabase"));
        u.AnswerPrompt("inventory");
        await Until(() => !explorer.IsBusy && explorer.Status == F("AzureX.FabricCreated", "inventory"), "the new database");
        Expand(u, T("AzureX.Fabric"));
        Expand(u, "Sales");
        Menu(u, "inventory", T("AzureX.DeleteFabricDatabase"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmNo"));
        Menu(u, "inventory", T("AzureX.DeleteFabricDatabase"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !explorer.IsBusy && explorer.Status == F("AzureX.Deleted", "inventory"), "the deletion");
        stub.Under("/v1/workspaces/ws-sales/sqlDatabases").ShouldHaveSingleItem();

        // An Arc data service is deleted through Resource Manager.
        Menu(u, "arc-pg", T("AzureX.DeleteArc"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmNo"));
        Menu(u, "arc-pg", T("AzureX.DeleteArc"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !explorer.IsBusy && explorer.Status == F("AzureX.Deleted", "arc-pg"), "the Arc deletion");
        Has(u, "arc-pg").ShouldBeFalse();
        stub.Resource("/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.AzureArcData/postgresInstances/arc-pg").ShouldBeNull();

        // A change Azure refuses says why.
        stub.Overrides.Add(("DELETE", "arm.stub.test", new Regex("arc-sql"), _ => Failure("The data controller is offline.")));
        Menu(u, "arc-sql", T("AzureX.DeleteArc"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !explorer.IsBusy && explorer.StatusIsError, "the refusal");
        explorer.Status!.ShouldContain("The data controller is offline.");

        // Firewall rules, the Managed Instance link and deployment open their own tabs.
        Menu(u, "contoso-pg", T("AzureX.AddFirewallRule"));
        var rule = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FirewallRuleViewModel>();
        rule.Host.ShouldBe("contoso-pg.postgres.database.azure.com");
        u.TryFind<TextBlock>(T("Firewall.Retries")).ShouldBeNull();
        u.FillField(T("Firewall.StartIp"), "10.0.0.9");
        u.FillField(T("Firewall.EndIp"), "10.0.0.1");
        u.Click(T("Firewall.Add"));
        rule.Status.ShouldBe(T("Firewall.BadRange"));
        u.FillField(T("Firewall.EndIp"), "10.0.0.20");
        u.FillField(T("Firewall.Description"), "Office network");
        u.Find<TextBlock>("Office-network").ShouldNotBeNull(); // the rule's name
        u.Click(T("Firewall.Add"));
        await Until(() => !rule.IsBusy, "the rule");
        rule.Status.ShouldBe(F("Firewall.Added", "Office-network", "contoso-pg"));
        stub.Resource("/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.DBforPostgreSQL/flexibleServers/contoso-pg/firewallRules/Office-network")!
            ["properties"]!["endIpAddress"]!.GetValue<string>().ShouldBe("10.0.0.20");
        u.Click(T("Firewall.Cancel"));
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(rule);

        h.ViewModel.OpenAzureExplorer();
        Menu(u, "contoso-mi", T("AzureX.LinkInstance"));
        var link = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ManagedInstanceLinkViewModel>();
        link.Instance!.Name.ShouldBe("contoso-mi");
        h.ViewModel.OpenAzureExplorer();
        u.Click(T("AzureX.Deploy"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DeploymentViewModel>();
        h.ViewModel.OpenAzureExplorer();

        // Another directory has other subscriptions; Fabric and Power BI may fail on their own.
        stub.Overrides.Add(("GET", "fabric.stub.test", new Regex("^/v1/workspaces$"), _ => Failure("Fabric is not enabled for this tenant.")));
        u.Pick(T("Azure.Directory"), "Fabrikam (fabrikam.onmicrosoft.com)");
        u.Click(T("AzureX.Load"));
        await Until(() => !explorer.IsBusy, "the other directory");
        Row(u, "fabrikam-sql").ShouldNotBeNull();
        Has(u, "contoso-sql").ShouldBeFalse();
        explorer.StatusIsError.ShouldBeTrue();
        explorer.Status!.ShouldContain("Fabric is not enabled for this tenant.");
        stub.Overrides.Add(("GET", "powerbi.stub.test", new Regex("groups"), _ => Failure("Power BI is down.")));
        u.Click(T("AzureX.Load"));
        await Until(() => !explorer.IsBusy, "the failing Power BI");
        explorer.Status!.ShouldContain("Power BI is down.");
        stub.Overrides.Add(("GET", "arm.stub.test", new Regex("^/subscriptions$"), _ => Failure("Resource Manager is down.")));
        u.Click(T("AzureX.Load"));
        await Until(() => !explorer.IsBusy, "the failing load");
        explorer.Status!.ShouldContain("Resource Manager is down.");
        Has(u, "fabrikam-sql").ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("CONN-0310", "CONN-0009", "CONN-0297", "CONN-0010")]
    public async Task A_server_firewall_that_turns_a_connection_away_is_answered_with_a_rule_and_the_connection_goes_on()
    {
        using var stub = new AzureStub();
        var driver = new AzureServerDriver("sqlserver", () => stub.Under(SqlRules).Count == 0);
        using var h = new Harness(s =>
        {
            s.UseStub(stub);
            s.Drivers.Register(driver);
        });
        var u = new User(h);
        await h.Services.LinkAsync();
        u.RunCommand("Cmd.AzureExplorer");
        var explorer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureExplorerViewModel>();
        u.Click(T("AzureX.Load"));
        await Until(() => !explorer.IsBusy, "the resources");
        Expand(u, "contoso-sql");

        // Connecting opens a console signed in with the account's token for the database server.
        Menu(u, "sales", T("AzureX.Connect"));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Source.Database.ShouldBe("sales");

        // The firewall refuses: a tab asks for a rule, with the address the server saw; giving up fails the run.
        u.TypeInto(u.Find<Control>(T("Console.Editor")), "select 1");
        u.Click(u.Find<Button>(T("Console.RunScript")));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FirewallRuleViewModel, "the firewall question");
        var rule = (FirewallRuleViewModel)h.ViewModel.Factory.ActiveDocument!;
        u.Find<TextBlock>(T("Firewall.Retries")).ShouldNotBeNull();
        u.TextOf(T("Firewall.StartIp")).ShouldBe("203.0.113.7");
        h.Screenshot("azure-firewall");
        u.Click(T("Firewall.Cancel"));
        await Until(() => !console.IsRunning, "the refused run");
        console.Output.ShouldContain(o => o.Contains("203.0.113.7", StringComparison.Ordinal));

        // This time the rule is added and the connection is tried again.
        h.ViewModel.Factory.Show(console);
        u.Click(u.Find<Button>(T("Console.RunScript")));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FirewallRuleViewModel, "the firewall question");
        rule = (FirewallRuleViewModel)h.ViewModel.Factory.ActiveDocument!;
        u.Click(T("Firewall.Add"));
        await Until(() => !console.IsRunning && driver.Opened.Count >= 3, "the connection after the rule");
        stub.Under(SqlRules).ShouldHaveSingleItem().Item["properties"]!["startIpAddress"]!.GetValue<string>().ShouldBe("203.0.113.7");
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(rule);
        var opened = driver.Opened[^1];
        (opened.Host, opened.Database).ShouldBe(("contoso-sql.database.windows.net", "sales"));
        opened.Password.ShouldBe(AzureStub.Token(AzureStub.Contoso, "https://database.windows.net/.default", "ada@contoso.com"));

        // Closing the tab of the question also gives up.
        stub.Remove(stub.Under(SqlRules)[0].Path);
        h.ViewModel.OpenAzureExplorer();
        Menu(u, "notes", T("AzureX.Connect"));
        var test = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.TypeInto(u.Find<Control>(T("Console.Editor")), "select 2");
        u.Click(u.Find<Button>(T("Console.RunScript")));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FirewallRuleViewModel, "the firewall question");
        h.ViewModel.Factory.CloseDockable(h.ViewModel.Factory.ActiveDocument!);
        await Until(() => !test.IsRunning, "the abandoned run");
    }
}
