using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.Tests;

/// <summary>Activity Monitor's commands with nothing selected or nobody listening, and its view with another document.</summary>
public class ActivityMonitorEdgeTests
{
    [AvaloniaFact]
    public async Task Nothing_selected_or_nobody_listening_does_nothing()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var monitor = new ActivityMonitorViewModel(h.Services, source);

        // The buttons are disabled with nothing selected; the commands then do nothing.
        await monitor.LivePlanCommand.ExecuteAsync(null);
        await monitor.ShowPlanCommand.ExecuteAsync(null);
        monitor.CopyQuery();
        monitor.IsBusy.ShouldBeFalse();
        monitor.Status.ShouldBeNull();

        // A selected query with no clipboard to copy it to.
        monitor.SelectedQuery = new ExpensiveListRow(new ExpensiveRow("select 1", "db", 1, 1, 1, 1, 1, 1, 1, "0x01"));
        monitor.CopyQuery();

        ViewAttach.Cycle(h, () => new ActivityMonitorView(), "not a document", monitor);
    }
}
