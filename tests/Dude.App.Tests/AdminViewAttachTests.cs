using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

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
            (() => new RolesView(), () => new RolesViewModel(h.Services, pg)),
            (() => new PrivilegesView(), () => new PrivilegesViewModel(h.Services, pg, "Table", ["db", "public", "t"])),
            (() => new HealthView(), () => new HealthViewModel(h.Services, pg)),
            (() => new ColumnUsagesView(), () => new ColumnUsagesViewModel(h.Services, pg, ["db", "public", "t", "c"], null)),
            (() => new ConnectionDiagnosticsView(), () => new ConnectionDiagnosticsViewModel(h.Services, pg)),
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

    [AvaloniaFact]
    public void Administration_requests_nobody_listens_to_and_usages_outside_the_tree_open_nothing_or_still_open()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = new DataSourceNode(explorer, new DataSource { Name = "Loose", SingleDatabase = true });
        var db = new DbObject(ObjectKind.Database, "db");
        var column = db.Add(new DbObject(ObjectKind.Schema, "s")).Add(new DbObject(ObjectKind.Table, "t")).Add(new DbObject(ObjectKind.Column, "c"));
        node.Adopt(db);
        node.IsConnected = true;
        explorer.Selected = node;
        explorer.ManageRoles();
        explorer.HealthChecks();
        explorer.Selected = new ObjectNode(node, null, column);
        explorer.IsColumnSelected.ShouldBeTrue();
        explorer.FindUsages(); // nobody listens: nothing opens
        h.ViewModel.Factory.OpenDocuments.OfType<AdminDocument>().ShouldBeEmpty();

        // Dropping a role with none selected runs nothing.
        new RolesViewModel(h.Services, Unreachable(h, "postgresql")).DropRoleAsync().IsCompleted.ShouldBeTrue();

        // Usages of a column whose data source is not in the main explorer open without its loaded model.
        h.ViewModel.OpenAdmin("usages", new ObjectNode(node, null, column)).ShouldBeOfType<ColumnUsagesViewModel>().Title.ShouldContain("c");
    }

    [AvaloniaFact]
    public void A_double_click_edits_only_a_selected_system_variable()
    {
        using var h = new Harness();
        var main = h.Window.Content;
        var view = new ServerVariablesView { DataContext = "not a document" };
        h.Window.Content = view;
        Harness.Pump();
        var grid = view.FindControl<DataGrid>("VariablesGrid")!;
        var box = view.FindControl<TextBox>("NewValueBox")!;
        var x = 20.0;
        void Click(int times, double y = 40) // the first row, or the column headers above it
        {
            x += 40; // away from the last click, so a new click starts counting again
            var at = grid.TranslatePoint(new Point(x, y), h.Window)!.Value;
            for (var i = 0; i < times; i++)
            {
                h.Window.MouseDown(at, Avalonia.Input.MouseButton.Left);
                h.Window.MouseUp(at, Avalonia.Input.MouseButton.Left);
                Harness.Pump();
            }
        }

        Click(2, y: 12);
        box.IsFocused.ShouldBeFalse("not the variables' document");

        var variables = new ServerVariablesViewModel(h.Services, Unreachable(h, "mysql"));
        view.DataContext = variables;
        Harness.Pump();
        Click(2, y: 12);
        box.IsFocused.ShouldBeFalse("no variable selected");
        var row = new ServerVariableRow(new Dude.Sdk.Monitoring.ServerVariable("max_connections", "151"), false);
        variables.Variables.Add(row);
        variables.Selected = row;
        Harness.Pump();
        Click(1);
        box.IsFocused.ShouldBeFalse("a single click");
        Click(2);
        box.IsFocused.ShouldBeTrue("a system variable");

        Click(1);
        variables.VariableKind = variables.Kinds.Single(k => k.Value == Dude.Sdk.Monitoring.VariableKind.Status);
        variables.Variables.Add(row);
        variables.Selected = row;
        Harness.Pump();
        Click(2);
        box.IsFocused.ShouldBeFalse("status counters are not edited");
        h.Window.Content = main;
    }
}
