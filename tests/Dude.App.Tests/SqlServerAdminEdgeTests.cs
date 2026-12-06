using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edges of the SQL Server administration tabs that their E2E tests do not reach: categories and actions asked for
/// before or after a tab loaded, server errors of actions, tools and forms, forms with work of their own, and the
/// DacFx licence declined.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerAdminEdgeTests(SqlServerUi ms)
{
    private static async Task Loaded(MsAdminViewModel admin, string what)
    {
        await Until(() => admin.Major > 0 && !admin.IsBusy, what);
        admin.StatusIsError.ShouldBeFalse(admin.Status);
    }

    [AvaloniaFact]
    public async Task Categories_and_actions_asked_for_before_or_after_the_tab_loaded_are_shown()
    {
        using var h = new Harness();
        var source = ms.Add(h, database: "master");

        // Asked before the first load: the load shows the category, on an engine edition already known.
        var admin = new MsAdminViewModel(h.Services, source) { EngineEdition = 3 };
        admin.Open("credentials", null, null);
        admin.EnsureStarted();
        await Until(() => admin.Category.Key == "credentials" && admin.Major > 0 && !admin.IsBusy, "the asked category");
        admin.EngineEdition.ShouldBe(3);

        // After the load: an unknown category reloads the one shown; a row or an action that is not there starts nothing.
        admin.Open("no-such-category", null, null);
        await Loaded(admin, "the reload");
        admin.Category.Key.ShouldBe("credentials");
        admin.Open("logins", "no-such-login", "Properties.Title");
        await Until(() => admin.Category.Key == "logins" && !admin.IsBusy, "the logins");
        admin.Task.ShouldBeNull();
        admin.Open("logins", "sa", "no-such-action");
        await Loaded(admin, "the logins again");
        admin.Selected!.Name.ShouldBe("sa");
        admin.Task.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Server_errors_of_actions_tools_and_forms_are_shown_and_forms_run_their_own_work()
    {
        using var h = new Harness();
        var source = ms.Add(h, database: "master");
        var admin = new MsAdminViewModel(h.Services, source, category: "logins");
        admin.EnsureStarted();
        await Loaded(admin, "the logins");
        admin.Selected = admin.Objects.First(o => o.Name == "sa");

        // An action's and a tool's query that the server refuses.
        await admin.Act(new MsAction("Properties.Title") { Query = (_, _) => "SELECT * FROM no_such_table" });
        admin.StatusIsError.ShouldBeTrue();
        admin.Status.ShouldNotBeNull().ShouldContain("no_such_table");
        await admin.UseTool(new MsTool("Properties.Title") { Query = _ => "SELECT * FROM no_such_view" });
        admin.StatusIsError.ShouldBeTrue();
        admin.Status.ShouldNotBeNull().ShouldContain("no_such_view");

        // An action that opens another tab for an object named by the action.
        (string Kind, string? Database, string Name)? opened = null;
        admin.OpenRequested += (_, request) => opened = request;
        await admin.Act(new MsAction("Properties.Title") { Opens = "permissions", OpensName = r => r.Name + "!" });
        opened.ShouldBe(("permissions", null, "sa!"));

        // A query form in a database of its own, and one in master.
        admin.Task = new MsTask("query", "msdb", _ => ["SELECT DB_NAME()"]) { IsQuery = true };
        await admin.RunTask();
        admin.Results.Rows.Single()[0].ShouldBe("msdb");
        admin.Task = new MsTask("query", null, _ => ["SELECT DB_NAME()"]) { IsQuery = true };
        await admin.RunTask();
        admin.Results.Rows.Single()[0].ShouldBe("master");

        // A form with something to do after its statements ran.
        var after = false;
        admin.Task = new MsTask("after", null, _ => ["SELECT 1"]) { After = () => { after = true; return Task.CompletedTask; } };
        await admin.RunTask();
        after.ShouldBeTrue();
        admin.Task.ShouldBeNull();

        // A form with work of its own: declined, then failing.
        var worked = false;
        admin.Confirm = (_, _) => Task.FromResult(false);
        admin.Task = new MsTask("work", null, _ => ["-- work"]) { Execute = _ => { worked = true; return Task.CompletedTask; } };
        await admin.RunTask();
        worked.ShouldBeFalse();
        admin.Task.ShouldNotBeNull();
        admin.Confirm = (_, _) => Task.FromResult(true);
        admin.Task = new MsTask("work", null, _ => ["-- work"]) { Execute = _ => throw new IOException("the file is gone") };
        await admin.RunTask();
        admin.Status.ShouldBe("the file is gone");
        admin.StatusIsError.ShouldBeTrue();
        admin.IsBusy.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Sql_server_tools_need_dacfx_and_its_licence_declined_stops_them()
    {
        using var h = new Harness();
        var kept = SqlServerTools.Library;
        try
        {
            SqlServerTools.Library = new DacFxLibrary(Path.Combine(h.Root, "no-dacfx"), useBundled: false);
            h.Services.ConfirmAction = null;
            (await SqlServerTools.ReadyAsync(h.Services)).ShouldBeFalse("nobody can accept the licence");
            h.Services.ConfirmAction = (_, _) => Task.FromResult(false);
            (await SqlServerTools.ReadyAsync(h.Services)).ShouldBeFalse("the licence was declined");
        }
        finally
        {
            SqlServerTools.Library = kept;
        }
    }
}
