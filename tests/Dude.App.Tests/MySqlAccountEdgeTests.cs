using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The MySQL accounts designer at its edges: grant options read and taken away, plugins the server does not list,
/// accounts that vanish, questions cancelled and passwords the server refuses.
/// </summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlAccountEdgeTests(MySqlUi my)
{
    private static async Task<MySqlUsersViewModel> Open(Harness h, MySqlUi my, string user)
    {
        var accounts = new MySqlUsersViewModel(h.Services, my.Add(h));
        accounts.EnsureStarted();
        await Until(() => !accounts.IsBusy && accounts.GlobalPrivileges.Count > 0 && accounts.Accounts.Any(a => a.User == user), "the accounts");
        return accounts;
    }

    private static async Task Select(MySqlUsersViewModel accounts, string user)
    {
        accounts.Selected = accounts.Accounts.Single(a => a.User == user);
        await Until(() => !accounts.IsBusy && accounts.UserName == user, "the account");
    }

    [AvaloniaFact]
    [Feature("ADMN-0058", "ADMN-0059")]
    public async Task Grant_options_are_read_and_given_or_taken_on_their_own()
    {
        var user = $"go_{Guid.NewGuid():N}"[..11];
        await my.ExecuteAsync($"CREATE USER '{user}'@'%'");
        await my.ExecuteAsync($"GRANT SELECT, INSERT ON *.* TO '{user}'@'%' WITH GRANT OPTION");
        await my.ExecuteAsync($"GRANT SELECT, UPDATE ON shop.* TO '{user}'@'%' WITH GRANT OPTION");
        try
        {
            using var h = new Harness();
            var accounts = await Open(h, my, user);
            await Select(accounts, user);
            GrantChoice Global(string name) => accounts.GlobalPrivileges.Single(p => p.Name == name);
            Global("GRANT OPTION").IsChecked.ShouldBeTrue();
            var shop = accounts.SchemaGrants.Single(s => s.Pattern == "shop");
            shop.Privileges.Single(p => p.Name == "GRANT OPTION").IsChecked.ShouldBeTrue();

            // Privileges and the grant option unticked: each is revoked.
            var name = $"'{user}'@'%'";
            Global("INSERT").IsChecked = false;
            Global("GRANT OPTION").IsChecked = false;
            shop.Privileges.Single(p => p.Name == "UPDATE").IsChecked = false;
            shop.Privileges.Single(p => p.Name == "GRANT OPTION").IsChecked = false;
            accounts.Statements().ShouldBe(
            [
                $"REVOKE INSERT ON *.* FROM {name}",
                $"REVOKE GRANT OPTION ON *.* FROM {name}",
                $"REVOKE UPDATE ON `shop`.* FROM {name}",
                $"REVOKE GRANT OPTION ON `shop`.* FROM {name}",
            ], ignoreOrder: true);
            await accounts.SaveCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            await Until(() => !accounts.IsBusy, "the account read again");
            (await my.ScalarAsync($"SELECT COUNT(*) FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = \"{name}\" AND IS_GRANTABLE = 'YES'")).ShouldBe(0L);

            // The grant option alone is given with USAGE.
            Global("GRANT OPTION").IsChecked = true;
            accounts.Statements().ShouldBe([$"GRANT USAGE ON *.* TO {name} WITH GRANT OPTION"]);
            await accounts.SaveCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            (await my.ScalarAsync($"SELECT COUNT(*) FROM information_schema.USER_PRIVILEGES WHERE GRANTEE = \"{name}\" AND IS_GRANTABLE = 'YES'")).ShouldNotBe(0L);
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER IF EXISTS '{user}'@'%'");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0036", "ADMN-0070")]
    public async Task Plugins_the_server_does_not_list_old_hashes_and_vanished_accounts_are_shown()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var (odd, old, bare, gone) = ($"od_{id}", $"ol_{id}", $"ba_{id}", $"gn_{id}");
        foreach (var user in new[] { odd, old, bare, gone })
        {
            await my.ExecuteAsync($"CREATE USER '{user}'@'%' IDENTIFIED BY 'Pa55-word!'");
        }

        // Written straight into the grant table, as an older server or a copied table may leave them.
        await my.ExecuteAsync($"UPDATE mysql.user SET plugin = 'made_up_auth' WHERE User = '{odd}'");
        await my.ExecuteAsync($"UPDATE mysql.user SET plugin = '', authentication_string = '0123456789abcdef' WHERE User = '{old}'");
        await my.ExecuteAsync($"UPDATE mysql.user SET plugin = '', authentication_string = '' WHERE User = '{bare}'");
        try
        {
            using var h = new Harness();
            var accounts = await Open(h, my, gone);
            await Select(accounts, odd);
            accounts.Plugin.ShouldBe("made_up_auth");
            accounts.Plugins.ShouldContain("made_up_auth");
            await Select(accounts, old);
            (accounts.Plugin, accounts.HasOldPassword).ShouldBe((null, true));
            await Select(accounts, bare);
            (accounts.Plugin, accounts.HasOldPassword).ShouldBe((null, false));

            // An account dropped elsewhere still opens, empty.
            await my.ExecuteAsync($"DROP USER '{gone}'@'%'");
            await Select(accounts, gone);
            accounts.GlobalPrivileges.ShouldAllBe(p => !p.IsChecked);
            accounts.SchemaGrants.ShouldBeEmpty();

            // A random password for it fails, and says why.
            await accounts.RandomPasswordCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeTrue();
            accounts.GeneratedPassword.ShouldBeEmpty();
        }
        finally
        {
            foreach (var user in new[] { odd, old, bare, gone })
            {
                await my.ExecuteAsync($"DROP USER IF EXISTS '{user}'@'%'");
            }
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0061", "ADMN-0069", "CONN-0244")]
    public async Task Questions_cancelled_or_declined_change_nothing_and_a_name_without_a_host_is_any_host()
    {
        var user = $"nh_{Guid.NewGuid():N}"[..11];
        await my.ExecuteAsync($"DROP USER IF EXISTS '{user}'@'%'");
        try
        {
            using var h = new Harness();
            var accounts = await Open(h, my, "root");

            // Nothing selected, nobody to ask, or nothing answered.
            accounts.Selected = null;
            await accounts.RandomPasswordCommand.ExecuteAsync(null);
            await accounts.ResetToExpiredCommand.ExecuteAsync(null);
            await accounts.UpgradePasswordCommand.ExecuteAsync(null);
            await accounts.NewAccountCommand.ExecuteAsync(null);
            accounts.AskName = (_, _) => Task.FromResult<string?>(null);
            await accounts.NewAccountCommand.ExecuteAsync(null);
            accounts.Accounts.ShouldNotContain(a => a.User == user);

            // A name alone: any host.
            accounts.AskName = (_, _) => Task.FromResult<string?>($" {user} ");
            await accounts.NewAccountCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            await Until(() => !accounts.IsBusy && accounts.Selected?.User == user, "the new account");
            accounts.Selected!.Host.ShouldBe("%");

            // The upgrade needs a password; the old hashing is gone from MySQL, so it fails there.
            await accounts.UpgradePasswordCommand.ExecuteAsync(null);
            accounts.AskSecret = _ => Task.FromResult<string?>(string.Empty);
            await accounts.UpgradePasswordCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeFalse();
            accounts.AskSecret = _ => Task.FromResult<string?>("New-pass1");
            await accounts.UpgradePasswordCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeTrue();

            // A random password declined.
            accounts.Confirm = (_, _) => Task.FromResult(false);
            await accounts.RandomPasswordCommand.ExecuteAsync(null);
            accounts.GeneratedPassword.ShouldBeEmpty();
        }
        finally
        {
            await my.ExecuteAsync($"DROP USER IF EXISTS '{user}'@'%'");
        }
    }
}

/// <summary>The accounts designer on MariaDB: roles quoted alone, a password lifetime of its own, and a temporary password expired afterwards.</summary>
[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbAccountEdgeTests(MySqlServerUi my) : MySqlServerTests(my, mariaDb: true)
{
    [AvaloniaFact]
    [Feature("ADMN-0055", "ADMN-0069", "ADMN-0070")]
    public async Task Roles_lifetimes_and_expired_random_passwords()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var (user, role) = ($"lt_{id}", $"rr_{id}");
        await My.SqlAsync($"CREATE USER '{user}'@'%' IDENTIFIED BY 'Pa55-word!' PASSWORD EXPIRE INTERVAL 30 DAY", null);
        try
        {
            using var h = new Harness();
            var accounts = new MySqlUsersViewModel(h.Services, My.Add(h));
            accounts.EnsureStarted();
            await Until(() => !accounts.IsBusy && accounts.Accounts.Any(a => a.User == user), "the accounts");

            // A role is named alone.
            accounts.AskName = (_, _) => Task.FromResult<string?>($" {role} ");
            await accounts.NewRoleCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            (await My.ScalarAsync($"SELECT COUNT(*) FROM mysql.user WHERE User = '{role}' AND is_role = 'Y'", null)).ShouldBe(1L);

            // The lifetime is read from the account's own settings.
            accounts.Selected = accounts.Accounts.Single(a => a.User == user);
            await Until(() => !accounts.IsBusy && accounts.UserName == user, "the account");
            (accounts.Expiry.Value, accounts.ExpiryDays).ShouldBe((ExpiryPolicy.Interval, 30m));

            // A temporary password: made here, then expired.
            await accounts.ResetToExpiredCommand.ExecuteAsync(null);
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            accounts.GeneratedPassword.Length.ShouldBe(20);
            await Until(() => !accounts.IsBusy && accounts.PasswordExpired, "the account read again, expired");
        }
        finally
        {
            await My.SqlAsync($"DROP USER IF EXISTS '{user}'@'%'; DROP ROLE IF EXISTS '{role}'", null);
        }
    }
}
