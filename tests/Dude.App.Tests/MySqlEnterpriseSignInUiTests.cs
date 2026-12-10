using System.Globalization;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Sdk.Connections;
using Dude.Testing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[CollectionDefinition(Name)]
public sealed class MySqlEnterpriseUiCollection : ICollectionFixture<EnterpriseServers>
{
    public const string Name = "mysql-enterprise-ui";
}

/// <summary>
/// Signing in to MySQL Enterprise as a user sets the account's authentication up in the data source editor: LDAP with
/// the password checked by the directory (over TLS only), LDAP SASL (SCRAM, or GSSAPI with a Kerberos ticket) and
/// MySQL's own Kerberos plugin. The tests need the locally built Enterprise image (see <see cref="EnterpriseServers"/>).
/// </summary>
[Collection(MySqlEnterpriseUiCollection.Name)]
public class MySqlEnterpriseSignInUiTests(EnterpriseServers servers)
{
    private const string MySqlAuthenticationName = "authentication";

    private void RequireImage() => Assert.SkipWhen(servers.Missing is not null, servers.Missing ?? string.Empty);

    private DataSourceEditorViewModel NewEnterprise(Harness h, User u, string name, string user, string password)
    {
        var editor = u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "MySQL");
        u.FillField(T("DataSource.Name"), name);
        u.FillField(T("DataSource.Host"), servers.Host);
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

    /// <summary>Saves, connects in the explorer and returns the account the server signed in.</summary>
    private static async Task<string> SaveAndAskWhoAsync(Harness h, User u, string name)
    {
        u.Click(T("DataSource.Save"));
        await u.ExpandSource(h, name);
        h.ViewModel.OpenConsole(h.Services.DataSources.All.Single(s => s.Name == name));
        var console = await u.RunInConsole(h, "SELECT CURRENT_USER()");
        var who = Convert.ToString(console.Results.Single().Rows.Single()[0], CultureInfo.InvariantCulture)!;
        await h.Services.Connections.DisconnectAllAsync();
        return who;
    }

    [AvaloniaFact]
    [Feature("CONN-0229")]
    public async Task An_ldap_account_signs_in_with_its_directory_password_over_tls_only()
    {
        RequireImage();
        using var h = new Harness();
        var u = new User(h);
        var editor = NewEnterprise(h, u, "LDAP shop", EnterpriseServers.LdapUser, EnterpriseServers.LdapPassword);

        // The password goes to the server as typed, so DUDE refuses to send it without TLS.
        u.Tab("DataSource.TabAdvanced");
        u.Pick(MySqlAuthenticationName, "ldap_simple");
        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.Prefer));
        await Test(u, editor);
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldContain("authentication_ldap_simple");
        h.Screenshot("mysql-ldap-simple-refused");

        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.Require));
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        (await SaveAndAskWhoAsync(h, u, "LDAP shop")).ShouldStartWith(EnterpriseServers.LdapUser + "@");
        h.Services.DataSources.All.Single().Properties[MySqlAuthenticationName].ShouldBe("ldap_simple");
    }

    [AvaloniaFact]
    [Feature("CONN-0230")]
    public async Task An_ldap_sasl_account_signs_in_with_scram_or_with_a_kerberos_ticket()
    {
        RequireImage();
        using var h = new Harness();
        var u = new User(h);

        // SCRAM: the password never leaves this computer, with or without TLS.
        var editor = NewEnterprise(h, u, "SASL shop", EnterpriseServers.SaslUser, EnterpriseServers.SaslPassword);
        u.Tab("DataSource.TabAdvanced");
        u.Pick(MySqlAuthenticationName, "ldap_sasl");
        h.Screenshot("mysql-ldap-sasl");
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        (await SaveAndAskWhoAsync(h, u, "SASL shop")).ShouldStartWith(EnterpriseServers.SaslUser + "@");

        // GSSAPI: a Kerberos ticket (from kinit) signs in to the directory.
        await servers.SqlAsync("SET GLOBAL authentication_ldap_sasl_auth_method_name = 'GSSAPI'");
        try
        {
            var gss = NewEnterprise(h, u, "GSSAPI shop", EnterpriseServers.GssUser, EnterpriseServers.KerberosPassword);
            var cache = Path.Combine(servers.Folder, "ui-gss.cc");
            u.Tab("DataSource.TabAdvanced");
            u.Pick(MySqlAuthenticationName, "ldap_sasl");
            u.FillField("server_spn", EnterpriseServers.LdapPrincipal);
            u.FillField("kerberos_config", servers.Krb5Conf);
            u.FillField("kerberos_cache", cache);
            u.Check("kerberos_kinit");
            u.FillField("kinit_program", servers.Kinit);
            await Test(u, gss);
            gss.StatusIsError.ShouldBeFalse(gss.Status);
            File.Exists(cache).ShouldBeTrue("DUDE ran kinit into the data source's ticket cache");
            (await SaveAndAskWhoAsync(h, u, "GSSAPI shop")).ShouldStartWith(EnterpriseServers.GssUser + "@");
        }
        finally
        {
            await servers.SqlAsync("SET GLOBAL authentication_ldap_sasl_auth_method_name = 'SCRAM-SHA-256'");
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0231")]
    public async Task A_kerberos_account_signs_in_with_mysqls_kerberos_plugin_and_a_ticket()
    {
        RequireImage();
        using var h = new Harness();
        var u = new User(h);
        var editor = NewEnterprise(h, u, "Kerberos shop", EnterpriseServers.KerberosUser, EnterpriseServers.KerberosPassword);
        var cache = Path.Combine(servers.Folder, "ui-kerberos.cc");
        u.Tab("DataSource.TabAdvanced");

        // The wrong method for the account: the server's answer names the right one.
        u.Pick(MySqlAuthenticationName, "ldap_sasl");
        u.FillField("kerberos_config", servers.Krb5Conf);
        u.FillField("kerberos_cache", cache);
        u.Check("kerberos_kinit");
        u.FillField("kinit_program", servers.Kinit);
        await Test(u, editor);
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldContain("authentication_kerberos_client");

        u.Pick(MySqlAuthenticationName, "kerberos");
        h.Screenshot("mysql-kerberos-plugin");
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        File.Exists(cache).ShouldBeTrue("DUDE ran kinit into the data source's ticket cache");
        (await SaveAndAskWhoAsync(h, u, "Kerberos shop")).ShouldStartWith(EnterpriseServers.KerberosUser + "@");
        h.Services.DataSources.All.Single().Properties[MySqlAuthenticationName].ShouldBe("kerberos");
    }
}
