using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dude.Core.CloudServices;
using Dude.Core.Secrets;
using Dude.Testing.Azure;

namespace Dude.Core.Tests;

/// <summary>A cloud whose every endpoint is the local stub, and DUDE's linked accounts signing in to it with MSAL.</summary>
internal sealed class AzureWorld : IDisposable
{
    public static readonly AzureCloud StubCloud = new()
    {
        Name = "Stub",
        Authority = AzureStub.Authority,
        ResourceManager = AzureStub.ArmUrl,
        Graph = AzureStub.Graph,
        Fabric = AzureStub.FabricUrl,
        PowerBi = AzureStub.PowerBiUrl,
        Portal = AzureStub.Portal,
        FabricPortal = AzureStub.FabricPortal,
        SqlSuffix = "database.windows.net",
        OpenSourceSuffix = "database.azure.com",
    };

    public AzureWorld(bool browserWorks = true)
    {
        Accounts = new AzureAccounts(() => Settings, () => Saves++, () => Secrets, Entra = new MsalSignIn(() => Secrets, Stub.Router, url => Browser(url, browserWorks)),
            new GitHubSignIn(Stub.Router) { Delay = (_, _) => Task.CompletedTask }, Stub.Router)
        { Delay = (_, _) => Task.CompletedTask };
    }

    public AzureStub Stub { get; } = new();

    public AccountSettings Settings { get; } = new() { EntraClientId = AzureStub.ClientId, GitHubClientId = "gh-client", Clouds = [StubCloud] };

    public ISecretStore Secrets { get; } = new SessionSecretStore();

    public MsalSignIn Entra { get; }

    public AzureAccounts Accounts { get; }

    public List<string> Launched { get; } = [];

    public List<string> Codes { get; } = [];

    public int Saves { get; private set; }

    public Task Show(string text, CancellationToken _)
    {
        Codes.Add(text);
        return Task.CompletedTask;
    }

    /// <summary>The system browser: follows the authority's redirect back to DUDE's local address.</summary>
    private bool Browser(string url, bool works)
    {
        Launched.Add(url);
        if (works)
        {
            _ = Task.Run(async () =>
            {
                using var http = new HttpClient(Stub.Router);
                using var answer = await http.GetAsync(url);
                using var local = new HttpClient();
                using var back = await local.GetAsync(answer.Headers.Location);
            });
        }

        return works;
    }

    public void Dispose() => Stub.Dispose();
}

