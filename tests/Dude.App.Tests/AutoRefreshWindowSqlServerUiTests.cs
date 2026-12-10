using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>SQL Server's Activity Monitor stops refreshing when its window closes (also on exit).</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class AutoRefreshWindowSqlServerUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("MONI-0081")]
    public async Task The_activity_monitor_stops_refreshing_when_its_window_closes()
    {
        var (h, _, _) = Open();
        using (h)
        {
            var source = h.Services.DataSources.All.Single(s => s.Name == "Ms");
            var windows = h.ViewModel.Windows.ShouldNotBeNull();
            h.ViewModel.NewWindow(); // as File › New window does: the window is shown, its tabs build their views
            var second = windows.Windows[^1];
            var other = (MainWindowViewModel)second.DataContext!;
            var monitor = new ActivityMonitorViewModel(h.Services, source) { Interval = MonitorDocument.Intervals[0] };
            other.Factory.Show(monitor);
            Harness.Pump(); // its view, on screen, starts the refreshes
            await Until(() => monitor.Tiles[0].History.Count >= 2, "two refreshes", 60);

            second.Close();
            monitor.AutoRefresh.ShouldBeFalse();
            await Until(() => !monitor.IsBusy, "the last refresh");
            var samples = monitor.Tiles[0].History.Count;
            var until = DateTime.UtcNow.AddSeconds(4); // four intervals, the dispatcher running
            await Until(() => DateTime.UtcNow >= until, "four seconds", 30);
            monitor.Tiles[0].History.Count.ShouldBe(samples);
        }
    }
}
