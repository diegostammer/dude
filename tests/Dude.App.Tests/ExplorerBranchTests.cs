using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// Both sides of the explorer's guards in one class: each request with and without a listener, with and without a fitting selection.
/// </summary>
public class ExplorerBranchTests
{
    private static DbObject Database()
    {
        var db = new DbObject(ObjectKind.Database, "db");
        var s = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var t = s.Add(new DbObject(ObjectKind.Table, "t"));
        t.Add(new DbObject(ObjectKind.Column, "id"));
        return db;
    }

    /// <summary>The requests raised while the explorer is driven; empty when nobody listens.</summary>
    private sealed class Heard
    {
        public Heard(ExplorerToolViewModel explorer)
        {
            explorer.CopyRequested += (_, text) => Requests.Add("copy " + text);
            explorer.GenerateSqlRequested += (_, _) => Requests.Add("generate");
            explorer.VirtualRulesRequested += (_, _) => Requests.Add("rules");
            explorer.ManageFiltersRequested += (_, _) => Requests.Add("filters");
            explorer.CliRequested += (_, request) => Requests.Add("cli " + request.Program);
            explorer.LocateActiveRequested += (_, _) => Requests.Add("locate");
            explorer.AdminRequested += (_, request) => Requests.Add("admin " + request.Kind);
            explorer.SchemaCompareRequested += (_, request) => Requests.Add("compare " + request.Schema);
            explorer.CatalogRequested += (_, _) => Requests.Add("catalog");
            explorer.NewWindowRequested += (_, source) => Requests.Add("window " + source.Name);
            explorer.RunInConsoleRequested += (_, request) => Requests.Add("run " + request.Sql);
            explorer.InsertNameRequested += (_, request) => Requests.Add("name " + request.Name);
        }

        public List<string> Requests { get; } = [];
    }

