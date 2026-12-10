using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Accounts only MariaDB still has: a pre-4.1 password hash (MySQL 5.7.5 removed the old hashing), found and upgraded in
/// the accounts designer as a user does it.
/// </summary>
[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbAccountsUiTests(MySqlServerUi my) : MySqlServerTests(my, mariaDb: true)
{
    [AvaloniaFact]
    [Feature("CONN-0244")]
    public async Task An_account_with_a_pre_4_1_password_hash_is_upgraded_to_native_hashing()
    {
        var name = $"old_{Guid.NewGuid():N}"[..13];
        await My.SqlAsync($"SET SESSION old_passwords = 1; CREATE USER '{name}'@'%' IDENTIFIED BY 'Old-pass1'; SET SESSION old_passwords = 0", null);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Explorer.Accounts"));
            var accounts = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MySqlUsersViewModel>();
            await Until(() => !accounts.IsBusy && accounts.Accounts.Any(a => a.User == name), "the accounts");
            var list = u.Find<ListBox>(T("Accounts.List"));
            var account = accounts.Accounts.Single(a => a.User == name);
            list.ScrollIntoView(account);
            Harness.Pump();
            u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => Equals(i.DataContext, account)));
            await Until(() => accounts.Selected == account && accounts.HasOldPassword, "the old hash");
            u.Tab("Accounts.Login");
            u.Click(u.Find<Button>(T("Accounts.Upgrade")));
            u.Answer("New-pass1");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !accounts.HasOldPassword || accounts.StatusIsError, "the upgrade");
            accounts.StatusIsError.ShouldBeFalse(accounts.Status);
            (await My.ScalarAsync($"SELECT LENGTH(Password) FROM mysql.user WHERE User = '{name}'", null)).ShouldBe(41L);
        }
        finally
        {
            await My.SqlAsync($"DROP USER IF EXISTS '{name}'@'%'", null);
        }
    }
}
