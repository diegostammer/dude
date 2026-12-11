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

    private static StubAnswer Failure(string message) =>
        StubAnswer.Json(500, new JsonObject { ["error"] = new JsonObject { ["code"] = "InternalError", ["message"] = message } });

    [AvaloniaFact]
    [Feature("CONN-0286", "EXPL-0009", "CONN-0287", "CONN-0311", "CONN-0310", "CONN-0016", "PLAT-0002", "CONN-0299")]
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
            u.AzureRow(row).ShouldNotBeNull();
        }

        u.AzureExpand(T("AzureX.Fabric"));
        u.AzureExpand("Sales");
        u.AzureRow("orders").ShouldNotBeNull();
        u.AzureExpand(T("AzureX.PowerBi"));
        u.AzureExpand("Finance");
        u.AzureRow("Budget").ShouldNotBeNull();
        h.Screenshot("azure-explorer");

        // Kinds of resources, and a search that finds databases in their servers and items in their workspaces.
        u.Pick(T("AzureX.FilterKind"), T("AzureX.Filter.PostgreSql"));
        u.AzureRow("contoso-pg").ShouldNotBeNull();
        u.HasAzureRow("contoso-sql").ShouldBeFalse();
        u.HasAzureRow(T("AzureX.Fabric")).ShouldBeFalse();
        foreach (var filter in new[] { "Sql", "ManagedInstance", "Synapse", "MySql", "Arc", "All" })
        {
            u.Pick(T("AzureX.FilterKind"), T("AzureX.Filter." + filter));
        }

        u.FillField(T("AzureX.Search"), "sales");
        u.AzureRow("sales").ShouldNotBeNull(); // the database, shown in its server
        u.AzureRow("SalesWarehouse").ShouldNotBeNull();
        u.HasAzureRow("contoso-pg").ShouldBeFalse();
        u.FillField(T("AzureX.Search"), "dwpool");
        u.AzureRow("dwpool").ShouldNotBeNull();
        u.FillField(T("AzureX.Search"), string.Empty);

        // PostgreSQL signs in as the account with its token; adding it again finds the same data source.
        u.AzureMenu("contoso-pg", T("AzureX.AddDataSource"));
        var pg = h.Services.DataSources.All.Single(d => d.Host == "contoso-pg.postgres.database.azure.com");
        (pg.DriverId, pg.User, pg.PasswordSource, pg.Folder, pg.Tls.Mode).ShouldBe(("postgresql", "ada@contoso.com", PasswordSource.AzureEntra, "Azure/Production", Dude.Sdk.Connections.TlsMode.Require));
        pg.Cloud.AzureAccountId.ShouldBe(h.Services.Azure.All.Single().Id);
        u.AzureMenu("contoso-pg", T("AzureX.AddDataSource"));
        h.Services.DataSources.All.Count(d => d.Host == pg.Host).ShouldBe(1);
        explorer.Status.ShouldBe(F("AzureX.Added", pg.Name));

        // A datamart and a lakehouse's SQL endpoint are read-only SQL Server data sources signing in with the token.
        u.AzureExpand(T("AzureX.PowerBi"));
        u.AzureExpand("Finance");
        u.AzureMenu("Budget", T("AzureX.AddDataSource"));
        var budget = h.Services.DataSources.All.Single(d => d.Name == "Budget");
        (budget.DriverId, budget.Host, budget.Database, budget.ReadOnly, budget.Folder).ShouldBe(("sqlserver", "abc123.datamart.pbidedicated.windows.net", "budget-db", true, "Power BI/Finance"));
        budget.Properties.ShouldNotContainKey("authentication"); // added on connecting while the token signs in (a SQL login may replace it)
        u.AzureExpand(T("AzureX.Fabric"));
        u.AzureExpand("Sales");
        u.AzureMenu("Lakehouse", T("AzureX.AddDataSource"));
        h.Services.DataSources.All.Single(d => d.Name == "Lakehouse").ShouldSatisfyAllConditions(d => d.ReadOnly.ShouldBeTrue(), d => d.Folder.ShouldBe("Fabric/Sales"));

        // Portals: the resource's page, the item's Fabric page, the Database Hub; a browser that does not open says so.
        u.AzureMenu("contoso-my", T("AzureX.OpenPortal"));
        stub.Browsed.ShouldContain($"{AzureStub.Portal}#@{AzureStub.Contoso}/resource/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.DBforMySQL/flexibleServers/contoso-my/overview");
        u.AzureMenu("orders", T("AzureX.OpenInFabric"));
        stub.Browsed.ShouldContain($"{AzureStub.FabricPortal}groups/ws-sales/sqldatabases/db-orders");
        u.Click(T("AzureX.DatabaseHub"));
        stub.Browsed.ShouldContain($"{AzureStub.FabricPortal}workloads/fdh/databaseHub");
        browserWorks = false;
        u.Click(T("AzureX.DatabaseHub"));
        explorer.Status.ShouldBe(F("AzureX.OpenFailed", $"{AzureStub.FabricPortal}workloads/fdh/databaseHub"));
        browserWorks = true;

        // A Fabric SQL database is created in a workspace (a name is asked first), then deleted (after asking).
        u.AzureMenu("Sales", T("AzureX.NewFabricDatabase"));
        u.AnswerPrompt(" ");
        u.AzureMenu("Sales", T("AzureX.NewFabricDatabase"));
        u.AnswerPrompt("inventory");
        await Until(() => !explorer.IsBusy && explorer.Status == F("AzureX.FabricCreated", "inventory"), "the new database");
        u.AzureExpand(T("AzureX.Fabric"));
        u.AzureExpand("Sales");
        u.AzureMenu("inventory", T("AzureX.DeleteFabricDatabase"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmNo"));
        u.AzureMenu("inventory", T("AzureX.DeleteFabricDatabase"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !explorer.IsBusy && explorer.Status == F("AzureX.Deleted", "inventory"), "the deletion");
        stub.Under("/v1/workspaces/ws-sales/sqlDatabases").ShouldHaveSingleItem();

        // Arc data services show their endpoints and connect through them.
        u.Find<TextBlock>(string.Join(" · ", T("AzureX.Kind.ArcSqlManagedInstance"), "eastus", "Ready", "10.0.0.4:31433")).ShouldNotBeNull();
        u.AzureMenu("arc-sql", T("AzureX.AddDataSource"));
        h.Services.DataSources.FindByName("arc-sql")!.ShouldSatisfyAllConditions(d => d.Host.ShouldBe("10.0.0.4"), d => d.Port.ShouldBe(31433), d => d.DriverId.ShouldBe("sqlserver"));
        u.AzureMenu("arc-pg", T("AzureX.AddDataSource"));
        h.Services.DataSources.FindByName("arc-pg")!.ShouldSatisfyAllConditions(d => d.Host.ShouldBe("10.0.0.5"), d => d.Port.ShouldBe(5432), d => d.DriverId.ShouldBe("postgresql"));

        // An Arc data service is deleted through Resource Manager.
        u.AzureMenu("arc-pg", T("AzureX.DeleteArc"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmNo"));
        u.AzureMenu("arc-pg", T("AzureX.DeleteArc"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !explorer.IsBusy && explorer.Status == F("AzureX.Deleted", "arc-pg"), "the Arc deletion");
        u.HasAzureRow("arc-pg").ShouldBeFalse();
        stub.Resource("/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.AzureArcData/postgresInstances/arc-pg").ShouldBeNull();

        // A change Azure refuses says why.
        stub.Overrides.Add(("DELETE", "arm.stub.test", new Regex("arc-sql"), _ => Failure("The data controller is offline.")));
        u.AzureMenu("arc-sql", T("AzureX.DeleteArc"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !explorer.IsBusy && explorer.StatusIsError, "the refusal");
        explorer.Status!.ShouldContain("The data controller is offline.");

        // Firewall rules, the Managed Instance link and deployment open their own tabs.
        u.AzureMenu("contoso-pg", T("AzureX.AddFirewallRule"));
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
        u.AzureMenu("contoso-mi", T("AzureX.LinkInstance"));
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
        u.AzureRow("fabrikam-sql").ShouldNotBeNull();
        u.HasAzureRow("contoso-sql").ShouldBeFalse();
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
        u.HasAzureRow("fabrikam-sql").ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EXPL-0009", "CONN-0009", "CONN-0298", "CONN-0287")]
    public async Task A_cloud_without_fabric_lists_azure_alone_and_each_account_gets_its_own_data_sources()
    {
        using var stub = new AzureStub();
        stub.Put("/v1.0/myorg/groups/grp-2", new JsonObject { ["id"] = "grp-2", ["name"] = "Empty" });
        stub.Put("/v1/workspaces/ws-sales/sqlDatabases/db-new", new JsonObject { ["id"] = "db-new", ["type"] = "SQLDatabase", ["displayName"] = "provisioning", ["workspaceId"] = "ws-sales" });
        using var h = new Harness(s =>
        {
            s.UseStub(stub);
            s.Settings.Current.Connectivity.Accounts.Clouds.Add(AzureUi.StubCloud with { Name = "Sovereign", Fabric = string.Empty, PowerBi = string.Empty, FabricPortal = string.Empty });
        });
        var u = new User(h);
        var ada = await h.Services.LinkAsync();
        h.Services.DataSources.Save(new DataSource { Name = "pg by hand", DriverId = "postgresql", Host = "contoso-pg.postgres.database.azure.com", Database = "postgres", User = "admin" }); // no account: not reused
        stub.NextUser = ("bob@contoso.com", "bbbbbbbb-0000-0000-0000-000000000002", AzureStub.Contoso);
        var bob = await h.Services.Azure.AddMicrosoftAsync("Sovereign", SignInMethod.DeviceCode, (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken);
        h.Services.Azure.SetActive(bob);

        // The account Azure dialogs start with is the active one; its cloud has no Fabric, Power BI or Fabric portal.
        u.RunCommand("Cmd.AzureExplorer");
        var explorer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AzureExplorerViewModel>();
        explorer.Scope.Account!.Id.ShouldBe(bob.Id);
        u.Click(T("AzureX.Load"));
        await Until(() => !explorer.IsBusy, "the resources");
        u.AzureRow("contoso-pg").ShouldNotBeNull();
        u.HasAzureRow(T("AzureX.Fabric")).ShouldBeFalse();
        u.HasAzureRow(T("AzureX.PowerBi")).ShouldBeFalse();
        u.Click(T("AzureX.DatabaseHub"));
        (explorer.Status, explorer.StatusIsError).ShouldBe((T("AzureX.NoPortal"), true));
        u.AzureMenu("contoso-pg", T("AzureX.AddDataSource"));

        // The other account: Fabric lists an item still without an endpoint, Power BI only workspaces with datamarts;
        // the same server becomes another data source, signing in as that account.
        u.Pick(T("Azure.Account"), ada.ToString());
        u.Click(T("AzureX.Load"));
        await Until(() => !explorer.IsBusy, "the resources");
        u.AzureExpand(T("AzureX.Fabric"));
        u.AzureExpand("Sales");
        u.AzureRow("provisioning").ShouldNotBeNull();
        u.Find<TextBlock>(T("AzureX.Item.SqlDatabase")).ShouldNotBeNull(); // the kind, and no host
        u.AzureExpand(T("AzureX.PowerBi"));
        u.HasAzureRow("Finance").ShouldBeTrue();
        u.HasAzureRow("Empty").ShouldBeFalse();
        u.AzureMenu("contoso-pg", T("AzureX.AddDataSource"));
        h.Services.DataSources.All.Where(d => d.Host == "contoso-pg.postgres.database.azure.com").Select(d => (d.User, d.Cloud.AzureAccountId))
            .ShouldBe([("admin", null), ("bob@contoso.com", bob.Id), ("ada@contoso.com", ada.Id)], ignoreOrder: true);

        // A Fabric SQL database is a writable data source (unlike a datamart or a SQL endpoint).
        u.AzureMenu("orders", T("AzureX.AddDataSource"));
        h.Services.DataSources.All.Single(d => d.Name == "orders").ShouldSatisfyAllConditions(d => d.ReadOnly.ShouldBeFalse(), d => d.Folder.ShouldBe("Fabric/Sales"));
    }

    [AvaloniaFact]
    [Feature("CONN-0010", "CONN-0297", "CONN-0286", "CONN-0008")]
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
        u.AzureExpand("contoso-sql");

        // Connecting opens a console signed in with the account's token for the database server.
        u.AzureMenu("sales", T("AzureX.Connect"));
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
        u.AzureMenu("notes", T("AzureX.Connect"));
        var test = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.TypeInto(u.Find<Control>(T("Console.Editor")), "select 2");
        u.Click(u.Find<Button>(T("Console.RunScript")));
        await Until(() => h.ViewModel.Factory.ActiveDocument is FirewallRuleViewModel, "the firewall question");
        h.ViewModel.Factory.CloseDockable(h.ViewModel.Factory.ActiveDocument!);
        await Until(() => !test.IsRunning, "the abandoned run");
    }
}
