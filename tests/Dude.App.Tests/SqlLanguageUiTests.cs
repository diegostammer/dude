using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>SQL language services in the console: newer PostgreSQL syntax in completion, and inspections with a fix.</summary>
[Collection(PostgresUiCollection.Name)]
public class SqlLanguageUiTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("CODE-0120")]
    public async Task Selecting_a_procedure_is_flagged_and_fixed_with_CALL()
    {
        var schema = $"insp_{Guid.NewGuid():N}"[..13];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE PROCEDURE {schema}.tidy() LANGUAGE sql AS 'SELECT 1';");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = pg.Add(h);
            await u.ExpandSource(h, "Shop");
            var console = h.ViewModel.OpenConsole(source);
            u.Write(h, console, $"SELECT {schema}.tidy();");
            u.RunFromPalette(T("Cmd.InspectScript"));
            await Until(() => h.ViewModel.Toasts.Any(t => t.Message == T("Inspect.SelectProcedure").Replace("{0}", "tidy", StringComparison.Ordinal)), "the warning");
            h.Screenshot("inspection");
            u.Click(u.Find<Button>(T("Inspect.UseCall")));
            console.Text.ShouldBe($"CALL {schema}.tidy();");
            u.RunFromPalette(T("Cmd.InspectScript"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Inspect.None")), "the all-clear");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("CODE-0129")]
    public void PostgreSQL_19_syntax_is_completed_in_the_console()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "INSERT INTO sales.notes (id) VALUES (1) ON CONFLICT (id) DO ");
        u.Press(PhysicalKey.Space, RawInputModifiers.Control);
        u.TryFind<TextBlock>("SELECT").ShouldNotBeNull("DO SELECT is offered");
        u.TryFind<TextBlock>("NOTHING").ShouldNotBeNull();
        u.Press(PhysicalKey.Escape);
        u.Write(h, console, "WAIT FOR ");
        u.Press(PhysicalKey.Space, RawInputModifiers.Control);
        u.TryFind<TextBlock>("LSN").ShouldNotBeNull("WAIT FOR LSN is offered");
        u.Press(PhysicalKey.Escape);
    }
}
