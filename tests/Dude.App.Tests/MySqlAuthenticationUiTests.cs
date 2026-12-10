using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[CollectionDefinition(Name)]
public sealed class MySqlAuthUiCollection : ICollectionFixture<AuthServers>
{
    public const string Name = "mysql-auth-ui";
}

/// <summary>
/// Signing in to MariaDB as a user sets it up in the data source editor: a PAM account that needs the cleartext plugin,
/// and a Kerberos account with a ticket from kinit or from an existing ticket cache.
/// </summary>
[Collection(MySqlAuthUiCollection.Name)]
public class MySqlAuthenticationUiTests(AuthServers servers)
{
    private DataSourceEditorViewModel NewMariaDb(Harness h, User u, string name, string user, string password)
    {
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "MySQL");
        u.FillField(T("DataSource.Name"), name);
        u.FillField(T("DataSource.Host"), "127.0.0.1");
        u.FillField(T("DataSource.Port"), servers.Port.ToString(CultureInfo.InvariantCulture));
        u.FillField(T("DataSource.User"), user);
        u.FillField(T("DataSource.Password"), password);
        return editor;
    }

    private static async Task Test(User u, DataSourceEditorViewModel editor)
    {
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test", 120);
    }

    [AvaloniaFact]
    [Feature("CONN-0221")]
    public async Task A_pam_account_signs_in_once_the_cleartext_plugin_is_allowed_and_always_is_confirmed_first()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = NewMariaDb(h, u, "PAM shop", AuthServers.PamUser, AuthServers.PamPassword);

        // By default the password is not sent as typed: the test says which option allows it.
        await Test(u, editor);
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldContain("cleartext_password");

        // "always" weakens security: the user is asked, and saying no keeps the previous choice.
        u.Tab("DataSource.TabAdvanced");
        var property = editor.DriverProperties.Single(p => p.Name == "cleartext_password");
        u.Pick("cleartext_password", "always");
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about cleartext passwords");
        h.ViewModel.Confirm.Message.ShouldContain("cleartext_password");
        h.Screenshot("mysql-cleartext-confirm");
        u.Click("ConfirmNo");
        await property.Confirming!;
        property.Choice.ShouldBe(T("DataSource.DefaultChoice"));

        // "secure" is taken without a question, and this computer is a secure route.
        u.Pick("cleartext_password", "secure");
        h.ViewModel.Confirm.IsOpen.ShouldBeFalse();
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        // Confirmed, "always" is kept and saved; the explorer connects with it.
        u.Pick("cleartext_password", "always");
        await Until(() => h.ViewModel.Confirm.IsOpen, "the question about cleartext passwords");
        u.Click("ConfirmYes");
        await property.Confirming!;
        property.Choice.ShouldBe("always");
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().Properties["cleartext_password"].ShouldBe("always");
        var node = await u.ExpandSource(h, "PAM shop");
        node.Server!.Product.ShouldBe("MariaDB");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CONN-0007")]
    public async Task A_kerberos_account_signs_in_with_a_ticket_from_kinit_or_from_an_existing_cache()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = NewMariaDb(h, u, "Kerberos shop", AuthServers.KerberosUser, AuthServers.KerberosPassword);
        var cache = Path.Combine(servers.Folder, "ui-kinit.cc");
        u.Tab("DataSource.TabAdvanced");
        u.FillField("server_spn", AuthServers.ServicePrincipal);
        u.FillField("kerberos_config", servers.Krb5Conf);
        u.FillField("kerberos_cache", cache);
        u.Check("kerberos_kinit");
        u.FillField("kinit_program", servers.Kinit);
        h.Screenshot("mysql-kerberos-properties");
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        File.Exists(cache).ShouldBeTrue("DUDE ran kinit into the data source's ticket cache");
        u.Click(T("DataSource.Save"));
        var saved = h.Services.DataSources.All.Single();
        saved.Properties["kerberos_kinit"].ShouldBe("true");

        // The account is the Kerberos principal: the server says so.
        var node = await u.ExpandSource(h, "Kerberos shop");
        node.Server!.Product.ShouldBe("MariaDB");
        h.ViewModel.OpenConsole(h.Services.DataSources.All.Single());
        var console = await u.RunInConsole(h, "SELECT CURRENT_USER()");
        Convert.ToString(console.Results.Single().Rows.Single()[0], CultureInfo.InvariantCulture).ShouldStartWith("dude@");
        await h.Services.Connections.DisconnectAllAsync();

        // A ticket got beforehand: no kinit, only the cache; a wrong cache fails with a hint.
        var existing = Path.Combine(servers.Folder, "ui-existing.cc");
        await servers.TicketAsync(existing);
        u.RunCommand("Cmd.DataSourcesManager");
        u.ClickRow(u.Find<ListBox>(T("Manager.DataSources")), "Kerberos shop");
        var manager = (DataSourcesManagerViewModel)h.ViewModel.Factory.ActiveDocument!;
        var again = manager.Detail.ShouldBeOfType<DataSourceEditorViewModel>();
        u.Tab("DataSource.TabAdvanced");
        u.Check("kerberos_kinit", false);
        u.FillField("kerberos_cache", Path.Combine(servers.Folder, "none.cc"));
        await Test(u, again);
        again.StatusIsError.ShouldBeTrue();
        again.Status.ShouldNotBeNull().ShouldContain("server_spn");
        u.FillField("kerberos_cache", existing);
        await Test(u, again);
        again.StatusIsError.ShouldBeFalse(again.Status);
    }
}