    [AvaloniaFact]
    public void Requests_go_out_only_when_someone_listens()
    {
        using var h = new Harness();
        var postgres = h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var mysql = h.Services.DataSources.Save(new DataSource { Name = "My", DriverId = "mysql", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        foreach (var listened in new[] { false, true })
        {
            var explorer = new ExplorerToolViewModel(h.Services);
            var heard = listened ? new Heard(explorer) : null;
            var pg = new DataSourceNode(explorer, postgres);
            var db = Database();
            pg.Adopt(db);
            var schema = db.Find(ObjectKind.Schema, "s")!;
            var table = schema.Find(ObjectKind.Table, "t")!;

            // Names, references, SQL, the CLI and a new window for a data source.
            explorer.Selected = new ObjectNode(pg, null, table);
            explorer.CopyReference();
            explorer.CopyName();
            explorer.InsertSelectedName().ShouldBeTrue();
            explorer.GenerateSql();
            explorer.Selected = new ObjectNode(pg, "other", table);
            explorer.GenerateSql();
            explorer.Selected = pg;
            explorer.OpenCli();
            explorer.OpenInNewWindow();
            explorer.ExportToClipboard();
            explorer.EditVirtualRules();
            explorer.ManageFilters();
            explorer.LocateActive();
            explorer.OpenCatalog();

            // A virtual view runs its query.
            var view = schema.Add(new DbObject(ObjectKind.View, "vv") { Source = "SELECT 1" });
            view.Properties[VirtualObjects.Marker] = "view";
            explorer.Selected = new ObjectNode(pg, null, view);
            explorer.Open();

            // MySQL: administration, both command-line clients and schema comparison.
            var my = new DataSourceNode(explorer, mysql);
            explorer.Selected = my;
            explorer.OpenServerStatus();
            explorer.OpenMySqlCli("shell");
            explorer.OpenMySqlCli(null);
            var myDb = new DbObject(ObjectKind.Database, "def");
            var mySchema = myDb.Add(new DbObject(ObjectKind.Schema, "shop"));
            my.Adopt(myDb);
            explorer.Selected = new ObjectNode(my, null, mySchema);
            explorer.CompareSchemas();

            heard?.Requests.Count.ShouldBeGreaterThan(10);
        }
    }

    [AvaloniaFact]
    public void Tooltips_icons_scopes_files_and_drops_take_both_ways()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var options = h.Services.Settings.Current.Explorer;

        // A data source's tooltip: with and without its host, with and without an active variant.
        var plain = new DataSourceNode(explorer, new DataSource { Name = "Plain", Host = "db.local" });
        var variant = new DataSourceNode(explorer, new DataSource { Name = "Variant", Host = "db.local", ActiveVariant = "replica" });
        plain.ToolTip.ShouldContain("db.local");
        variant.ToolTip.ShouldContain("replica");
        options.HideHosts = true;
        plain.ToolTip.ShouldNotContain("db.local");
        variant.ToolTip.ShouldNotContain("db.local");
        options.HideHosts = false;

        // Partitions have their own icon; other "other" objects the generic one.
        ObjectNode.IconOf(new DbObject(ObjectKind.Other, "p1") { Subtype = "partition" }).ShouldBe("Columns2");
        ObjectNode.IconOf(new DbObject(ObjectKind.Other, "o1") { Subtype = "thing" }).ShouldNotBe("Columns2");

        // What is loaded of a data source: listed schemas or patterns, with or without routine sources.
        options.LoadSources = true;
        explorer.ScopeFor(new DataSource { VisibleSchemas = ["public"] }).Schemas.ShouldBe(["public"]);
        options.LoadSources = false;
        explorer.ScopeFor(new DataSource { VisibleSchemas = ["/^app/"] }).Schemas.ShouldBeEmpty();

        // A file opens through the Files tool window when there is one.
        var file = Path.Combine(h.Root, "q.sql");
        File.WriteAllText(file, "select 1;");
        var files = new FilesToolViewModel(h.Services);
        explorer.Selected = new FileNode(files, file, false, h.Root);
        explorer.OpenFile();
        explorer.Files = files;
        explorer.OpenFile();

        // Dragging over and dropping off a tree row: a node or something else, from a control or from nowhere.
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        var view = new Views.ExplorerToolView { DataContext = explorer };
        var node = new Avalonia.Input.DataTransfer();
        var item = new Avalonia.Input.DataTransferItem();
        item.Set(Views.ExplorerToolView.NodeFormat, "folder:none");
        node.Add(item);
        foreach (var data in new[] { node, new Avalonia.Input.DataTransfer() })
        {
            var over = new Avalonia.Input.DragEventArgs(Avalonia.Input.DragDrop.DragOverEvent, data, view, default, Avalonia.Input.KeyModifiers.None);
            typeof(Views.ExplorerToolView).GetMethod("OnDragOver", flags)!.Invoke(null, [null, over]);
            over.DragEffects.ShouldBe(data == node ? Avalonia.Input.DragDropEffects.Move : Avalonia.Input.DragDropEffects.None);
        }

        foreach (var source in new object?[] { null, view, new Avalonia.Controls.TreeViewItem { DataContext = plain } })
        {
            var drop = new Avalonia.Input.DragEventArgs(Avalonia.Input.DragDrop.DropEvent, new Avalonia.Input.DataTransfer(), view, default, Avalonia.Input.KeyModifiers.None) { Source = source };
            typeof(Views.ExplorerToolView).GetMethod("OnDrop", flags)!.Invoke(view, [null, drop]);
            drop.Handled.ShouldBeFalse();
        }

        // "Export data…" asks the main window: from no window, another window, and the main window with or without an explorer.
        var export = typeof(Views.ExplorerToolView).GetMethod("OnExportData", flags)!;
        export.Invoke(view, [null, new Avalonia.Interactivity.RoutedEventArgs()]);
        var main = h.Window.Content;
        var other = new Avalonia.Controls.Window { DataContext = "not a main window" };
        other.Show();
        foreach (var (host, context) in new (Avalonia.Controls.ContentControl Host, object? Context)[] { (other, explorer), (h.Window, explorer), (h.Window, "not an explorer") })
        {
            var shown = new Views.ExplorerToolView { DataContext = context };
            host.Content = shown;
            Harness.Pump();
            explorer.Selected = null;
            export.Invoke(shown, [null, new Avalonia.Interactivity.RoutedEventArgs()]);
            host.Content = null;
        }

        h.Window.Content = main;
        other.Close();
    }
}
