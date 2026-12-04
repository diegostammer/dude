using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Npgsql;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>PostgreSQL administration from the explorer, as a user does it: roles, privileges, passwords, maintenance, health checks.</summary>
[Collection(PostgresUiCollection.Name)]
public class AdminUiTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private async Task<object?> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(ExplorerUiTests.Connection(pg));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    [Feature("ADMN-0047", "ADMN-0071", "ADMN-0074")]
    public async Task Roles_are_created_given_attributes_passwords_and_memberships_and_dropped()
    {
        var role = Unique("role");
        var group = Unique("grp");
        await ExplorerUiTests.Sql(pg, $"CREATE ROLE {group}");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Explorer.ManageRoles"));
            var roles = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RolesViewModel>();
            await Until(() => roles.Roles.Count > 0 && !roles.IsBusy, "the roles");
            roles.Roles.Select(r => r.Name).ShouldContain("dude");

            u.Click(u.Find<Button>(T("Roles.New")));
            u.Answer(role);
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => roles.Selected?.Name == role, "the new role");

            u.Check(T("Roles.Login"));
            u.Check(T("Roles.CreateDb"));
            u.Check(T("Roles.CreateRole"));
            u.Check(T("Roles.Replication"));
            u.Check(T("Roles.Inherit"), false);
            u.TypeInto(u.Find<TextBox>(T("Roles.ConnectionLimit")), "5");
            u.TypeInto(u.Find<TextBox>(T("Roles.ValidUntil")), "2031-01-01");
            u.TypeInto(u.Find<TextBox>(T("Roles.Password")), "s3cret");
            u.Check(group);
            roles.Preview.ShouldContain($"ALTER ROLE {role} WITH LOGIN CREATEDB CREATEROLE REPLICATION NOINHERIT CONNECTION LIMIT 5 VALID UNTIL '2031-01-01' PASSWORD '…';");
            roles.Preview.ShouldContain($"GRANT {group} TO {role};");
            h.Screenshot("admin-roles");
            u.Click(u.Find<Button>(T("Roles.Save")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => roles.Status == string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Admin.Done"), 2), "the save");
            (await Scalar($"SELECT rolcanlogin AND rolcreatedb AND rolcreaterole AND rolreplication AND NOT rolinherit AND rolconnlimit = 5 FROM pg_roles WHERE rolname = '{role}'")).ShouldBe(true);
            (await Scalar($"SELECT pg_has_role('{role}', '{group}', 'MEMBER')")).ShouldBe(true);

            // Superuser on and back off; leave the group; nothing to save says so.
            await Until(() => roles.Selected?.Name == role, "the role again");
            u.Check(T("Roles.Superuser"));
            u.Check(group, false);
            roles.Preview.ShouldContain($"REVOKE {group} FROM {role};");
            u.Click(u.Find<Button>(T("Roles.Save")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => roles.Status == string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Admin.Done"), 2), "the second save");
            (await Scalar($"SELECT rolsuper FROM pg_roles WHERE rolname = '{role}'")).ShouldBe(true);
            await Until(() => roles.Selected?.Name == role, "the role again");
            u.Click(u.Find<Button>(T("Roles.Save")));
            roles.Status.ShouldBe(T("Admin.NoChanges"));
            u.TypeInto(u.Find<TextBox>(T("Roles.ValidUntil")), string.Empty);
            roles.Preview.ShouldContain("VALID UNTIL 'infinity'");

            // A refresh reloads; drop asks first.
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !roles.IsBusy, "the refresh");
            u.Click(u.Find<TextBlock>(role));
            u.Click(u.Find<Button>(T("Roles.Drop")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => roles.Roles.All(r => r.Name != role), "the dropped role");
            (await Scalar($"SELECT count(*) FROM pg_roles WHERE rolname = '{role}'")).ShouldBe(0L);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP ROLE IF EXISTS {role}; DROP ROLE {group};");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0014", "ADMN-0015")]
    public async Task Privileges_of_tables_schemas_routines_sequences_and_databases_are_granted_and_revoked()
    {
        var schema = Unique("grants");
        var reader = Unique("reader");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE ROLE {reader};
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.ledger (id serial PRIMARY KEY);
            CREATE FUNCTION {schema}.answer() RETURNS int LANGUAGE sql AS 'SELECT 42';
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("ledger"), T("Explorer.Privileges"));
            var grants = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<PrivilegesViewModel>();
            await Until(() => grants.Roles.Count > 0 && !grants.IsBusy, "the privileges");
            grants.Grantees.Select(g => g.Grantee).ShouldContain("dude", "the owner has every privilege");

            u.Pick(T("Grants.Grantee"), reader);
            u.Click(u.Find<Button>(T("Grants.Add")));
            var row = grants.Grantees.Single(g => g.Grantee == reader);
            var rowView = h.Window.GetVisualDescendants().OfType<TextBlock>().Last(t => t.Text == reader).GetVisualParent<Avalonia.Visual>()!;
            u.Click(rowView.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "SELECT"));
            u.Click(rowView.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "INSERT"));
            u.Click(rowView.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == T("Grants.GrantOption")));
            h.Screenshot("admin-privileges");
            u.Click(u.Find<Button>(T("Grants.Save")));
            h.ViewModel.Confirm.Message.ShouldContain($"GRANT SELECT, INSERT ON TABLE {schema}.ledger TO {reader} WITH GRANT OPTION;");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !grants.IsBusy && grants.Grantees.Any(g => g.Grantee == reader && g.WasGrantable), "the grant");
            (await Scalar($"SELECT has_table_privilege('{reader}', '{schema}.ledger', 'INSERT WITH GRANT OPTION')")).ShouldBe(true);

            // Revoke one privilege and the grant option.
            rowView = h.Window.GetVisualDescendants().OfType<TextBlock>().Last(t => t.Text == reader).GetVisualParent<Avalonia.Visual>()!;
            u.Click(rowView.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == "INSERT"));
            u.Click(rowView.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == T("Grants.GrantOption")));
            u.Click(u.Find<Button>(T("Grants.Save")));
            h.ViewModel.Confirm.Message.ShouldContain($"REVOKE INSERT ON TABLE {schema}.ledger FROM {reader};");
            h.ViewModel.Confirm.Message.ShouldContain($"REVOKE GRANT OPTION FOR SELECT ON TABLE {schema}.ledger FROM {reader};");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !grants.IsBusy && grants.Grantees.Any(g => g.Grantee == reader && !g.WasGrantable), "the revoke");
            (await Scalar($"SELECT has_table_privilege('{reader}', '{schema}.ledger', 'SELECT') AND NOT has_table_privilege('{reader}', '{schema}.ledger', 'INSERT')")).ShouldBe(true);
            u.Click(u.Find<Button>(T("Grants.Save")));
            grants.Status.ShouldBe(T("Admin.NoChanges"));
            u.Click(u.Find<Button>(T("Monitor.Refresh")));

            // A schema, a function, a sequence and the database have their own privileges.
            foreach (var (row2, privilege, check) in new[]
            {
                (schema, "USAGE", $"has_schema_privilege('{reader}', '{schema}', 'USAGE')"),
                ("answer", "EXECUTE", $"has_function_privilege('{reader}', '{schema}.answer()', 'EXECUTE')"),
                ("ledger_id_seq", "USAGE", $"has_sequence_privilege('{reader}', '{schema}.ledger_id_seq', 'USAGE')"),
                (T("Explorer.CurrentDatabase"), "CREATE", $"has_database_privilege('{reader}', 'shop', 'CREATE')"),
            })
            {
                u.Open(schema);
                if (row2 == "answer")
                {
                    u.Open(T("Explorer.Functions"));
                }
                else if (row2 == "ledger_id_seq")
                {
                    u.Open(T("Explorer.Sequences"));
                }

                u.ChooseFromMenu(u.TreeRow(row2), T("Explorer.Privileges"));
                var other = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<PrivilegesViewModel>();
                await Until(() => other.Roles.Count > 0 && !other.IsBusy, "the privileges of " + row2);
                u.Pick(T("Grants.Grantee"), reader);
                u.Click(u.Find<Button>(T("Grants.Add")));
                var view = h.Window.GetVisualDescendants().OfType<TextBlock>().Last(t => t.Text == reader && t.IsEffectivelyVisible).GetVisualParent<Avalonia.Visual>()!;
                u.Click(view.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Content as string == privilege));
                u.Click(u.Find<Button>(T("Grants.Save")));
                u.Click(u.Find<Button>("ConfirmYes"));
                await Until(() => !other.IsBusy && other.Grantees.Any(g => g.Grantee == reader && g.Privileges.Any(p => p.WasGranted)), "the grant on " + row2);
                (await Scalar("SELECT " + check)).ShouldBe(true);
            }
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"REVOKE ALL ON DATABASE shop FROM {reader}; DROP SCHEMA {schema} CASCADE; DROP ROLE {reader};");
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0025", "ADMN-0149", "MONI-0121", "EXPL-0149", "EXPL-0150", "EXPL-0222", "EXPL-0068", "MONI-0017")]
    public async Task Passwords_maintenance_health_checks_object_lists_and_column_usages()
    {
        var schema = Unique("adm");
        var login = Unique("login");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE ROLE {login} LOGIN PASSWORD 'old-pass';
            GRANT CONNECT ON DATABASE shop TO {login};
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.parent (id int PRIMARY KEY, code text);
            CREATE TABLE {schema}.child (parent_id int REFERENCES {schema}.parent, note text);
            CREATE TABLE {schema}.nokey (x int);
            CREATE INDEX twin_a ON {schema}.nokey (x);
            CREATE INDEX twin_b ON {schema}.nokey (x);
            CREATE VIEW {schema}.parents AS SELECT id, code FROM {schema}.parent;
            COMMENT ON TABLE {schema}.parent IS 'the parents';
            INSERT INTO {schema}.parent VALUES (1, 'a');
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var shop = pg.Add(h);
            var mine = h.Services.DataSources.Save(shop with { Id = Guid.NewGuid(), Name = "Mine", User = login });
            h.Services.Secrets.Set(mine.SecretKey, "old-pass");

            // Change my own password: asked twice; a mismatch changes nothing.
            await u.ExpandSource(h, "Mine");
            u.Click(u.Find<Button>(T("Explorer.CollapseAll")));
            u.ChooseFromSubmenu(u.TreeRow("Mine"), T("Explorer.AdminMenu"), T("Explorer.ChangePassword"));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the new password");
            u.Answer("new-pass");
            await Until(() => h.ViewModel.Prompt.IsOpen, "the repeated password");
            u.Answer("typo");
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Explorer.PasswordsDiffer")), "the mismatch");
            u.ChooseFromSubmenu(u.TreeRow("Mine"), T("Explorer.AdminMenu"), T("Explorer.ChangePassword"));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the new password");
            u.Answer("new-pass");
            await Until(() => h.ViewModel.Prompt.IsOpen, "the repeated password");
            u.Answer("new-pass");
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == Dude.App.Localization.Loc.Instance.Format("Explorer.PasswordChanged", "Mine")), "the change");
            h.Services.Secrets.Get(mine.SecretKey).ShouldBe("new-pass");
            await using (var check = new NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Username={login};Password=new-pass;Database=shop;Pooling=false"))
            {
                await check.OpenAsync(TestContext.Current.CancellationToken);
            }

            // Maintenance of a table and of the database shows the statement first.
            var node = await u.ExpandSource(h, "Shop");
            u.Click(u.TreeRow("Shop"));
            h.ViewModel.Factory.Properties.Rows.ShouldContain(r => r.Name == T("Properties.LoadTime"));
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            foreach (var operation in new[] { "VACUUM", "VACUUM FULL", "VACUUM ANALYZE", "ANALYZE", "REINDEX" })
            {
                u.ChooseFromSubmenu(u.TreeRow("parent"), T("Explorer.Maintenance"), operation);
                h.ViewModel.Confirm.Message.ShouldContain(operation == "REINDEX" ? $"REINDEX TABLE {schema}.parent;" : $"{operation} {schema}.parent;");
                u.Click(u.Find<Button>("ConfirmYes"));
                await Until(() => node is { IsLoading: false, Model: not null } && !h.ViewModel.Factory.Explorer.MaintainCommand.IsRunning
                    && h.Services.Notifications.History.Any(n => n.Message.StartsWith(operation, StringComparison.Ordinal)), operation);
                u.Open(schema);
                u.Open(T("Explorer.Tables"));
            }

            foreach (var operation in new[] { "VACUUM", "ANALYZE", "REINDEX" })
            {
                for (var attempt = 0; attempt < 3 && !h.ViewModel.Confirm.IsOpen; attempt++)
                {
                    // Nested headless pop-ups sometimes swallow the first click; a user would click again.
                    for (var close = 0; close < 3; close++)
                    {
                        u.Press(PhysicalKey.Escape);
                    }

                    u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Explorer.DatabaseMaintenance"), operation);
                }

                h.ViewModel.Confirm.Message.ShouldContain(operation == "REINDEX" ? "REINDEX DATABASE shop;" : $"{operation};");
                u.Click(u.Find<Button>(operation == "ANALYZE" ? "ConfirmNo" : "ConfirmYes"));
                await Until(() => !h.ViewModel.Factory.Explorer.MaintainCommand.IsRunning, operation + " to finish");
            }

            await Until(() => h.Services.Notifications.History.Any(n => n.Message == "REINDEX DATABASE shop;"), "the database reindex");

            // Health checks find the table without a key, the unindexed foreign key and the duplicate indexes.
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Explorer.HealthChecks"));
            var health = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<HealthViewModel>();
            await Until(() => !health.IsBusy && health.Status is not null, "the health checks");
            health.Findings.ShouldContain(f => f.Check == T("Health.NoPrimaryKey") && f.Object == $"{schema}.nokey");
            health.Findings.ShouldContain(f => f.Check == T("Health.UnindexedForeignKey") && f.Object == $"{schema}.child");
            health.Findings.ShouldContain(f => f.Check == T("Health.DuplicateIndex") && f.Detail == "twin_a, twin_b");
            health.Findings.ShouldContain(f => f.Check == T("Health.UnusedIndex") && f.Detail == "twin_a");
            h.Screenshot("admin-health");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !health.IsBusy, "the second check");
            u.Click(u.Find<TextBlock>($"{schema}.nokey"));

            // The object list of a schema: filter, hide columns, sort; the database list of the data source.
            u.ChooseFromMenu(u.TreeRow(schema), T("Explorer.ListObjects"));
            var list = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ObjectListViewModel>();
            list.Items.Select(i => i.Name).ShouldBe(["child", "nokey", "parent", "parents"], ignoreOrder: true);
            u.TypeInto(T("Objects.Filter"), "parent");
            list.Items.Select(i => i.Name).ShouldBe(["parent", "parents"], ignoreOrder: true);
            u.TypeInto(T("Objects.Filter"), "the parents");
            list.Items.ShouldHaveSingleItem().Name.ShouldBe("parent");
            u.TypeInto(T("Objects.Filter"), string.Empty);
            var grid = h.Window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "ObjectsGrid");
            foreach (var (key, column) in new[] { ("Properties.Rows", 2), ("Properties.Size", 3), ("Properties.Owner", 4), ("DataSource.Comment", 5) })
            {
                u.Check(T(key), false);
                grid.Columns[column].IsVisible.ShouldBeFalse();
                u.Check(T(key));
            }

            u.Click(grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(c => c.Content as string == T("Properties.Name")));
            h.Screenshot("admin-object-list");
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.ListObjects"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ObjectListViewModel>().Items.Select(i => i.Name).ShouldContain("shop");

            // Where a column is used: the foreign key pointing at it, the view reading it, the console statements naming it.
            var console = h.ViewModel.OpenConsole(node.Source, $"SELECT id FROM {schema}.parent;");
            await console.RunScriptAsync();
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Open("parent");
            u.Open(T("Explorer.Columns"));
            u.ChooseFromMenu(u.TreeRow("id"), T("Explorer.Usages"));
            var usages = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ColumnUsagesViewModel>();
            await Until(() => !usages.IsBusy && usages.Status is not null, "the usages");
            usages.Usages.ShouldContain(x => x.Kind == T("Explorer.ForeignKeys") && x.Where == $"{schema}.child");
            usages.Usages.ShouldContain(x => x.Kind == T("Explorer.Views") && x.Where == $"{schema}.parents");
            usages.Usages.ShouldContain(x => x.Kind == T("Usages.History") && x.Detail.Contains($"{schema}.parent", StringComparison.Ordinal));
            u.Click(h.Window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "UsagesGrid").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == $"{schema}.parents"));
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE; REVOKE CONNECT ON DATABASE shop FROM {login}; DROP ROLE {login};");
        }
    }
}
