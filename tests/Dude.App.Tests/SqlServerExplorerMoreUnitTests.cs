using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>The edges of the SQL Server explorer additions: dependencies, inline rename, row actions, expand timeout, connection-type idle limit.</summary>
public class SqlServerExplorerMoreUnitTests
{
    private const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

    private static void Call(object view, string name, object? sender, object args) => view.GetType().GetMethod(name, Flags)!.Invoke(view, [sender, args]);

    private sealed class LazyNode : ExplorerNode
    {
        public override string Label => "lazy";

        public override string Icon => "Folder";

        public override bool HasLazyChildren => true;
    }

    private static (ExplorerToolViewModel Explorer, DataSourceNode Node, DbObject Db) SqlServer(Harness h)
    {
        var explorer = h.ViewModel.Factory.Explorer;
        var node = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "ms", DriverId = "sqlserver" }));
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        schema.Add(new DbObject(ObjectKind.Table, "t")).Add(new DbObject(ObjectKind.Column, "c"));
        db.Add(new DbObject(ObjectKind.EventTrigger, "srv") { Subtype = "server" });
        db.Add(new DbObject(ObjectKind.EventTrigger, "dbt") { Subtype = "database" });
        db.Add(new DbObject(ObjectKind.Other, "LINK") { Subtype = "linked-server" });
        db.Add(new DbObject(ObjectKind.Other, "asm") { Subtype = "assembly" });
        db.Add(new DbObject(ObjectKind.Role, "readers") { Subtype = "role" });
        node.Adopt(db);
        node.Regroup();
        return (explorer, node, db);
    }

    [AvaloniaFact]
    [Feature("EXPL-0145", "EXPL-0200")]
    public void Dependencies_open_only_for_sql_server_objects_others_depend_on()
    {
        using var h = new Harness();
        var (explorer, node, db) = SqlServer(h);
        var schema = db.Find(ObjectKind.Schema, "s")!;
        node.SelfAndDescendants().Select(n => n.Label).ShouldContain("LINK");
        explorer.Selected = node;
        explorer.CanViewDependencies.ShouldBeFalse();
        foreach (var kind in new[] { ObjectKind.Table, ObjectKind.View, ObjectKind.Procedure, ObjectKind.Function, ObjectKind.Synonym, ObjectKind.Sequence, ObjectKind.Type })
        {
            explorer.Selected = new ObjectNode(node, null, schema.Add(new DbObject(kind, "o" + kind)));
            explorer.CanViewDependencies.ShouldBeTrue(kind.ToString());
        }

        foreach (var other in new[] { schema, schema.Find(ObjectKind.Table, "t")!.Find(ObjectKind.Column, "c")!, db, new DbObject(ObjectKind.Job, "j"), new DbObject(ObjectKind.Trigger, "tr") })
        {
            explorer.Selected = new ObjectNode(node, null, other);
            explorer.CanViewDependencies.ShouldBeFalse(other.Kind.ToString());
        }
        var virtualTable = schema.Add(new DbObject(ObjectKind.Table, "v"));
        virtualTable.Properties[VirtualObjects.Marker] = "1";
        explorer.Selected = new ObjectNode(node, null, virtualTable);
        explorer.CanViewDependencies.ShouldBeFalse();
        var pg = new DataSourceNode(explorer, new DataSource { Name = "pg" });
        var pgDb = new DbObject(ObjectKind.Database, "p");
        pgDb.Add(new DbObject(ObjectKind.Role, "r"));
        pgDb.Add(new DbObject(ObjectKind.Schema, "public"));
        pg.Adopt(pgDb);
        pg.Regroup();
        explorer.Selected = new ObjectNode(pg, null, new DbObject(ObjectKind.Table, "t"));
        explorer.CanViewDependencies.ShouldBeFalse();

        // An object outside a schema reads as dbo, in the data source's database; a data source opens the administration.
        var loose = new ObjectNode(node, null, db.Add(new DbObject(ObjectKind.Table, "top")));
        var deps = h.ViewModel.OpenAdmin(MsDependenciesViewModel.KindName, loose).ShouldBeOfType<MsDependenciesViewModel>();
        (deps.Schema, deps.Name, deps.ObjectKey).ShouldBe(("dbo", "top", deps.Id));
        h.ViewModel.OpenAdmin(MsDependenciesViewModel.KindName, node).ShouldBeOfType<MsAdminViewModel>();
        MsDependenciesViewModel.TargetOf("x").ShouldBeNull();

        // The query asks both ways; nodes load once, leaves and closed rows load nothing.
        MsDependencies.Query("s", "t", dependents: true).ShouldContain("fk.referenced_object_id = OBJECT_ID(N'[s].[t]')");
        MsDependencies.Query("s", "t", dependents: false).ShouldContain("fk.parent_object_id = OBJECT_ID(N'[s].[t]')");
        new MsDependency("s", "t", "USER_TABLE").ShouldSatisfyAllConditions(d => d.Label.ShouldBe("s.t"), d => d.Kind.ShouldBe("user table"));
        var loads = 0;
        var row = new MsDependencyNode("r", null, _ => { loads++; return Task.CompletedTask; });
        row.IsExpanded = true;
        row.IsExpanded = false;
        row.IsExpanded = true;
        loads.ShouldBe(1);
        var leaf = new MsDependencyNode("l", null, null) { IsExpanded = true };
        leaf.Children.ShouldBeEmpty();
        leaf.Detail.ShouldBeEmpty();

        // A view without its document starts nothing.
        var view = new MsDependenciesView();
        var window = new Window { Content = view };
        window.Show();
        Harness.Pump();
        window.Close();
    }

    [AvaloniaFact]
    [Feature("EXPL-0204", "EXPL-0014", "EXPL-0006", "EXPL-0008", "CONN-0131")]
    public async Task Handlers_ignore_what_is_not_theirs()
    {
        using var h = new Harness();
        var (explorer, node, db) = SqlServer(h);
        var view = h.Window.GetVisualDescendants().OfType<ExplorerToolView>().First();
        var tree = view.FindControl<TreeView>("Tree")!;

        // Rename: nothing selected, or not renamable, does nothing.
        explorer.Selected = null;
        explorer.BeginRename();
        explorer.Selected = node;
        explorer.BeginRename();
        Key(tree, Avalonia.Input.Key.F2, KeyModifiers.Control);
        Key(tree, Avalonia.Input.Key.F3, KeyModifiers.None);
        Key(tree, Avalonia.Input.Key.F2, KeyModifiers.None);
        var table = new ObjectNode(node, null, db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!);
        explorer.Selected = table;
        Key(tree, Avalonia.Input.Key.F2, KeyModifiers.None); // its row is not on screen: no box takes the keyboard
        Harness.Pump();
        table.IsRenaming.ShouldBeTrue();
        var box = new TextBox { DataContext = table };
        Call(view, "OnRenameKeyDown", box, new KeyEventArgs { Key = Avalonia.Input.Key.A });
        table.IsRenaming.ShouldBeTrue();
        Call(view, "OnRenameKeyDown", new Button(), new KeyEventArgs { Key = Avalonia.Input.Key.Escape });
        Call(view, "OnRenameLostFocus", new Button(), new RoutedEventArgs());
        table.IsRenaming.ShouldBeTrue();
        Call(view, "OnRenameLostFocus", box, new RoutedEventArgs());
        table.IsRenaming.ShouldBeFalse();
        Call(view, "OnRowAction", new Button { DataContext = table, Tag = "edit" }, new RoutedEventArgs());
        Call(view, "OnRowAction", new Button { DataContext = node }, new RoutedEventArgs());
        Call(new ExplorerToolView(), "OnRowAction", new Button { DataContext = node, Tag = "edit" }, new RoutedEventArgs()); // a view without its explorer
        Call(view, "OnRowAction", new TextBox { DataContext = node, Tag = "edit" }, new RoutedEventArgs()); // not a row button
        h.ViewModel.Factory.OpenDocuments.OfType<DataSourceEditorViewModel>().ShouldBeEmpty();
        var edit = new RoutedEventArgs();
        Call(view, "OnRowAction", new Button { DataContext = node, Tag = "edit" }, edit); // the row's own button
        edit.Handled.ShouldBeTrue();
        explorer.Selected.ShouldBe(node);
        h.ViewModel.Factory.OpenDocuments.OfType<DataSourceEditorViewModel>().ShouldHaveSingleItem();
        Call(new ExplorerToolView(), "OnRenameKeyDown", box, new KeyEventArgs { Key = Avalonia.Input.Key.Escape });

        // Double-click set to the designer on a row without one, or a data source: the usual toggle.
        var before = explorer.Options.DoubleClick;
        explorer.SetDoubleClick(nameof(ExplorerDoubleClick.OpenDesigner));
        explorer.IsDoubleClickDesigner.ShouldBeTrue();
        explorer.Selected = node;
        tree.RaiseEvent(DoubleTap(tree));
        explorer.Selected = new ObjectNode(node, null, db.Find(ObjectKind.Other, "asm")!);
        tree.RaiseEvent(DoubleTap(tree));
        explorer.SetDoubleClick(nameof(ExplorerDoubleClick.InsertName));
        explorer.Selected = node;
        tree.RaiseEvent(DoubleTap(tree));
        explorer.Selected = table;
        tree.RaiseEvent(DoubleTap(tree)); // no console to write the name in
        explorer.SetDoubleClick(before.ToString());

        // The expand timeout options, and a node that has none.
        foreach (var (value, check) in new (string, Func<bool>)[] { ("30", () => explorer.IsExpand30), ("60", () => explorer.IsExpand60), ("0", () => explorer.IsExpandUnlimited) })
        {
            explorer.SetExpandTimeout(value);
            check().ShouldBeTrue(value);
        }

        var lazy = new LazyNode();
        await lazy.LoadAsync();
        lazy.Error.ShouldBeNull();

        // A connection type's idle limit must be a whole number of minutes, none below zero.
        var types = new ConnectionTypesViewModel(h.Services);
        types.Add();
        foreach (var bad in new[] { "x", "-1" })
        {
            types.IdleDisconnectMinutes = bad;
            types.Save();
            types.Status.ShouldBe(T("Types.BadMinutes"));
        }
    }

    private static void Key(Control target, Avalonia.Input.Key key, KeyModifiers modifiers) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static TappedEventArgs DoubleTap(Avalonia.Visual root)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var args = new PointerEventArgs(InputElement.PointerPressedEvent, root, pointer, root, default, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
        return new TappedEventArgs(InputElement.DoubleTappedEvent, args);
    }

    [AvaloniaFact]
    [Feature("EXPL-0195", "EXPL-0196", "EXPL-0197", "EXPL-0199")]
    public async Task The_details_pane_does_nothing_without_a_place_or_a_selection()
    {
        using var h = new Harness();
        var (explorer, node, db) = SqlServer(h);
        new ExplorerToolViewModel(h.Services).ShowDetails(); // nobody listens
        var details = new ExplorerDetailsViewModel(explorer);
        details.LocationText.ShouldBe(T("Details.Empty"));
        details.CanGoUp.ShouldBeFalse();
        explorer.Selected = null;
        await details.Sync();
        await details.Up();
        await details.Back();
        await details.RefreshAsync();
        details.Search = "x";
        details.Rows.ShouldBeEmpty();
        details.ScriptSelected();
        await details.DropSelected();

        // A node that loads on demand is read first; one without children is not entered; a place gone from the tree stays.
        var lazy = new LazyNode();
        await details.OpenAsync(DetailRow.Of(lazy));
        details.Location.ShouldBe(lazy);
        await details.OpenAsync(DetailRow.Of(new MessageNode("m", "Info")));
        details.Location.ShouldBe(lazy);
        await details.RefreshAsync();
        details.Location.ShouldBe(lazy);
        var changed = 0;
        details.ColumnsChanged += (_, _) => changed++;
        details.Search = string.Empty;
        changed.ShouldBe(1);

        // Plain text matches anywhere; sizes and counts as people read them.
        ExplorerDetailsViewModel.Pattern("rde").IsMatch("orders").ShouldBeTrue();
        ExplorerDetailsViewModel.Pattern("o%s").IsMatch("orders").ShouldBeTrue();
        ExplorerDetailsViewModel.SizeText(null).ShouldBeEmpty();
        ExplorerDetailsViewModel.SizeText(2048).ShouldNotBeEmpty();
        ExplorerDetailsViewModel.RowsText(null).ShouldBeEmpty();
        ExplorerDetailsViewModel.RowsText(5).ShouldBe("5");
        DetailRow.Of(node).Kind.ShouldBe("DataSource");
        db.ShouldNotBeNull();
    }

    [AvaloniaFact]
    [Feature("EXPL-0145")]
    public async Task Dropping_reads_dependents_only_for_sql_server_objects_in_a_schema()
    {
        using var h = new Harness();
        var (explorer, node, db) = SqlServer(h);
        var notes = new List<string>();
        explorer.Confirm = (_, text) =>
        {
            notes.Add(text);
            return Task.FromResult(false);
        };

        // A role (in no schema) of SQL Server, and a table of another engine: no dependents are read.
        explorer.Selected = new ObjectNode(node, null, db.Find(ObjectKind.Role, "readers")!);
        explorer.CanDropObject.ShouldBeTrue();
        await explorer.DropObjectCommand.ExecuteAsync(null);
        var pg = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "pg", DriverId = "postgresql" }));
        var pgDb = new DbObject(ObjectKind.Database, "p");
        var table = pgDb.Add(new DbObject(ObjectKind.Schema, "public")).Add(new DbObject(ObjectKind.Table, "t"));
        pg.Adopt(pgDb);
        explorer.Selected = new ObjectNode(pg, null, table);
        await explorer.DropObjectCommand.ExecuteAsync(null);
        notes.Count.ShouldBe(2, "both drops were asked about, then declined");
    }
}
