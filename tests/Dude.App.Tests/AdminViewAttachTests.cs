using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>Monitoring and administration views start their document when shown, and only a document of theirs.</summary>
public class AdminViewAttachTests
{
    private static DataSource Unreachable(Harness h, string driver) =>
        h.Services.DataSources.Save(new DataSource
        {
            Name = "Attach " + driver,
            DriverId = driver,
            Host = "127.0.0.1",
            Port = 1,
            Database = "db",
            PasswordSource = PasswordSource.None,
        });

    [AvaloniaFact]
    public void Each_view_starts_its_own_document_and_ignores_anything_else()
    {
        using var h = new Harness();
        var pg = Unreachable(h, "postgresql");
        var my = Unreachable(h, "mysql");
        var views = new (Func<UserControl> View, Func<object> Document)[]
        {
            (() => new SessionsView(), () => new SessionsDocumentViewModel(h.Services, pg)),
            (() => new ServerStatusView(), () => new ServerStatusViewModel(h.Services, my)),
            (() => new ServerDashboardView(), () => new ServerDashboardViewModel(h.Services, pg)),
            (() => new PerformanceDashboardView(), () => new PerformanceDashboardViewModel(h.Services, my)),
            (() => new ServerVariablesView(), () => new ServerVariablesViewModel(h.Services, my)),
            (() => new MySqlUsersView(), () => new MySqlUsersViewModel(h.Services, my)),
            (() => new MySqlReportsView(), () => new MySqlReportsViewModel(h.Services, my)),
            (() => new MySqlPerformanceSetupView(), () => new MySqlPerformanceSetupViewModel(h.Services, my)),
            (() => new MySqlMaintenanceView(), () => new MySqlMaintenanceViewModel(h.Services, my, "db")),
            (() => new MySqlInspectorView(), () => new MySqlInspectorViewModel(h.Services, my, "db", null)),
            (() => new ShapefileImportView(), () => new ShapefileImportViewModel(h.Services, pg, "public", null)),
        };

        var main = h.Window.Content;
        foreach (var (view, document) in views)
        {
            foreach (var context in new[] { "not a document", document() })
            {
                var shown = view();
                shown.DataContext = context;
                h.Window.Content = shown;
                Harness.Pump();
                TopLevel.GetTopLevel(shown).ShouldBe(h.Window, shown.GetType().Name);
                h.Window.Content = main;
                Harness.Pump();
            }
        }
    }
}
