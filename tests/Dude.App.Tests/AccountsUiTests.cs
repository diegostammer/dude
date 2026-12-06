using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.CloudServices;
using Dude.Testing.Azure;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Accounts: Microsoft accounts in any cloud (browser or device code), GitHub accounts, clouds and DUDE's applications.</summary>
public class AccountsUiTests
{
    [AvaloniaFact]
    [Feature("CONN-0008", "CONN-0298", "CONN-0299", "CONN-0286", "CONN-0287")]
    public async Task Accounts_link_microsoft_accounts_of_a_custom_cloud_and_github_accounts()
    {
        using var stub = new AzureStub();
        var follows = true;
        using var h = new Harness(s =>
        {
            s.UseStub(stub, registered: false);
            s.Launch = url =>
            {
                if (follows)
                {
                    return stub.Browse(url);
                }

                stub.Browsed.Enqueue(url); // the browser opened, the user never finishes
                return true;
            };
        });
        AccountSettings Settings() => h.Services.Settings.Current.Connectivity.Accounts; // saving reloads the settings
        var u = new User(h);
        u.RunCommand("Cmd.Accounts");
        var accounts = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AccountsViewModel>();
        u.Find<TextBlock>(T("Accounts.NoMicrosoft")).ShouldNotBeNull();
        u.Find<TextBlock>(T("Accounts.NoGitHub")).ShouldNotBeNull();

        // DUDE's applications: the organisation's Entra public client and GitHub OAuth app.
        u.FillField(T("Accounts.EntraClientId"), AzureStub.ClientId);
        u.FillField(T("Accounts.GitHubClientId"), "gh-client");
        u.Click(T("Accounts.SaveApplications"));
        u.Find<TextBlock>(T("Accounts.ApplicationsSaved")).ShouldNotBeNull();
        (Settings().EntraClientId, Settings().GitHubClientId).ShouldBe((AzureStub.ClientId, "gh-client"));

        // The built-in clouds cannot be changed; a custom cloud is checked, then saved.
        u.Pick(T("Accounts.CloudList"), AzureCloud.China);
        u.Find<TextBox>(T("Accounts.Field.Authority")).Text.ShouldBe("https://login.chinacloudapi.cn/");
        u.Find<Button>(T("Accounts.SaveCloud")).IsEffectivelyEnabled.ShouldBeFalse();
        u.Find<Button>(T("Accounts.RemoveCloud")).IsEffectivelyEnabled.ShouldBeFalse();
        u.Click(T("Accounts.NewCloud"));
        u.FillField(T("Accounts.Field.Name"), "Stub");
        u.FillField(T("Accounts.Field.Authority"), "login.stub.test");
        u.Click(T("Accounts.SaveCloud"));
        u.Find<TextBlock>(Loc(T("Accounts.CloudProblems"), $"{T("Accounts.Field.Authority")}, {T("Accounts.Field.ResourceManager")}")).ShouldNotBeNull();
        accounts.StatusIsError.ShouldBeTrue();
        u.FillField(T("Accounts.Field.Authority"), AzureStub.Authority);
        u.FillField(T("Accounts.Field.ResourceManager"), AzureStub.ArmUrl);
        u.FillField(T("Accounts.Field.Graph"), AzureStub.Graph);
        u.FillField(T("Accounts.Field.Fabric"), AzureStub.FabricUrl);
        u.FillField(T("Accounts.Field.PowerBi"), AzureStub.PowerBiUrl);
        u.FillField(T("Accounts.Field.Portal"), AzureStub.Portal);
        u.FillField(T("Accounts.Field.FabricPortal"), AzureStub.FabricPortal);
        u.FillField(T("Accounts.Field.SqlSuffix"), "database.stub.test");
        u.FillField(T("Accounts.Field.OpenSourceSuffix"), "database.azure.com");
        u.FillField(T("Accounts.Field.ClientId"), AzureStub.ClientId);
        u.Click(T("Accounts.SaveCloud"));
        u.Find<TextBlock>(Loc(T("Accounts.CloudSaved"), "Stub")).ShouldNotBeNull();
        Settings().Clouds.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            c => c.ResourceManager.ShouldBe(AzureStub.ArmUrl),
            c => c.SqlSuffix.ShouldBe("database.stub.test"),
            c => c.ClientId.ShouldBe(AzureStub.ClientId));
        h.Screenshot("accounts-cloud");

        // A Microsoft account of the custom cloud, through the browser: the sign-in page opens and comes back to DUDE.
        var stubCloud = $"Stub ({T("Accounts.Custom")})";
        u.Pick(T("Accounts.Cloud"), stubCloud);
        u.Pick(T("Accounts.Method"), T("Accounts.Method.Browser"));
        u.Click(T("Accounts.SignInMicrosoft"));
        await Until(() => accounts.MicrosoftAccounts.Count == 1, "the browser sign-in");
        stub.Browsed.ShouldContain(url => url.StartsWith(AzureStub.Authority, StringComparison.Ordinal));
        u.Find<TextBlock>("ada@contoso.com").ShouldNotBeNull();
        u.Find<TextBlock>(Loc(T("Accounts.Detail"), "Stub", 2)).ShouldNotBeNull();
        u.Find<TextBlock>(Loc(T("Accounts.SignedIn"), "ada@contoso.com (Stub)")).ShouldNotBeNull();

