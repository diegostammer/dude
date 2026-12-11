using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>The reports tab before any report ran, a choice cleared, and its view with another document.</summary>
public class ReportsEdgeTests
{
    [AvaloniaFact]
    public async Task Nothing_ran_exports_and_prints_nothing()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var reports = new ReportsViewModel(h.Services, source);
        reports.HasRun.ShouldBeFalse();
        await reports.ExportHtmlCommand.ExecuteAsync(null);
        await reports.ExportCsvCommand.ExecuteAsync(null);
        await reports.PrintCommand.ExecuteAsync(null);
        reports.Status.ShouldBeNull();

        // A standard report has no parameters; no report chosen has none either.
        reports.SelectedReport = new ReportEntry("Server", "Plain");
        reports.Parameters.ShouldBeEmpty();
        reports.SelectedReport = null;
        reports.Parameters.ShouldBeEmpty();

        ViewAttach.Cycle(h, () => new ReportsView(), "not a document");
    }
}