/// <summary>Linked Microsoft and GitHub accounts: sign-in, tenants, tokens, refresh, removal and registered clouds.</summary>
public class AzureAccountsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("CONN-0008", "CONN-0298", "CONN-0299")]
    public async Task Microsoft_accounts_sign_in_list_their_tenants_and_get_tokens_per_tenant()
    {
        using var world = new AzureWorld();
        var accounts = world.Accounts;

        // Accounts of other kinds and clouds are not confused with the one signing in.
        world.Settings.Accounts.Add(new LinkedAccount { Kind = AccountKind.GitHub, UserName = "ada@contoso.com" });
        world.Settings.Accounts.Add(new LinkedAccount { Cloud = AzureCloud.Public, UserName = "ada@contoso.com", HomeAccountId = "aaaaaaaa-0000-0000-0000-000000000001." + AzureStub.Contoso });

        // Device code: the code is shown, the account and its directories are linked; the token cache is in the secret store.
        var ada = await accounts.AddMicrosoftAsync("Stub", SignInMethod.DeviceCode, world.Show, Ct);
        world.Codes.Single().ShouldContain("STUB-CODE");
        ada.ShouldSatisfyAllConditions(
            a => a.UserName.ShouldBe("ada@contoso.com"),
            a => a.HomeTenantId.ShouldBe(AzureStub.Contoso),
            a => a.Tenants.Select(t => t.Name).ShouldBe(["Contoso", "Fabrikam"]),
            a => a.Cloud.ShouldBe("Stub"));
        world.Settings.ActiveMicrosoftAccount = ada.Id;
        world.Secrets.Get(MsalSignIn.CacheKey(AzureWorld.StubCloud)).ShouldNotBeNullOrEmpty();
        world.Secrets.Keys.ShouldNotContain(k => world.Secrets.Get(k)!.Contains("at|", StringComparison.Ordinal) && !k.StartsWith("entra-token-cache", StringComparison.Ordinal));

        // Signing the same user in again keeps one account.
        (await accounts.AddMicrosoftAsync("Stub", SignInMethod.DeviceCode, world.Show, Ct)).Id.ShouldBe(ada.Id);
        accounts.All.Count(a => a.Cloud == "Stub").ShouldBe(1);

        // The browser: the authorisation page opens, the browser comes back to DUDE's local address.
        world.Stub.NextUser = ("grace@fabrikam.com", "aaaaaaaa-0000-0000-0000-000000000002", AzureStub.Fabrikam);
        var grace = await accounts.AddMicrosoftAsync("Stub", SignInMethod.Browser, world.Show, Ct);
        world.Launched.Single().ShouldStartWith(AzureStub.Authority + "organizations/oauth2/v2.0/authorize");
        grace.HomeTenantId.ShouldBe(AzureStub.Fabrikam);
        world.Settings.Active(AccountKind.Microsoft)!.Id.ShouldBe(ada.Id);
        accounts.SetActive(grace);
        world.Settings.Active(AccountKind.Microsoft)!.Id.ShouldBe(grace.Id);

        // Tokens per tenant: the home one by default, another one from the refresh token, the chosen default afterwards.
        AzureStub.TenantOf("Bearer " + await accounts.TokenAsync(ada, null, AzureWorld.StubCloud.ManagementScope, Ct)).ShouldBe(AzureStub.Contoso);
        AzureStub.TenantOf("Bearer " + await accounts.TokenAsync(ada, AzureStub.Fabrikam, AzureWorld.StubCloud.ManagementScope, Ct)).ShouldBe(AzureStub.Fabrikam);
        ada = accounts.SetDefaultTenant(ada, AzureStub.Fabrikam);
        (await accounts.Arm(ada, null).SubscriptionsAsync(Ct)).Single().Name.ShouldBe("Lab");
        (await accounts.Arm(ada, AzureStub.Contoso).SubscriptionsAsync(Ct)).Single().ShouldBe(new AzureSubscription("sub-prod", "Production", AzureStub.Contoso));

        // Database tokens: Azure SQL's scope for SQL Server, the open-source databases' scope otherwise.
        (await accounts.DatabaseTokenAsync(ada.Id, AzureStub.Contoso, "sqlserver", Ct)).ShouldContain(AzureWorld.StubCloud.SqlScope);
        (await accounts.DatabaseTokenAsync(ada.Id, AzureStub.Contoso, "postgresql", Ct)).ShouldContain(AzureWorld.StubCloud.OssrdbmsScope);
        (await Should.ThrowAsync<CloudServiceException>(() => accounts.DatabaseTokenAsync(Guid.NewGuid(), null, "mysql", Ct))).Message.ShouldContain("not linked");

        // Refresh lists the directories again; removing forgets the tokens.
        world.Stub.Overrides.Add(("GET", "arm.", new Regex("^/tenants$"), _ => StubAnswer.Json(200, new JsonObject { ["value"] = new JsonArray(new JsonObject { ["tenantId"] = "t3" }) })));
        (await accounts.RefreshAsync(ada, Ct)).Tenants.ShouldBe([new AzureTenant("t3", "t3")]);
        await accounts.RemoveAsync(ada, Ct);
        accounts.All.Single(a => a.Cloud == "Stub").Id.ShouldBe(grace.Id);
        (await Should.ThrowAsync<CloudServiceException>(() => accounts.TokenAsync(ada, null, "s/.default", Ct))).Message.ShouldContain("not signed in any more");
        world.Saves.ShouldBeGreaterThan(3);
    }

    [Fact]
    [Feature("CONN-0008")]
    public async Task Sign_in_failures_are_explained()
    {
        using var world = new AzureWorld(browserWorks: false);
        var accounts = world.Accounts;

        // No browser, no DUDE application, a refusing authority.
        (await Should.ThrowAsync<CloudServiceException>(() => accounts.AddMicrosoftAsync("Stub", SignInMethod.Browser, world.Show, Ct))).Message.ShouldContain("browser could not be opened");
        world.Settings.EntraClientId = string.Empty;
        (await Should.ThrowAsync<CloudServiceException>(() => accounts.AddMicrosoftAsync("Stub", SignInMethod.DeviceCode, world.Show, Ct))).Message.ShouldContain("client id");
        world.Settings.EntraClientId = AzureStub.ClientId;
        world.Stub.Overrides.Add(("POST", "login.", new Regex("devicecode$"), _ => StubAnswer.Json(400, new JsonObject { ["error"] = "invalid_client", ["error_description"] = "AADSTS700016: application not found" })));
        (await Should.ThrowAsync<CloudServiceException>(() => accounts.AddMicrosoftAsync("Stub", SignInMethod.DeviceCode, world.Show, Ct))).Message.ShouldContain("Microsoft Entra sign-in failed");
        world.Stub.Overrides.Clear();

        // A refresh token the authority no longer takes: the user must sign in again.
        var ada = await accounts.AddMicrosoftAsync("Stub", SignInMethod.DeviceCode, world.Show, Ct);
        world.Stub.Overrides.Add(("POST", "login.", new Regex("/token$"), _ => StubAnswer.Json(400, new JsonObject { ["error"] = "invalid_grant", ["error_description"] = "AADSTS50173: expired", ["suberror"] = "bad_token" })));
        (await Should.ThrowAsync<CloudServiceException>(() => accounts.TokenAsync(ada, AzureStub.Fabrikam, "https://other/.default", Ct))).Message.ShouldContain("must sign in again");

        // A GitHub account cannot get Azure tokens.
        await Should.ThrowAsync<CloudServiceException>(() => accounts.TokenAsync(new LinkedAccount { Kind = AccountKind.GitHub }, null, "x", Ct));

        // The browser sign-in gives up after a while when nobody signs in.
        var waiting = new MsalSignIn.LoopbackBrowser(_ => true, TimeSpan.FromMilliseconds(50));
        var port = Dude.Core.Connections.Tunnels.FreePort();
        (await Should.ThrowAsync<CloudServiceException>(() => waiting.AcquireAuthorizationCodeAsync(new Uri("https://login/x"), new Uri($"http://localhost:{port}/"), Ct)))
            .Message.ShouldContain("did not finish");

        // A sign-in the user cancels is cancelled, not timed out.
        using var cancel = new CancellationTokenSource();
        var pending = new MsalSignIn.LoopbackBrowser(_ => true, TimeSpan.FromMinutes(5))
            .AcquireAuthorizationCodeAsync(new Uri("https://login/x"), new Uri($"http://localhost:{Dude.Core.Connections.Tunnels.FreePort()}/"), cancel.Token);
        await cancel.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        using var stop = new CancellationTokenSource();
        var opened = new TaskCompletionSource();
        var signIn = new MsalSignIn(() => world.Secrets, world.Stub.Router, _ => opened.TrySetResult() || true)
            .SignInAsync(AzureWorld.StubCloud with { ClientId = AzureStub.ClientId }, SignInMethod.Browser, AzureStub.ArmUrl + ".default", world.Show, stop.Token);
        await Task.WhenAny(opened.Task, signIn).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await stop.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => signIn);
        Should.Throw<ArgumentNullException>(() => MsalSignIn.CacheKey(null!));
        await Should.ThrowAsync<ArgumentNullException>(() => world.Entra.SignInAsync(AzureWorld.StubCloud, SignInMethod.DeviceCode, "s", null!, Ct));
        await world.Entra.SignOutAsync(accounts.CloudNamed("Stub"), "nobody.nowhere", Ct);
    }

    [Fact]
    [Feature("CONN-0298")]
    public async Task GitHub_accounts_sign_in_with_the_device_flow()
    {
        using var world = new AzureWorld();
        var accounts = world.Accounts;
        world.Stub.GitHubPending = 2;
        world.Settings.Accounts.Add(new LinkedAccount { UserName = "octo-ada" });
        world.Settings.Accounts.Add(new LinkedAccount { Kind = AccountKind.GitHub, UserName = "octo-ada", GitHubHost = "other.host" });
        world.Settings.Accounts.Add(new LinkedAccount { Kind = AccountKind.GitHub, UserName = "someone", GitHubHost = AzureStub.GitHubHost });
        var octo = await accounts.AddGitHubAsync(AzureStub.GitHubHost, world.Show, Ct);
        octo.ShouldSatisfyAllConditions(a => a.UserName.ShouldBe("octo-ada"), a => a.GitHubHost.ShouldBe(AzureStub.GitHubHost), a => a.Kind.ShouldBe(AccountKind.GitHub));
        world.Codes.Single().ShouldContain("GH-1234");
        accounts.GitHubToken(octo).ShouldBe("gho_stub");
        world.Settings.Active(AccountKind.GitHub)!.UserName.ShouldBe("octo-ada");
        (await accounts.AddGitHubAsync(AzureStub.GitHubHost, world.Show, Ct)).Id.ShouldBe(octo.Id);
        (await accounts.RefreshAsync(octo, Ct)).UserName.ShouldBe("octo-ada");
        accounts.SetActive(octo);
        world.Settings.ActiveGitHubAccount.ShouldBe(octo.Id);
        await accounts.RemoveAsync(octo, Ct);
        accounts.GitHubToken(octo).ShouldBeNull();
        (await Should.ThrowAsync<CloudServiceException>(() => accounts.RefreshAsync(octo, Ct))).Message.ShouldContain("no GitHub token");

        // A blank host is github.com; slow-down answers lengthen the wait; refusals, expiry and broken answers are reported.
        GitHubSignIn.ApiUrl(GitHubSignIn.PublicHost).ShouldBe("https://api.github.com/");
        GitHubSignIn.WebUrl("ghe.example").ShouldBe("https://ghe.example/");
        var flow = new GitHubSignIn(world.Stub.Router) { Delay = (_, _) => Task.CompletedTask };
        var polls = 0;
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("access_token$"), _ => ++polls switch
        {
            1 => StubAnswer.Json(200, new JsonObject { ["error"] = "slow_down" }),
            _ => StubAnswer.Json(200, new JsonObject { ["access_token"] = "gho_stub" }),
        }));
        (await flow.SignInAsync(AzureStub.GitHubHost, "c", world.Show, Ct)).ShouldBe(("gho_stub", "octo-ada"));
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("access_token$"), _ => StubAnswer.Json(200, new JsonObject { ["error"] = "access_denied", ["error_description"] = "The user said no" })));
        (await Should.ThrowAsync<CloudServiceException>(() => flow.SignInAsync(AzureStub.GitHubHost, "c", world.Show, Ct))).Message.ShouldContain("The user said no");
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("access_token$"), _ => StubAnswer.Json(200, new JsonObject { ["error"] = "expired_token" })));
        (await Should.ThrowAsync<CloudServiceException>(() => flow.SignInAsync(AzureStub.GitHubHost, "c", world.Show, Ct))).Message.ShouldContain("expired_token");
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("access_token$"), _ => StubAnswer.Json(200, new JsonObject { ["error"] = "authorization_pending" })));
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("device/code$"), _ => StubAnswer.Json(200, new JsonObject { ["device_code"] = "d", ["expires_in"] = 0 })));
        (await Should.ThrowAsync<CloudServiceException>(() => flow.SignInAsync(AzureStub.GitHubHost, "c", world.Show, Ct))).Message.ShouldContain("expired before");
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("device/code$"), _ => StubAnswer.Json(200, new JsonObject { ["error"] = "unauthorized_client" })));
        (await Should.ThrowAsync<CloudServiceException>(() => flow.SignInAsync(AzureStub.GitHubHost, "c", world.Show, Ct))).Message.ShouldContain("unauthorized_client");
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("device/code$"), _ => new StubAnswer(200, "null")));
        await Should.ThrowAsync<CloudServiceException>(() => flow.SignInAsync(AzureStub.GitHubHost, "c", world.Show, Ct));
        world.Stub.Overrides.Add(("POST", AzureStub.GitHubHost, new Regex("device/code$"), _ => new StubAnswer(502, "<html>bad gateway</html>")));
        (await Should.ThrowAsync<CloudServiceException>(() => flow.SignInAsync(AzureStub.GitHubHost, "c", world.Show, Ct))).Message.ShouldContain("cannot be reached");
        (await Should.ThrowAsync<CloudServiceException>(() => flow.SignInAsync(AzureStub.GitHubHost, " ", world.Show, Ct))).Message.ShouldContain("client id");
        await Should.ThrowAsync<ArgumentNullException>(() => flow.SignInAsync(AzureStub.GitHubHost, "c", null!, Ct));
        (await Should.ThrowAsync<CloudServiceException>(() => flow.LoginAsync(AzureStub.GitHubHost, "revoked", Ct))).Status.ShouldBe(HttpStatusCode.Unauthorized);
        world.Stub.Overrides.Add(("GET", AzureStub.GitHubHost, new Regex("user$"), _ => StubAnswer.Json(200, new JsonObject { ["id"] = 1 })));
        (await Should.ThrowAsync<CloudServiceException>(() => flow.LoginAsync(AzureStub.GitHubHost, "t", Ct))).Message.ShouldContain("did not name");

        // A blank host signs in to github.com (here: refused, the stub is not github.com).
        world.Settings.GitHubClientId = string.Empty;
        await Should.ThrowAsync<CloudServiceException>(() => accounts.AddGitHubAsync(" ", world.Show, Ct));
    }

    [Fact]
    [Feature("CONN-0009")]
    public void Registered_clouds_are_checked_saved_and_removed()
    {
        using var world = new AzureWorld();
        var accounts = world.Accounts;
        accounts.Clouds.Select(c => c.Name).ShouldBe([AzureCloud.Public, AzureCloud.UsGovernment, AzureCloud.China, "Stub"]);
        accounts.SaveCloud(new AzureCloud { Name = "Broken" }).ShouldContain("Authority");
        accounts.SaveCloud(AzureCloud.BuiltIns[0]).ShouldBe(["Name"]);
        accounts.SaveCloud(AzureWorld.StubCloud with { Name = " Stack ", SqlSuffix = " db.stack ", OpenSourceSuffix = " os.stack " }).ShouldBeEmpty();
        var stack = accounts.Clouds.Single(c => c.Name == "Stack");
        (stack.SqlSuffix, stack.OpenSourceSuffix, stack.BuiltIn).ShouldBe(("db.stack", "os.stack", false));
        accounts.SaveCloud(stack with { Portal = "https://portal.stack/" }).ShouldBeEmpty();
        accounts.Clouds.Count(c => c.Name == "Stack").ShouldBe(1);
        accounts.CloudNamed("Stack").ClientId.ShouldBe(AzureStub.ClientId);
        accounts.RemoveCloud("Stack");
        accounts.Clouds.ShouldNotContain(c => c.Name == "Stack");
        accounts.Find(Guid.NewGuid()).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => accounts.SaveCloud(null!));
        Should.Throw<ArgumentNullException>(() => accounts.CloudOf(null!));
        Should.Throw<ArgumentNullException>(() => accounts.SetActive(null!));
        Should.Throw<ArgumentNullException>(() => accounts.SetDefaultTenant(null!, null));
        Should.Throw<ArgumentNullException>(() => accounts.GitHubToken(null!));
    }

    [Fact]
    [Feature("CONN-0008")]
    public async Task Account_arguments_are_checked()
    {
        using var world = new AzureWorld();
        await Should.ThrowAsync<ArgumentNullException>(() => world.Accounts.RefreshAsync(null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => world.Accounts.RemoveAsync(null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => world.Accounts.TokenAsync(null!, null, "s", Ct));
    }
}
