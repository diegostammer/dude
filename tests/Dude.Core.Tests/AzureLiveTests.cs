using Dude.Core.CloudServices;
using Dude.Core.Secrets;

namespace Dude.Core.Tests;

/// <summary>
/// The Azure, Fabric and Power BI clients against the real services. They run only when the variables they name are
/// set (DUDE_TEST_AZURE_TENANT, DUDE_TEST_AZURE_CLIENT_ID: an Entra application with device code sign-in allowed,
/// DUDE_TEST_AZURE_SUBSCRIPTION, DUDE_TEST_FABRIC_WORKSPACE) and skip otherwise. The first test signs in once with a
/// device code, written to the test output and standard error; the token stays in an in-memory secret store.
/// </summary>
public sealed class AzureLiveTests
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (AzureAccounts Accounts, LinkedAccount Account)? _signedIn;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Need(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(value), $"Live Azure test: set {variable} to run it.");
        return value!.Trim();
    }

    private static async Task<(AzureAccounts Accounts, LinkedAccount Account, string Tenant)> SignInAsync()
    {
        var tenant = Need("DUDE_TEST_AZURE_TENANT");
        var clientId = Need("DUDE_TEST_AZURE_CLIENT_ID");
        await Gate.WaitAsync(Ct);
        try
        {
            if (_signedIn is not { } done)
            {
                var settings = new AccountSettings { EntraClientId = clientId };
                ISecretStore secrets = new SessionSecretStore();
#pragma warning disable CA2000 // the handler lives as long as the test process
                var handler = new SocketsHttpHandler();
#pragma warning restore CA2000
                var accounts = new AzureAccounts(() => settings, () => { }, () => secrets, new MsalSignIn(() => secrets, handler, _ => false), new GitHubSignIn(handler), handler);
                var account = await accounts.AddMicrosoftAsync(AzureCloud.Public, SignInMethod.DeviceCode, (text, _) =>
                {
                    TestContext.Current.SendDiagnosticMessage(text);
                    Console.Error.WriteLine(text);
                    return Task.CompletedTask;
                }, Ct);
                done = (accounts, account);
                _signedIn = done;
            }

            return (done.Accounts, done.Account, tenant);
        }
        finally
        {
            Gate.Release();
        }
    }

    [Fact]
    [Feature("CONN-0008", "CONN-0299", "CONN-0286", "EXPL-0009")]
    public async Task Live_resource_manager_lists_the_directory_the_subscription_and_its_database_resources()
    {
        var subscription = Need("DUDE_TEST_AZURE_SUBSCRIPTION");
        var (accounts, account, tenant) = await SignInAsync();
        account.Tenants.ShouldContain(t => t.Id == tenant);
        var arm = accounts.Arm(account, tenant);
        (await arm.SubscriptionsAsync(Ct)).ShouldContain(s => s.Id == subscription);
        var problems = new List<string>();
        var resources = await arm.ResourcesAsync(subscription, problems, Ct);
        resources.ShouldAllBe(r => r.Subscription.Equals(subscription, StringComparison.OrdinalIgnoreCase));
        (await arm.LocationsAsync(subscription, Ct)).ShouldNotBeEmpty();
    }

    [Fact]
    [Feature("CONN-0287", "CONN-0311")]
    public async Task Live_fabric_creates_lists_and_deletes_a_sql_database_in_the_workspace()
    {
        var workspace = Need("DUDE_TEST_FABRIC_WORKSPACE");
        var (accounts, account, tenant) = await SignInAsync();
        var fabric = accounts.Fabric(account, tenant).ShouldNotBeNull();
        (await fabric.WorkspacesAsync(Ct)).ShouldContain(w => w.Id == workspace);
        var name = "dude_live_" + Guid.NewGuid().ToString("N")[..8];
        var created = await fabric.CreateSqlDatabaseAsync(workspace, name, "DUDE live test", Ct);
        try
        {
            (await fabric.ItemsAsync(workspace, Ct)).ShouldContain(i => i.Id == created.Id);
        }
        finally
        {
            await fabric.DeleteSqlDatabaseAsync(workspace, created.Id, Ct);
        }

        (await fabric.ItemsAsync(workspace, Ct)).ShouldNotContain(i => i.Id == created.Id);
    }

    [Fact]
    [Feature("CONN-0016")]
    public async Task Live_power_bi_lists_the_workspaces_and_their_datamarts()
    {
        var (accounts, account, tenant) = await SignInAsync();
        var powerBi = accounts.PowerBi(account, tenant).ShouldNotBeNull();
        foreach (var workspace in await powerBi.WorkspacesAsync(Ct))
        {
            (await powerBi.DatamartsAsync(workspace.Id, Ct)).ShouldAllBe(d => d.Kind == FabricItemKind.Datamart);
        }
    }
}
