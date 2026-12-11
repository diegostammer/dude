using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Containers;
using Dude.Testing.Azure;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>The deployment wizard: SQL Server and Azure SQL emulator containers through the Docker engine, and servers in Azure.</summary>
public class DeploymentUiTests
{
    private const string Prefix = "dude-test-m4az-";

    private static string F(string key, params object[] args) => Localization.Loc.Instance.Format(key, args);

    /// <summary>Clicks the container row showing <paramref name="name"/>.</summary>
    private static void Choose(User u, string name)
    {
        var list = u.Find<ListBox>(T("Deploy.Containers"));
        var item = list.Items.Cast<ContainerItem>().First(c => c.Title == name);
        list.ScrollIntoView(item);
        Harness.Pump();
        u.Click(list.ContainerFromItem(item)!.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == name));
    }

    /// <summary>Deploys the target chosen and waits until the server answers through the data source the wizard saved.</summary>
    private static async Task<DataSource> DeployAndConnect(User u, Harness h, DeploymentViewModel deploy, string name)
    {
        u.Click(T("Deploy.Run"));
        await Until(() => !deploy.IsBusy, "the container", 900);
        deploy.StatusIsError.ShouldBeFalse(deploy.Status);
        var source = h.Services.DataSources.FindByName(name).ShouldNotBeNull();
        (source.Host, source.User, source.Folder).ShouldBe(("127.0.0.1", "sa", T("Deploy.Folder")));
        var end = DateTime.UtcNow.AddMinutes(3);
        while (true)
        {
            var result = await h.Services.Connections.TestAsync(source, h.Services.DataSources);
            // Ready once the probe reads the database's options from sys.databases (a server still starting refuses them;
            // the emulator's master has two ids, DB_ID() 5 and 1 in sys.databases).
            if (result.Succeeded && result.Diagnostics.Contains("recovery_model = ", StringComparison.Ordinal))
            {
                return source;
            }

            DateTime.UtcNow.ShouldBeLessThan(end, result.Diagnostics);
            await Task.Delay(2000, TestContext.Current.CancellationToken);
        }
    }

    private static async Task Remove(User u, Harness h, DeploymentViewModel deploy, string name)
    {
        Choose(u, name);
        u.Click(T("Deploy.Remove"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !deploy.IsBusy && deploy.Status == F("Deploy.ContainerRemoved", name), "the removal", 120);
        deploy.Containers.ShouldNotContain(c => c.Title == name);
    }

    /// <summary>
    /// Removes this test's containers and volume and waits until Docker no longer has them: a forced removal of a
    /// container that is still starting can be refused, and a container left behind makes the next run's name taken.
    /// </summary>
    private static async Task RemoveAllAsync(DockerEngine docker, string[] names)
    {
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (true)
        {
            var left = new List<string>();
            foreach (var name in names)
            {
                await docker.RemoveAsync(name, volumes: true).ContinueWith(_ => { }, TaskScheduler.Default);
                if (await docker.InspectAsync(name) is not null)
                {
                    left.Add(name);
                }
            }

            await docker.RemoveVolumeAsync(Prefix + "data").ContinueWith(_ => { }, TaskScheduler.Default);
            if (left.Count == 0)
            {
                return;
            }

            DateTime.UtcNow.ShouldBeLessThan(deadline, "Docker kept " + string.Join(", ", left));
            await Task.Delay(2000, TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    [Feature("PLAT-0001", "CONN-0309")]
    public async Task Sql_server_and_azure_sql_emulator_containers_are_deployed_started_stopped_connected_and_removed()
    {
        using var h = new Harness();
        var docker = h.Services.Docker();
        var names = new[] { "sql", "emulator", "edge" }.Select(n => Prefix + n).ToArray();
        await RemoveAllAsync(docker, names); // left by a run that was killed
        try
        {
            var u = new User(h);
            u.RunCommand("Cmd.Deploy");
            var deploy = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DeploymentViewModel>();

            // What the container needs is checked first.
            u.Pick(T("Deploy.Version"), "2022");
            u.FillField(T("Deploy.ContainerName"), "not a name!");
            u.Click(T("Deploy.Run"));
            deploy.Status.ShouldBe(T("Deploy.BadName"));
            u.FillField(T("Deploy.ContainerName"), names[0]);
            u.FillField(T("Deploy.Port"), "70000");
            u.Click(T("Deploy.Run"));
            deploy.Status.ShouldBe(T("Deploy.BadPort"));
            u.FillField(T("Deploy.Port"), Tunnels.FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture));
            u.FillField(T("Deploy.Memory"), "lots");
            u.Click(T("Deploy.Run"));
            deploy.Status.ShouldBe(T("Deploy.BadMemory"));
            u.FillField(T("Deploy.Memory"), "1536");
            u.FillField(T("Deploy.SaPassword"), "short");
            u.Click(T("Deploy.Run"));
            deploy.Status.ShouldBe(T("Deploy.WeakPassword"));
            u.FillField(T("Deploy.SaPassword"), "Dude-Test-2026!");

            // SQL Server 2022: the container starts and the saved data source reaches it.
            var sql = await DeployAndConnect(u, h, deploy, names[0]);
            deploy.Status.ShouldBe(F("Deploy.Started", names[0], sql.Name));
            h.Screenshot("deploy-container");
            Choose(u, names[0]);
            u.Click(T("Deploy.Stop"));
            await Until(() => !deploy.IsBusy, "the stop", 120);
            deploy.Containers.Single(c => c.Title == names[0]).Running.ShouldBeFalse();
            u.Click(T("Deploy.Start"));
            await Until(() => !deploy.IsBusy, "the start", 120);
            deploy.Status.ShouldBe(F("Deploy.ContainerStarted", names[0]));
            u.Click(T("Deploy.Connect"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Id.ShouldBe(sql.Id);
            h.ViewModel.OpenDeployment();
            Choose(u, names[0]);
            u.Click(T("Deploy.Remove"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
            u.Click(u.Find<Button>("ConfirmNo"));
            deploy.Containers.ShouldContain(c => c.Title == names[0]);
            await Remove(u, h, deploy, names[0]);

            // The Azure SQL Database emulator, its data in a named volume.
            u.Pick(T("Deploy.Target"), T("Deploy.Target.AzureSqlEmulator"));
            u.TryFind<ComboBox>(T("Deploy.Version")).ShouldBeNull();
            u.FillField(T("Deploy.ContainerName"), names[1]);
            u.FillField(T("Deploy.Volume"), Prefix + "data");
            var emulator = await DeployAndConnect(u, h, deploy, names[1]);
            (await docker.ListAsync()).Single(c => c.Name == names[1]).Image.ShouldBe(SqlContainers.AzureSqlDatabaseImage);
            await Remove(u, h, deploy, names[1]);

            // SQL Edge is retired: its documented replacement, SQL Server 2025, is deployed.
            u.Pick(T("Deploy.Target"), T("Deploy.Target.SqlEdge"));
            u.Find<TextBlock>(T("Deploy.EdgeRetired")).ShouldNotBeNull();
            u.FillField(T("Deploy.ContainerName"), names[2]);
            u.FillField(T("Deploy.Volume"), string.Empty);
            u.FillField(T("Deploy.Port"), Tunnels.FreePort().ToString(System.Globalization.CultureInfo.InvariantCulture));
            var edge = await DeployAndConnect(u, h, deploy, names[2]);
            deploy.Status.ShouldBe(F("Deploy.EdgeStarted", names[2], edge.Name));
            (await docker.ListAsync()).Single(c => c.Name == names[2]).Image.ShouldBe(SqlContainers.SqlEdgeReplacementImage);

            // The engine's refusals are shown (the name is taken).
            u.Click(T("Deploy.Run"));
            await Until(() => !deploy.IsBusy, "the refusal");
            deploy.StatusIsError.ShouldBeTrue();

            // A container DUDE did not save a data source for is connected through a new one (the password is asked).
            h.Services.DataSources.Remove(edge.Id);
            u.Click(T("Deploy.RefreshContainers"));
            await Until(() => !deploy.IsBusy, "the list");
            Choose(u, names[2]);
            u.Click(T("Deploy.Connect"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.PasswordSource.ShouldBe(PasswordSource.Prompt);
            h.ViewModel.OpenDeployment();
            await Remove(u, h, deploy, names[2]);
        }
        finally
        {
            await RemoveAllAsync(docker, names);
        }
    }

    [AvaloniaFact]
    [Feature("PLAT-0001", "PLAT-0002", "CONN-0299")]
    public async Task Azure_sql_databases_virtual_machines_and_arc_data_services_are_deployed_through_resource_manager()
    {
        using var stub = new AzureStub();
        using var h = new Harness(s => s.UseStub(stub));
        var u = new User(h);
        u.RunCommand("Cmd.Deploy");
        var deploy = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DeploymentViewModel>();
        u.Pick(T("Deploy.Target"), T("Deploy.Target.AzureSqlDatabase"));

        // Without an account nothing can be listed.
        u.Click(T("Deploy.LoadSubscriptions"));
        await Until(() => !deploy.IsBusy, "the refusal");
        deploy.Status.ShouldBe(T("Azure.NoAccount"));
        await h.Services.LinkAsync();
        h.ViewModel.Factory.CloseDockable(deploy);
        u.RunCommand("Cmd.Deploy");
        deploy = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DeploymentViewModel>();

        // Azure SQL Database: subscription, region, resource group, server and database.
        u.Pick(T("Deploy.Target"), T("Deploy.Target.AzureSqlDatabase"));
        u.Click(T("Deploy.Run"));
        deploy.Status.ShouldBe(T("Deploy.Incomplete"));
        u.Click(T("Deploy.LoadSubscriptions"));
        await Until(() => !deploy.IsBusy && deploy.Locations.Count > 0, "the subscriptions");
        u.Click(T("Deploy.LoadSubscriptions")); // again: the same lists
        await Until(() => !deploy.IsBusy && deploy.Locations.Count > 0, "the subscriptions");
        u.Pick(T("Deploy.Subscription"), "Production (sub-prod)");
        await Until(() => !deploy.IsBusy, "the regions");
        u.Pick(T("Deploy.Location"), "East US");
        u.FillField(T("Deploy.ResourceGroup"), "rg-data");
        u.Press(Avalonia.Input.PhysicalKey.Escape); // closes the suggestions
        u.FillField(T("Deploy.ResourceName"), "dude-sales");
        u.FillField(T("Deploy.AdminLogin"), "salesadmin");
        u.FillField(T("Deploy.AdminPassword"), "weak");
        u.FillField(T("Deploy.DatabaseName"), "sales");
        u.Pick(T("Deploy.Sku"), "S0");
        u.Check(T("Deploy.AllowAzure"), false);
        u.FillField(T("Deploy.ClientIp"), "203.0.113.7");
        u.Click(T("Deploy.Run"));
        deploy.Status.ShouldBe(T("Deploy.WeakPassword"));
        u.FillField(T("Deploy.AdminPassword"), "Sales-Admin-2026!");
        h.Screenshot("deploy-azure-sql");
        u.Click(T("Deploy.Run"));
        await Until(() => !deploy.IsBusy, "the deployment");
        deploy.StatusIsError.ShouldBeFalse(deploy.Status);
        var server = h.Services.DataSources.FindByName("dude-sales").ShouldNotBeNull();
        (server.Host, server.Database, server.User, server.Folder, server.Tls.Mode).ShouldBe(("dude-sales.database.windows.net", "sales", "salesadmin", "Azure/Production", Dude.Sdk.Connections.TlsMode.Require));
        h.Services.Secrets.Get(server.SecretKey).ShouldBe("Sales-Admin-2026!");
        var request = stub.Requests.Last(r => r.Method == "PUT" && r.Path.Contains("/deployments/dude-dude-sales", StringComparison.Ordinal)).Body;
        request.ShouldContain("\"S0\"");
        request.ShouldContain("203.0.113.7");

        // SQL Server on a virtual machine.
        u.Pick(T("Deploy.Target"), T("Deploy.Target.AzureSqlVm"));
        u.FillField(T("Deploy.ResourceName"), "dudevm");
        u.FillField(T("Deploy.VmAdminUser"), "ada");
        u.FillField(T("Deploy.VmAdminPassword"), "weak");
        u.FillField(T("Deploy.VmSize"), "Standard_D4s_v5");
        u.FillField(T("Deploy.ClientIp"), string.Empty);
        u.Click(T("Deploy.Run"));
        deploy.Status.ShouldBe(T("Deploy.WeakPassword"));
        u.FillField(T("Deploy.VmAdminPassword"), "Vm-Admin-2026!");
        u.Click(T("Deploy.Run"));
        await Until(() => !deploy.IsBusy, "the virtual machine");
        deploy.StatusIsError.ShouldBeFalse(deploy.Status);
        h.Services.DataSources.FindByName("dudevm")!.ShouldSatisfyAllConditions(
            d => d.Host.ShouldBe("dudevm.eastus.cloudapp.azure.com"), d => d.Database.ShouldBeNull(), d => d.Tls.Mode.ShouldBe(Dude.Sdk.Connections.TlsMode.Prefer));

        // Arc-enabled SQL Managed Instance and PostgreSQL, on a custom location.
        foreach (var (target, name) in new[] { ("ArcSql", "arc-new-sql"), ("ArcPostgreSql", "arc-new-pg") })
        {
            u.Pick(T("Deploy.Target"), T("Deploy.Target." + target));
            u.FillField(T("Deploy.ResourceName"), name);
            u.FillField(T("Deploy.CustomLocation"), string.Empty);
            u.Click(T("Deploy.Run"));
            deploy.Status.ShouldBe(T("Deploy.Incomplete"));
            u.FillField(T("Deploy.CustomLocation"), "/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.ExtendedLocation/customLocations/onprem");
            u.Click(T("Deploy.Run"));
            await Until(() => !deploy.IsBusy, "the Arc instance");
            deploy.Status.ShouldBe(F("Deploy.ArcCreated", name));
        }

        stub.Under("/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.AzureArcData/postgresInstances/arc-new-pg").ShouldNotBeEmpty();

        // Azure's refusals are shown.
        stub.Overrides.Add(("PUT", "arm.stub.test", new System.Text.RegularExpressions.Regex("arc-refused"), _ => StubAnswer.Json(409,
            new System.Text.Json.Nodes.JsonObject { ["error"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "Conflict", ["message"] = "The custom location is not ready." } })));
        u.FillField(T("Deploy.ResourceName"), "arc-refused");
        u.Click(T("Deploy.Run"));
        await Until(() => !deploy.IsBusy, "the refusal");
        deploy.Status!.ShouldContain("The custom location is not ready.");
    }

    /// <summary>A Docker engine without the image: it pulls it (reporting progress), then runs the container.</summary>
    private sealed class EngineWithoutImage : HttpMessageHandler
    {
        private readonly List<string> _created = [];

        public List<string> Requests { get; } = [];

        public TaskCompletionSource Pulling { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            Requests.Add($"{request.Method} {path}");
            if (path.StartsWith("/images/create", StringComparison.Ordinal))
            {
                await Pulling.Task.WaitAsync(cancellationToken);
                return Answer(System.Net.HttpStatusCode.OK, "{\"status\":\"Pulling fs layer\"}\n{\"status\":\"Download complete\"}\n");
            }

            if (path.StartsWith("/containers/create", StringComparison.Ordinal))
            {
                _created.Add(Uri.UnescapeDataString(path[(path.IndexOf("name=", StringComparison.Ordinal) + 5)..]));
                return Answer(System.Net.HttpStatusCode.Created, "{\"Id\":\"c1\"}");
            }

            if (path.StartsWith("/containers/json", StringComparison.Ordinal))
            {
                var list = new System.Text.Json.Nodes.JsonArray([.. _created.Select(n => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                {
                    ["Names"] = new System.Text.Json.Nodes.JsonArray("/" + n),
                    ["Image"] = "mcr.microsoft.com/mssql/server:2019-latest",
                    ["State"] = "running",
                    ["Ports"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["PrivatePort"] = 1433, ["PublicPort"] = 14999 }),
                    ["Labels"] = new System.Text.Json.Nodes.JsonObject { [DockerEngine.KindLabel] = "sql-server" },
                })]);
                return Answer(System.Net.HttpStatusCode.OK, list.ToJsonString());
            }

            return path.StartsWith("/images/", StringComparison.Ordinal)
                ? Answer(System.Net.HttpStatusCode.NotFound, "{\"message\":\"No such image\"}")
                : Answer(System.Net.HttpStatusCode.NoContent, string.Empty);
        }

        private static HttpResponseMessage Answer(System.Net.HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };
    }

    [AvaloniaFact]
    [Feature("PLAT-0001", "CONN-0309")]
    public async Task A_missing_image_is_downloaded_first_and_a_container_connects_through_the_data_source_on_its_port()
    {
        var engine = new EngineWithoutImage();
        using var h = new Harness(s => s.Docker = () => new DockerEngine(engine));
        var u = new User(h);
        h.Services.DataSources.Save(new DataSource { Name = "Elsewhere", DriverId = "sqlserver", Host = "db.example", Port = 14999 });
        h.Services.DataSources.Save(new DataSource { Name = "Local pg", DriverId = "postgresql", Host = "127.0.0.1", Port = 14999 });
        h.Services.DataSources.Save(new DataSource { Name = "Other port", DriverId = "sqlserver", Host = "127.0.0.1", Port = 14000 });
        u.RunCommand("Cmd.Deploy");
        var deploy = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DeploymentViewModel>();
        u.Pick(T("Deploy.Version"), "2019");
        u.FillField(T("Deploy.ContainerName"), Prefix + "pulled");
        u.FillField(T("Deploy.Port"), "14999");
        u.FillField(T("Deploy.SaPassword"), "Dude-Test-2026!");
        var statuses = new List<string>();
        deploy.PropertyChanged += (_, e) => statuses.Add(e.PropertyName == nameof(DeploymentViewModel.Status) ? deploy.Status ?? string.Empty : string.Empty);
        u.Click(T("Deploy.Run"));
        await Until(() => engine.Requests.Any(r => r.StartsWith("POST /images/create?fromImage=mcr.microsoft.com%2Fmssql%2Fserver&tag=2019-latest", StringComparison.Ordinal)), "the download");
        engine.Pulling.SetResult();
        await Until(() => !deploy.IsBusy, "the container");
        deploy.StatusIsError.ShouldBeFalse(deploy.Status);
        statuses.ShouldContain(Localization.Loc.Instance.Format("Deploy.Pulling", "mcr.microsoft.com/mssql/server:2019-latest", "Download complete"));
        engine.Requests.ShouldContain($"POST /containers/{Prefix}pulled/start");

        // The container's data source is the one on its port (not another engine's, host's or port's).
        var mine = h.Services.DataSources.FindByName(Prefix + "pulled")!;
        h.Services.DataSources.Remove(mine.Id);
        var again = h.Services.DataSources.Save(mine with { Id = Guid.NewGuid(), Name = "Mine" });
        Choose(u, Prefix + "pulled");
        u.Click(T("Deploy.Connect"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Id.ShouldBe(again.Id);
    }
}
