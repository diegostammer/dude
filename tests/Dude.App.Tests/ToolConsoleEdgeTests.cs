using Avalonia.Headless.XUnit;
using Dude.Core.Connections;
using Dude.Core.Notifications;

namespace Dude.App.Tests;

/// <summary>
/// Debugging and inspecting what a query console holds at the edges: no console active, a call of a routine the
/// server does not have, and a server that does not answer.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class ToolConsoleEdgeTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("DBUG-0012", "CODE-0057")]
    public async Task Debugging_and_inspecting_a_console_report_what_stands_in_the_way()
    {
        using var h = new Harness();
        bool Posted(NotificationSeverity severity) => h.Services.Notifications.History.Any(n => n.Severity == severity);

        // No console active: nothing to debug or inspect.
        await h.ViewModel.DebugFromConsoleAsync();
        await h.ViewModel.InspectConsoleAsync();
        h.Services.Notifications.History.ShouldBeEmpty();

        // A call of a routine the server does not have.
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        console.Text = "SELECT no_such_routine(1);";
        await h.ViewModel.DebugFromConsoleAsync();
        Posted(NotificationSeverity.Warning).ShouldBeTrue();

        // An empty console has no statement and calls nothing.
        console.Text = string.Empty;
        console.CurrentStatement.ShouldBeNull();
        await h.ViewModel.DebugFromConsoleAsync();
        h.Services.Notifications.History.Count(n => n.Severity == NotificationSeverity.Warning).ShouldBe(2);
        console.Text = "SELECT no_such_routine(1);";

        // A server that does not answer: debugging and inspecting say why.
        var gone = h.Services.DataSources.Save(new DataSource { Name = "Gone", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var lost = h.ViewModel.OpenConsole(gone);
        lost.Text = "SELECT f(1);";
        await h.ViewModel.DebugFromConsoleAsync();
        await h.ViewModel.InspectConsoleAsync();
        h.Services.Notifications.History.Count(n => n.Severity == NotificationSeverity.Error).ShouldBe(2);
        await h.Services.Connections.DisconnectAllAsync();
    }
}