        // Another one with a device code: the code shows while DUDE waits.
        stub.NextUser = ("grace@fabrikam.com", "aaaaaaaa-0000-0000-0000-000000000002", AzureStub.Fabrikam);
        var codes = new List<string>();
        accounts.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AccountsViewModel.Code) && accounts.Code is { } code)
            {
                codes.Add(code);
            }
        };
        u.Pick(T("Accounts.Method"), T("Accounts.Method.DeviceCode"));
        u.Click(T("Accounts.SignInMicrosoft"));
        await Until(() => accounts.MicrosoftAccounts.Count == 2, "the device code sign-in");
        codes.ShouldContain(c => c.Contains("STUB-CODE", StringComparison.Ordinal));
        Settings().Active(AccountKind.Microsoft)!.UserName.ShouldBe("ada@contoso.com"); // the first one stays in use

        // The directory an account starts in; the account Azure dialogs start with.
        var ada = Settings().Accounts.Single(a => a.UserName == "ada@contoso.com");
        u.Pick(u.All<ComboBox>(h, T("Accounts.DefaultTenant"))[0], "Fabrikam (fabrikam.onmicrosoft.com)");
        Settings().Accounts.Single(a => a.Id == ada.Id).DefaultTenantId.ShouldBe(AzureStub.Fabrikam);
        u.Click(u.All<Button>(h, T("Accounts.UseMicrosoft")).Single(b => b.IsEffectivelyEnabled));
        Settings().Active(AccountKind.Microsoft)!.UserName.ShouldBe("grace@fabrikam.com");
        u.Click(u.All<Button>(h, T("Accounts.RefreshMicrosoft"))[0]);
        await Until(() => !accounts.IsBusy, "the refresh");
        accounts.Status.ShouldBe(Loc(T("Accounts.Refreshed"), "ada@contoso.com (Stub)"));

        // Clearing the default directory (the list cannot, a reset of the item does) leaves the home directory.
        accounts.MicrosoftAccounts[0].DefaultTenant = null;
        Settings().Accounts.Single(a => a.Id == ada.Id).DefaultTenantId.ShouldBeNull();

        // A refresh the cloud fails says why.
        stub.Overrides.Add(("GET", "arm.stub.test", new System.Text.RegularExpressions.Regex("^/tenants"), _ => StubAnswer.Json(500, new System.Text.Json.Nodes.JsonObject { ["error"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "Busy", ["message"] = "busy" } })));
        u.Click(u.All<Button>(h, T("Accounts.RefreshMicrosoft"))[0]);
        await Until(() => !accounts.IsBusy, "the failed refresh");
        accounts.StatusIsError.ShouldBeTrue();
        stub.Overrides.Clear();

        // Removing asks first.
        u.Click(u.All<Button>(h, T("Accounts.RemoveMicrosoft"))[1]);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmNo"));
        accounts.MicrosoftAccounts.Count.ShouldBe(2);
        u.Click(u.All<Button>(h, T("Accounts.RemoveMicrosoft"))[1]);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => accounts.MicrosoftAccounts.Count == 1, "the removal");
        u.Find<TextBlock>(Loc(T("Accounts.Removed"), "grace@fabrikam.com (Stub)")).ShouldNotBeNull();

        // A sign-in the user never finishes is cancelled.
        follows = false;
        u.Pick(T("Accounts.Method"), T("Accounts.Method.Browser"));
        u.Click(T("Accounts.SignInMicrosoft"));
        await Until(() => u.TryFind<Button>(T("Accounts.CancelSignIn")) is not null, "the sign-in to wait");
        u.Click(T("Accounts.CancelSignIn"));
        await Until(() => !accounts.IsBusy, "the cancellation");
        accounts.Status.ShouldBe(T("Accounts.SignInCancelled"));
        accounts.StatusIsError.ShouldBeTrue();
        follows = true;

        // GitHub accounts, through the device flow (GitHub Enterprise Server hosts too).
        u.FillField(T("Accounts.GitHubHost"), AzureStub.GitHubHost);
        u.Click(T("Accounts.SignInGitHub"));
        await Until(() => accounts.GitHubAccounts.Count == 1, "the GitHub sign-in");
        codes.ShouldContain(c => c.Contains("GH-1234", StringComparison.Ordinal));
        u.Find<TextBlock>("octo-ada").ShouldNotBeNull();
        stub.GitHubLogin = "octo-grace";
        u.Click(T("Accounts.SignInGitHub"));
        await Until(() => accounts.GitHubAccounts.Count == 2, "the second GitHub sign-in");
        Settings().Active(AccountKind.GitHub)!.UserName.ShouldBe("octo-ada");
        u.Click(u.All<Button>(h, T("Accounts.UseGitHub")).Single(b => b.IsEffectivelyEnabled));
        Settings().Active(AccountKind.GitHub)!.UserName.ShouldBe("octo-grace");
        u.Click(u.All<Button>(h, T("Accounts.RefreshGitHub"))[1]);
        await Until(() => !accounts.IsBusy, "the GitHub refresh");
        accounts.Status.ShouldBe(Loc(T("Accounts.Refreshed"), "octo-grace (GitHub)"));
        u.Click(u.All<Button>(h, T("Accounts.RemoveGitHub"))[1]);
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => accounts.GitHubAccounts.Count == 1, "the GitHub removal");
        h.Screenshot("accounts");

        // A failed sign-in says why; the custom cloud can be removed.
        u.FillField(T("Accounts.GitHubHost"), " ");
        u.Click(T("Accounts.SignInGitHub"));
        await Until(() => accounts.StatusIsError && !accounts.IsBusy, "the failed sign-in");
        u.Pick(T("Accounts.CloudList"), stubCloud);
        u.Click(T("Accounts.RemoveCloud"));
        u.Find<TextBlock>(Loc(T("Accounts.CloudRemoved"), "Stub")).ShouldNotBeNull();
        Settings().Clouds.ShouldBeEmpty();
    }

    private static string Loc(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);
}
