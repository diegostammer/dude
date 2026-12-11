using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server security as a user manages it in the administration tab: logins with their password policy, defaults,
/// credential, server roles and user mappings; server roles, credentials; database users of every kind, database and
/// application roles, schemas and their owners.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerSecurityUiTests(SqlServerUi ms)
{
    private static string Id(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private Task<object?> Scalar(string sql, string database = "master") => ms.ScalarAsync(sql, database);

    [AvaloniaFact]
    [Feature("ADMN-0002", "ADMN-0075", "ADMN-0099", "ADMN-0100", "ADMN-0104")]
    public async Task Logins_are_created_changed_disabled_unlocked_and_dropped_with_roles_mappings_and_credentials()
    {
        var login = Id("dl");
        var credential = Id("cred");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);
            admin.Category.Key.ShouldBe("logins");

            // A credential first, to map the login to.
            await u.Category(admin, "credentials");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), credential);
            u.Fill("IDENTITY", "svc_account");
            u.Fill("SECRET", "s3cret!");
            admin.Task!.Script.ShouldBe($"CREATE CREDENTIAL [{credential}] WITH IDENTITY = N'svc_account', SECRET = N's3cret!';");
            u.Click(u.Find<TextBox>(T("Ms.ScriptPreview"))); // the script can be read and selected, not edited
            u.Find<TextBox>(T("Ms.ScriptPreview")).IsReadOnly.ShouldBeTrue();
            await u.RunForm(admin);
            admin.Objects.Select(o => o.Name).ShouldContain(credential);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !admin.IsBusy && admin.Objects.Any(o => o.Name == credential), "the credentials read again");
            u.Select(admin, credential);
            await u.Act(admin, "Properties.Title");
            u.Fill("IDENTITY", "svc_other");
            await u.RunForm(admin);
            (await Scalar($"SELECT credential_identity FROM sys.credentials WHERE name = '{credential}'")).ShouldBe("svc_other");

            // A SQL login with a policy, a default database and language, a credential, a server role and a user in shop.
            await u.Category(admin, "logins");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), login);
            u.Fill("PASSWORD", "Str0ng-Pass-1");
            await u.Tick("CHECK_POLICY", false);
            u.Pick("DEFAULT_DATABASE", "shop");
            u.Pick("DEFAULT_LANGUAGE", "Deutsch");
            u.Pick("CREDENTIAL", credential);
            h.Screenshot("mssql-admin-new-login");
            await u.Tick("dbcreator");
            await u.Tick("shop");
            admin.Task!.Script.ShouldContain($"CREATE LOGIN [{login}] WITH PASSWORD = N'Str0ng-Pass-1', DEFAULT_DATABASE = [shop], DEFAULT_LANGUAGE = [Deutsch], CHECK_EXPIRATION = OFF, CHECK_POLICY = OFF, CREDENTIAL = [{credential}];");
            await u.RunForm(admin);
            (await Scalar($"""
                SELECT CONCAT_WS('|', p.default_database_name, p.default_language_name, IS_SRVROLEMEMBER('dbcreator', p.name), c.name, l.is_policy_checked)
                FROM sys.server_principals p JOIN sys.sql_logins l ON l.principal_id = p.principal_id LEFT JOIN sys.credentials c ON c.credential_id = p.credential_id WHERE p.name = '{login}'
                """)).ShouldBe($"shop|Deutsch|1|{credential}|0");
            (await Scalar($"SELECT COUNT(*) FROM sys.database_principals WHERE sid = SUSER_SID('{login}')", "shop")).ShouldBe(1);

            // Changed: another default database, no role, no mapping, policy on, a new password, no credential.
            u.Select(admin, login);
            await u.Act(admin, "Properties.Title");
            u.Find<CheckBox>("dbcreator").IsChecked.ShouldBe(true);
            u.Find<CheckBox>("shop").IsChecked.ShouldBe(true);
            u.Pick("DEFAULT_DATABASE", "master");
            await u.Tick("dbcreator", false);
            await u.Tick("shop", false);
            await u.Tick("CHECK_POLICY");
            u.Pick("CREDENTIAL", string.Empty);
            u.Fill("PASSWORD", "An0ther-Pass-2");
            await u.RunForm(admin);
            (await Scalar($"""
                SELECT CONCAT_WS('|', p.default_database_name, IS_SRVROLEMEMBER('dbcreator', p.name), ISNULL(c.name, '-'), l.is_policy_checked)
                FROM sys.server_principals p JOIN sys.sql_logins l ON l.principal_id = p.principal_id LEFT JOIN sys.credentials c ON c.credential_id = p.credential_id WHERE p.name = '{login}'
                """)).ShouldBe("master|0|-|1");
            (await Scalar($"SELECT COUNT(*) FROM sys.database_principals WHERE sid = SUSER_SID('{login}')", "shop")).ShouldBe(0);
            await LogsIn(login, "An0ther-Pass-2");

            // Disabled and enabled again; unlocked with a new password.
            u.Select(admin, login);
            await u.Do(admin, "Design.Action.disable");
            (await Scalar($"SELECT is_disabled FROM sys.server_principals WHERE name = '{login}'")).ShouldBe(true);
            admin.Objects.Single(o => o.Name == login)["state"].ShouldBe("DISABLED");
            u.Select(admin, login);
            await u.Do(admin, "Design.Action.enable");
            (await Scalar($"SELECT is_disabled FROM sys.server_principals WHERE name = '{login}'")).ShouldBe(false);
            u.Select(admin, login);
            await u.Act(admin, "Ms.A.Unlock");
            u.Fill("PASSWORD", "Th1rd-Pass-3");
            admin.Task!.Script.ShouldBe($"ALTER LOGIN [{login}] WITH PASSWORD = N'Th1rd-Pass-3' UNLOCK;");
            await u.RunForm(admin);
            await LogsIn(login, "Th1rd-Pass-3");

            // The form copies its script, opens it in a console, and is cancelled.
            u.Select(admin, login);
            await u.Act(admin, "Properties.Title");
            u.Pick("DEFAULT_DATABASE", "shop");
            u.Click(u.Find<Button>(T("Model.CopyScript")));
            (await h.ClipboardText()).ShouldBe($"ALTER LOGIN [{login}] WITH DEFAULT_DATABASE = [shop];");
            u.Click(u.Find<Button>(T("File.OpenInConsole")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldContain($"ALTER LOGIN [{login}] WITH DEFAULT_DATABASE = [shop];");
            u.Click(u.TabHeader(h, admin));
            u.Click(u.Find<Button>(T("Common.Cancel")));
            admin.Task.ShouldBeNull();

            // A Windows login and an Entra login are written as SQL Server takes them; this server has no domain to find them in.
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), @"CONTOSO\ana");
            u.Pick(T("Accounts.Plugin"), "FROM WINDOWS");
            u.TryFind<TextBox>("PASSWORD").ShouldBeNull();
            admin.Task!.Script.ShouldStartWith(@"CREATE LOGIN [CONTOSO\ana] FROM WINDOWS WITH DEFAULT_DATABASE = [master];");
            await u.RunForm(admin, succeeds: false);
            u.Pick(T("Accounts.Plugin"), "FROM EXTERNAL PROVIDER");
            admin.Task!.Script.ShouldStartWith(@"CREATE LOGIN [CONTOSO\ana] FROM EXTERNAL PROVIDER;");
            u.Click(u.Find<Button>(T("Common.Cancel")));

            // Dropped.
            u.Select(admin, login);
            await u.Do(admin, "Design.Action.drop");
            (await Scalar($"SELECT COUNT(*) FROM sys.server_principals WHERE name = '{login}'")).ShouldBe(0);
            await u.Category(admin, "credentials");
            u.Select(admin, credential);
            await u.Do(admin, "Design.Action.drop");
            (await Scalar($"SELECT COUNT(*) FROM sys.credentials WHERE name = '{credential}'")).ShouldBe(0);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"IF SUSER_ID('{login}') IS NOT NULL DROP LOGIN [{login}]; IF EXISTS (SELECT 1 FROM sys.credentials WHERE name = '{credential}') DROP CREDENTIAL [{credential}];", "master");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0002", "ADMN-0075", "ADMN-0099", "ADMN-0100")]
    public async Task Logins_from_a_certificate_or_key_are_renamed_and_given_a_language_role_mapping_and_credential()
    {
        var cert = Id("lc");
        var key = Id("lk");
        var credential = Id("lcred");
        var login = Id("cl");
        var renamed = Id("cr");
        var sqlLogin = Id("sl");
        await ms.SqlAsync($"""
            CREATE CERTIFICATE [{cert}] ENCRYPTION BY PASSWORD = 'Cert-pass-2026' WITH SUBJECT = 'dude';
            CREATE ASYMMETRIC KEY [{key}] WITH ALGORITHM = RSA_2048 ENCRYPTION BY PASSWORD = 'Key-pass-2026';
            CREATE CREDENTIAL [{credential}] WITH IDENTITY = N'svc', SECRET = N's3cret!';
            """, "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);

            // From an asymmetric key with a credential: the credential follows the login.
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "keyed");
            u.Pick(T("Accounts.Plugin"), "FROM ASYMMETRIC KEY");
            u.Pick("ASYMMETRIC KEY", key);
            u.Pick("CREDENTIAL", credential);
            admin.Task!.Script.ShouldContain($"CREATE LOGIN [keyed] FROM ASYMMETRIC KEY [{key}];");
            admin.Task!.Script.ShouldContain($"ALTER LOGIN [keyed] WITH CREDENTIAL = [{credential}];");

            // A SQL login that must change its password on first use takes a policy and expiration with it.
            u.Pick(T("Accounts.Plugin"), "WITH PASSWORD");
            u.Fill("PASSWORD", "Str0ng-Pass-1");
            u.Pick("CREDENTIAL", string.Empty);
            await u.Tick("MUST_CHANGE");
            admin.Task!.Script.ShouldContain("WITH PASSWORD = N'Str0ng-Pass-1' MUST_CHANGE, DEFAULT_DATABASE = [master], CHECK_EXPIRATION = ON, CHECK_POLICY = ON;");
            u.Click(u.Find<Button>(T("Common.Cancel")));

            // From a certificate, made.
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), login);
            u.Pick(T("Accounts.Plugin"), "FROM CERTIFICATE");
            u.Pick("CERTIFICATE", cert);
            admin.Task!.Script.ShouldStartWith($"CREATE LOGIN [{login}] FROM CERTIFICATE [{cert}];");
            await u.RunForm(admin);
            (await Scalar($"SELECT type FROM sys.server_principals WHERE name = '{login}'")).ShouldBe("C");

            // It has no password, default database or language: renamed, given a server role and a user in shop.
            u.Select(admin, login);
            await u.Act(admin, "Properties.Title");
            u.TryFind<TextBox>("PASSWORD").ShouldBeNull();
            u.TryFind<ComboBox>("DEFAULT_LANGUAGE").ShouldBeNull();
            u.Fill(T("DataSource.Name"), renamed);
            await u.Tick("dbcreator");
            await u.Tick("shop");
            admin.Task!.Script.ShouldContain($"ALTER LOGIN [{login}] WITH NAME = [{renamed}];");
            await u.RunForm(admin);
            (await Scalar($"SELECT COUNT(*) FROM sys.server_role_members m WHERE m.role_principal_id = SUSER_ID('dbcreator') AND m.member_principal_id = SUSER_ID(N'{renamed}')")).ShouldBe(1);
            (await Scalar($"SELECT COUNT(*) FROM sys.database_principals WHERE sid = SUSER_SID('{renamed}')", "shop")).ShouldBe(1);

            // A SQL login given another language and a credential.
            await ms.SqlAsync($"CREATE LOGIN [{sqlLogin}] WITH PASSWORD = 'Str0ng-Pass-1', CHECK_POLICY = OFF, DEFAULT_LANGUAGE = British;", "master");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !admin.IsBusy && admin.Objects.Any(o => o.Name == sqlLogin), "the logins read again");
            u.Select(admin, sqlLogin);
            await u.Act(admin, "Properties.Title");
            u.PickScrolling("DEFAULT_LANGUAGE", "Deutsch");
            u.Pick("CREDENTIAL", credential);
            await u.RunForm(admin);
            (await Scalar($"""
                SELECT CONCAT_WS('|', p.default_language_name, c.name)
                FROM sys.server_principals p LEFT JOIN sys.credentials c ON c.credential_id = p.credential_id WHERE p.name = '{sqlLogin}'
                """)).ShouldBe($"Deutsch|{credential}");

            // A login without a name changes nothing.
            u.Select(admin, sqlLogin);
            await u.Act(admin, "Properties.Title");
            u.Fill(T("DataSource.Name"), string.Empty);
            admin.Task!.Statements.ShouldBeEmpty();
            u.Click(u.Find<Button>(T("Common.Cancel")));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"""
                DECLARE @drop nvarchar(300) = (SELECT N'DROP USER ' + QUOTENAME(name) FROM sys.database_principals WHERE sid = SUSER_SID(N'{renamed}'));
                IF @drop IS NOT NULL EXEC (@drop);
                """, "shop");
            await ms.SqlAsync($"""
                IF SUSER_ID('{login}') IS NOT NULL DROP LOGIN [{login}];
                IF SUSER_ID('{renamed}') IS NOT NULL DROP LOGIN [{renamed}];
                IF SUSER_ID('{sqlLogin}') IS NOT NULL DROP LOGIN [{sqlLogin}];
                DROP CERTIFICATE [{cert}];
                DROP ASYMMETRIC KEY [{key}];
                DROP CREDENTIAL [{credential}];
                """, "master");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0002", "ADMN-0013")]
    public async Task Server_roles_are_created_with_an_owner_and_members_changed_and_dropped()
    {
        var role = Id("srole");
        var login = Id("rl");
        await ms.SqlAsync($"CREATE LOGIN [{login}] WITH PASSWORD = 'Str0ng-Pass-1', CHECK_POLICY = OFF;", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);
            await u.Category(admin, "server-roles");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), role);
            u.Pick("AUTHORIZATION", "sa");
            await u.Tick(login);
            await u.RunForm(admin);
            (await Scalar($"SELECT CONCAT(IS_SRVROLEMEMBER('{role}', '{login}'), (SELECT o.name FROM sys.server_principals r JOIN sys.server_principals o ON o.principal_id = r.owning_principal_id WHERE r.name = '{role}'))"))
                .ShouldBe("1sa");
            u.Select(admin, role);
            await u.Act(admin, "Properties.Title");
            await u.Tick(login, false);
            await u.RunForm(admin);
            (await Scalar($"SELECT IS_SRVROLEMEMBER('{role}', '{login}')")).ShouldBe(0);
            u.Select(admin, "sysadmin");
            admin.Actions.Select(a => a.Label).ShouldNotContain("Design.Action.drop");
            u.Select(admin, role);
            await u.Do(admin, "Design.Action.drop");
            (await Scalar($"SELECT COUNT(*) FROM sys.server_principals WHERE name = '{role}'")).ShouldBe(0);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"IF SUSER_ID('{role}') IS NOT NULL DROP SERVER ROLE [{role}]; DROP LOGIN [{login}];", "master");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0101", "ADMN-0102", "ADMN-0013")]
    public async Task Database_users_of_every_kind_roles_application_roles_and_schemas_are_managed()
    {
        var login = Id("ul");
        var db = await ms.NewDatabaseAsync("sec", "CREATE MASTER KEY ENCRYPTION BY PASSWORD = 'Mk-Pass-2026!'; CREATE CERTIFICATE signer WITH SUBJECT = 'signer'; CREATE ASYMMETRIC KEY keyer WITH ALGORITHM = RSA_2048; CREATE TABLE dbo.t (id int);");
        await ms.SqlAsync($"CREATE LOGIN [{login}] WITH PASSWORD = 'Str0ng-Pass-1', CHECK_POLICY = OFF; EXEC sp_configure 'contained database authentication', 1; RECONFIGURE; ALTER DATABASE [{db}] SET CONTAINMENT = PARTIAL;", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);

            // A schema and a role.
            await u.Category(admin, "schemas");
            admin.Database.ShouldBe(db);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "sales");
            u.Pick("AUTHORIZATION", "dbo");
            await u.RunForm(admin);
            await u.Category(admin, "database-roles");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "readers");
            u.Pick("AUTHORIZATION", "dbo");
            await u.RunForm(admin);

            // Users for a login (owning the schema, in two roles), without a login, contained with a password, from a certificate.
            await u.Category(admin, "users");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "ana");
            u.Pick(T("Accounts.Login"), login);
            u.Pick("DEFAULT_SCHEMA", "sales");
            await u.Tick("readers");
            await u.Tick("db_datareader");
            await u.Tick("sales");
            await u.RunForm(admin);
            (await Scalar($"""
                SELECT CONCAT_WS('|', p.default_schema_name, IS_ROLEMEMBER('readers', 'ana'), IS_ROLEMEMBER('db_datareader', 'ana'), SCHEMA_NAME(s.schema_id), SUSER_SNAME(p.sid))
                FROM sys.database_principals p JOIN sys.schemas s ON s.principal_id = p.principal_id WHERE p.name = 'ana'
                """, db)).ShouldBe($"sales|1|1|sales|{login}");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "bot");
            u.Pick(T("Properties.Kind"), "WITHOUT LOGIN");
            u.Pick("DEFAULT_SCHEMA", string.Empty);
            admin.Task!.Script.ShouldBe("CREATE USER [bot] WITHOUT LOGIN;");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "contained");
            u.Pick(T("Properties.Kind"), "WITH PASSWORD");
            u.Fill("PASSWORD", "Cl0sed-Pass-7");
            u.Pick("DEFAULT_SCHEMA", "sales");
            admin.Task!.Script.ShouldBe("CREATE USER [contained] WITH PASSWORD = N'Cl0sed-Pass-7', DEFAULT_SCHEMA = [sales];");
            u.Pick("DEFAULT_SCHEMA", string.Empty);
            admin.Task!.Script.ShouldBe("CREATE USER [contained] WITH PASSWORD = N'Cl0sed-Pass-7';");
            await u.RunForm(admin);
            await LogsIn("contained", "Cl0sed-Pass-7", db);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "signed");
            u.Pick(T("Properties.Kind"), "FROM CERTIFICATE");
            u.Pick("CERTIFICATE", "signer");
            admin.Task!.Script.ShouldBe("CREATE USER [signed] FROM CERTIFICATE [signer];");
            await u.RunForm(admin);
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "keyed");
            u.Pick(T("Properties.Kind"), "FROM ASYMMETRIC KEY");
            u.Pick("ASYMMETRIC KEY", "keyer");
            admin.Task!.Script.ShouldBe("CREATE USER [keyed] FROM ASYMMETRIC KEY [keyer];");
            await u.RunForm(admin);
            (await Scalar("SELECT type FROM sys.database_principals WHERE name = 'keyed'", db)).ShouldBe("K");

            // An Entra user is written as SQL Server takes it; this server has no Entra ID to find it in.
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "ana@contoso.com");
            u.Pick(T("Properties.Kind"), "FROM EXTERNAL PROVIDER");
            u.Pick("DEFAULT_SCHEMA", "sales");
            admin.Task!.Script.ShouldBe("CREATE USER [ana@contoso.com] FROM EXTERNAL PROVIDER WITH DEFAULT_SCHEMA = [sales];");
            u.Click(u.Find<Button>(T("Common.Cancel")));

            // A user for a login mapped to another login.
            u.Select(admin, "ana");
            await u.Act(admin, "Properties.Title");
            u.Pick(T("Accounts.Login"), "sa");
            admin.Task!.Script.ShouldContain("ALTER USER [ana] WITH LOGIN = [sa];");
            u.Click(u.Find<Button>(T("Common.Cancel")));
            (await Scalar("SELECT CONCAT((SELECT CONCAT(type, authentication_type) FROM sys.database_principals WHERE name = 'bot'), (SELECT CONCAT(type, authentication_type) FROM sys.database_principals WHERE name = 'contained'), (SELECT CONCAT(type, authentication_type) FROM sys.database_principals WHERE name = 'signed'))", db))
                .ShouldBe("S0S2C0");

            // Changed: renamed, back to dbo, out of a role, the schema given back; a contained user's password.
            u.Select(admin, "ana");
            await u.Act(admin, "Properties.Title");
            u.Fill(T("DataSource.Name"), "anna");
            u.Pick("DEFAULT_SCHEMA", "dbo");
            await u.Tick("readers", false);
            await u.Tick("sales", false);
            await u.RunForm(admin);
            (await Scalar("SELECT CONCAT_WS('|', default_schema_name, IS_ROLEMEMBER('readers', 'anna'), (SELECT USER_NAME(principal_id) FROM sys.schemas WHERE name = 'sales')) FROM sys.database_principals WHERE name = 'anna'", db))
                .ShouldBe("dbo|0|dbo");
            u.Select(admin, "contained");
            await u.Act(admin, "Properties.Title");
            u.Fill("PASSWORD", "N3w-Secret-9");
            await u.RunForm(admin);
            await LogsIn("contained", "N3w-Secret-9", db);

            // The role gets a member; the schema a new owner.
            await u.Category(admin, "database-roles");
            u.Select(admin, "readers");
            await u.Act(admin, "Properties.Title");
            await u.Tick("bot");
            await u.RunForm(admin);
            (await Scalar("SELECT IS_ROLEMEMBER('readers', 'bot')", db)).ShouldBe(1);
            u.Select(admin, "db_owner");
            admin.Actions.Select(a => a.Label).ShouldNotContain("Design.Action.drop");
            await u.Category(admin, "schemas");
            u.Select(admin, "sales");
            await u.Act(admin, "Ms.A.Owner");
            u.Pick("AUTHORIZATION", "bot");
            await u.RunForm(admin);
            (await Scalar("SELECT USER_NAME(principal_id) FROM sys.schemas WHERE name = 'sales'", db)).ShouldBe("bot");

            // An application role, activated by a client with its password, then renamed with a new password.
            await u.Category(admin, "application-roles");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "reporting");
            u.Fill("PASSWORD", "App-Role-Pass1");
            u.Pick("DEFAULT_SCHEMA", "sales");
            await u.RunForm(admin);
            await ActivatesApplicationRole(db, "reporting", "App-Role-Pass1");
            u.Select(admin, "reporting");
            await u.Act(admin, "Properties.Title");
            u.Fill(T("DataSource.Name"), "reports");
            u.Fill("PASSWORD", "App-Role-Pass2");
            u.Pick("DEFAULT_SCHEMA", "dbo");
            await u.RunForm(admin);
            await ActivatesApplicationRole(db, "reports", "App-Role-Pass2");
            (await Scalar("SELECT default_schema_name FROM sys.database_principals WHERE name = 'reports'", db)).ShouldBe("dbo");
            u.Select(admin, "reports");
            await u.Do(admin, "Design.Action.drop");

            // Dropped: a user, a role (emptied first), a schema.
            await u.Category(admin, "database-roles");
            u.Select(admin, "readers");
            await u.Act(admin, "Properties.Title");
            await u.Tick("bot", false);
            await u.RunForm(admin);
            u.Select(admin, "readers");
            await u.Do(admin, "Design.Action.drop");
            await u.Category(admin, "schemas");
            u.Select(admin, "sales");
            await u.Do(admin, "Design.Action.drop");
            await u.Category(admin, "users");
            u.Select(admin, "signed");
            await u.Do(admin, "Design.Action.drop");
            (await Scalar("SELECT CONCAT(USER_ID('signed'), '|', DATABASE_PRINCIPAL_ID('readers'), '|', SCHEMA_ID('sales'), '|', USER_ID('reports'))", db)).ShouldBe("|||");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
            await ms.SqlAsync($"DROP LOGIN [{login}];", "master");
        }
    }

    private async Task ActivatesApplicationRole(string db, string role, string password)
    {
        await using var connection = new SqlConnection(ms.ConnectionString(db));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new SqlCommand($"EXEC sp_setapprole '{role}', '{password}'; SELECT USER_NAME();", connection);
        (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)).ShouldBe(role);
    }

    private async Task LogsIn(string login, string password, string database = "master")
    {
        await using var connection = new SqlConnection($"Server={ms.Host},{ms.Port};User ID={login};Password={password};Database={database};Pooling=false;Encrypt=Optional;TrustServerCertificate=true");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
    }
}
