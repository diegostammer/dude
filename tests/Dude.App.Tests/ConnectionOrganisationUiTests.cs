using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>
/// End to end, as a user does it: folders with colours and icons, user-defined connection types, and tabs that wear
/// their connection's look.
/// </summary>
public class ConnectionOrganisationUiTests
{
    private static string T(string key) => Loc.Instance[key];

    private static IEnumerable<ExplorerNode> Flatten(ExplorerNode node) => node.Children.SelectMany(Flatten).Prepend(node);

    private static IEnumerable<ExplorerNode> All(ExplorerToolViewModel explorer) => explorer.Roots.SelectMany(Flatten);

    private static FolderNode Folder(ExplorerToolViewModel explorer, string path) => All(explorer).OfType<FolderNode>().Single(f => f.Path == path);

    /// <summary>What the explorer puts on the clipboard of a drag: the dragged folder or data source.</summary>
    private static DataTransfer Dragged(string key)
    {
        var item = new DataTransferItem();
        item.Set(ExplorerToolView.NodeFormat, key);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    /// <summary>A point in the explorer tree below its last row (the top level).</summary>
    private static Point EmptyTreeSpace(Harness h)
    {
        var tree = h.Window.GetVisualDescendants().OfType<TreeView>().Single(t => t.Name == "Tree");
        return tree.TranslatePoint(new Point(40, tree.Bounds.Height - 12), h.Window)!.Value;
    }

    private static void Answer(User u, string text)
    {
        u.SelectAllAndType(text);
        u.Press(PhysicalKey.Enter);
    }

    [AvaloniaFact]
    [Feature("CONN-0054", "EXPL-0092", "EXPL-0087", "EXPL-0055", "CONN-0210", "EXPL-0019")]
    public void Folders_and_subfolders_with_colours_and_icons_organise_data_sources()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var orders = store.Save(new DataSource { Name = "orders", Host = "db1" });
        var crm = store.Save(new DataSource { Name = "crm", Host = "db2" });
        var explorer = h.ViewModel.Factory.Explorer;

        // A folder at the top level from the toolbar, then a subfolder from the folder's menu.
        u.Click(u.Find<Button>(T("Explorer.NewFolder")));
        Answer(u, "Clients");
        u.ChooseFromMenu(u.TreeRow("Clients"), T("Explorer.NewFolder"));
        Answer(u, "Acme");
        store.Folders.ShouldBe(["Clients", "Clients/Acme"]);
        u.TreeRow("Acme").ShouldNotBeNull("an empty folder still shows");

        // Colour and icon of a folder: a swatch, an icon, and a hex value typed by hand.
        u.ChooseFromMenu(u.TreeRow("Clients"), T("Explorer.Appearance"));
        u.Click(u.Find<Button>("#3FB950"));
        u.Click(u.Find<Button>("Briefcase"));
        u.TypeInto("AppearanceColor", "#12345");
        u.Find<Button>("AppearanceOk").IsEffectivelyEnabled.ShouldBeFalse("an unfinished colour cannot be accepted");
        u.TypeInto("AppearanceColor", "#a371f7");
        h.Screenshot("33-folder-appearance");
        u.Click("AppearanceOk");
        store.FolderStyleOf("Clients").ShouldBe(new FolderStyle("Clients") { Color = "#A371F7", Icon = "Briefcase" });
        var clientsIcon = u.TreeRow("Clients").GetVisualParent()!.GetVisualDescendants().OfType<Icon>().First(i => i.IsEffectivelyVisible);
        clientsIcon.Kind.ShouldBe("Briefcase");
        Folder(explorer, "Clients/Acme").Color.ShouldBe("#A371F7", "subfolders take the parent's colour");

        // Cancelling the picker (Escape) changes nothing.
        u.ChooseFromMenu(u.TreeRow("Acme"), T("Explorer.Appearance"));
        u.Click(u.Find<Button>(T("Appearance.NoColor")));
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Appearance.IsOpen.ShouldBeFalse();
        store.FolderColorOf("Clients/Acme").ShouldBe("#A371F7");

        // Drag and drop: a data source onto a folder, another onto a data source (its folder), a folder to the top.
        u.Drag(u.TreeRow("orders"), Dragged("source:" + orders.Id.ToString("N")), u.TreeRow("Acme"));
        store.Find(orders.Id)!.Folder.ShouldBe("Clients/Acme");
        u.Drag(u.TreeRow("crm"), Dragged("source:" + crm.Id.ToString("N")), u.TreeRow("orders"));
        store.Find(crm.Id)!.Folder.ShouldBe("Clients/Acme", "dropping on a data source moves into its folder");
        u.ChooseFromMenu(u.TreeRow("crm"), T("Explorer.NewFolder"));
        Answer(u, "Archive");
        store.Folders.ShouldContain("Clients/Acme/Archive", "a new folder goes inside the selected data source's folder");
        u.Drag(u.TreeRow("Archive"), Dragged("folder:Clients/Acme/Archive"), at: EmptyTreeSpace(h));
        store.Folders.ShouldContain("Archive");
        u.Drag(u.TreeRow("Clients"), Dragged("folder:Clients"), u.TreeRow("Acme"));
        store.Folders.ShouldContain("Clients", "a folder cannot go into its own subfolder");
        u.Drag(u.TreeRow("crm"), Dragged("source:" + crm.Id.ToString("N")), at: EmptyTreeSpace(h));
        store.Find(crm.Id)!.Folder.ShouldBe(string.Empty);

        // Folders come before data sources at every level.
        explorer.Roots.Select(r => r.Label).ShouldBe(["Archive", "Clients", "crm"]);
        h.Screenshot("34-explorer-folders");

        // Move to…: the prompt suggests existing folders; a new path creates the folder.
        u.ChooseFromMenu(u.TreeRow("crm"), T("Explorer.MoveTo"));
        u.SelectAllAndType("arch");
        u.Find<ListBox>(T("Prompt.Suggestions")).Items.Cast<string>().ShouldBe(["Archive"]);
        Answer(u, "Archive/2025");
        store.Find(crm.Id)!.Folder.ShouldBe("Archive/2025");
        u.ChooseFromMenu(u.TreeRow("Archive"), T("Explorer.MoveTo"));
        Answer(u, "Clients");
        store.Find(crm.Id)!.Folder.ShouldBe("Clients/Archive/2025");

        // Rename keeps the look; a collapsed folder stays collapsed; delete asks and moves the contents up.
        u.ChooseFromMenu(u.TreeRow("Clients"), T("Explorer.RenameFolder"));
        Answer(u, "Customers");
        store.FolderStyleOf("Customers").Icon.ShouldBe("Briefcase");
        u.ChooseFromMenu(u.TreeRow("Archive"), T("Explorer.DeleteFolder"));
        h.ViewModel.Confirm.Message.ShouldContain("Customers/Archive");
        u.Click(u.Find<Button>("ConfirmYes"));
        store.Find(crm.Id)!.Folder.ShouldBe("Customers/2025");
        u.ToggleExpanded("Customers");
        Folder(explorer, "Customers").IsExpanded.ShouldBeFalse();
        store.Save(store.Find(crm.Id)! with { Comment = "touched" });
        Folder(explorer, "Customers").IsExpanded.ShouldBeFalse("a collapsed folder stays collapsed after changes");

        // A data source's own colour and icon; its tooltip names its type.
        u.ToggleExpanded("Customers");
        u.ChooseFromMenu(u.TreeRow("orders"), T("Explorer.Appearance"));
        h.ViewModel.Appearance.PreviewIcon.ShouldBe("Database");
        u.Click(u.Find<Button>("Rocket"));
        u.Click(u.Find<Button>("#F85149"));
        u.Click("AppearanceOk");
        store.Find(orders.Id)!.Icon.ShouldBe("Rocket");
        var ordersNode = All(explorer).OfType<DataSourceNode>().Single(d => d.Source.Id == orders.Id);
        ordersNode.Color.ShouldBe("#F85149");
        ordersNode.ToolTip.ShouldContain(ConnectionTypes.Development);
    }

    [AvaloniaFact]
    [Feature("CONN-0128", "CONN-0129", "ADMN-0145")]
    public void Connection_types_are_the_users_to_name_colour_and_remove()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var dev = store.Save(new DataSource { Name = "dev" });
        var qa = store.Save(new DataSource { Name = "qa", ConnectionType = ConnectionTypes.Test });

        // From the data source editor, "Manage types…" opens the manager.
        u.ChooseFromMenu(u.TreeRow("dev"), T("Explorer.Edit"));
        u.Click(u.Find<Button>(T("DataSource.ManageTypes")));
        var types = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionTypesViewModel>();
        var list = u.Find<ListBox>(T("Types.Title"));
        list.ItemCount.ShouldBe(3);

        // A new type, named, coloured and given an icon.
        u.Click(u.Find<Button>(T("Types.Add")));
        u.Click(u.Find<Button>(T("Types.Add")));
        types.Selected!.Name.ShouldBe("New type (2)");
        u.TypeInto("TypeName", "Staging");
        u.TypeInto(u.Find<TextBox>(T("DataSource.Color")), "nope");
        u.Click(u.Find<Button>(T("Types.Save")));
        types.StatusIsError.ShouldBeTrue();
        u.Click(u.Find<Button>(T("Explorer.Appearance")));
        u.Click(u.Find<Button>("#39C5CF"));
        u.Click(u.Find<Button>("FlaskConical"));
        u.Click("AppearanceOk");
        u.TypeInto(u.Find<TextBox>(T("Types.IdleMinutes")), "x");
        u.Click(u.Find<Button>(T("Types.Save")));
        types.Status.ShouldBe(T("Types.BadMinutes"));
        u.TypeInto(u.Find<TextBox>(T("Types.IdleMinutes")), "30");
        u.Pick(T("Types.TransactionMode"), nameof(Dude.Sdk.Sessions.TransactionMode.Manual));
        u.Pick(T("Types.SafeMode"), nameof(SafeModeLevel.ConfirmDestructive));
        u.Check(T("Types.Watermark"));
        u.Click(u.Find<Button>(T("Types.Save")));
        types.Status.ShouldBe(T("Types.Saved"));
        store.AllConnectionTypes.Single(t => t.Name == "Staging").ShouldBe(new ConnectionType
        {
            Name = "Staging",
            Color = "#39C5CF",
            Icon = "FlaskConical",
            TransactionMode = Dude.Sdk.Sessions.TransactionMode.Manual,
            SafeMode = SafeModeLevel.ConfirmDestructive,
            Watermark = true,
            IdleTransactionMinutes = 30,
        });

        // The watermark can carry its own text and colour.
        u.TypeInto(u.Find<TextBox>(T("Types.WatermarkText")), " STAGING ");
        u.TypeInto(u.Find<TextBox>(T("Types.WatermarkColor")), "#ff8800");
        u.Click(u.Find<Button>(T("Types.Save")));
        store.AllConnectionTypes.Single(t => t.Name == "Staging").ShouldSatisfyAllConditions(
            t => t.WatermarkText.ShouldBe("STAGING"),
            t => t.WatermarkColor.ShouldBe("#FF8800"));

        // Renaming a built-in type moves its data sources along; a name in use is refused.
        u.Click(u.Find<TextBlock>(ConnectionTypes.Development));
        u.TypeInto("TypeName", "staging");
        u.Click(u.Find<Button>(T("Types.Save")));
        types.StatusIsError.ShouldBeTrue();
        u.TypeInto("TypeName", "Local");
        u.Click(u.Find<Button>(T("Types.Save")));
        store.Find(dev.Id)!.ConnectionType.ShouldBe("Local");
        h.Screenshot("35-connection-types");

        // Deleting asks, and its data sources take the type chosen for them.
        u.Click(u.Find<TextBlock>(ConnectionTypes.Test));
        u.Pick(T("Types.MoveTo"), "Staging");
        u.Click(u.Find<Button>(T("Types.Delete")));
        h.ViewModel.Confirm.Message.ShouldContain("Staging");
        u.Click(u.Find<Button>("ConfirmYes"));
        store.Find(qa.Id)!.ConnectionType.ShouldBe("Staging");
        types.Types.Select(t => t.Name).ShouldBe([ConnectionTypes.Production, "New type", "Staging", "Local"], "built-in types first, then the user's own");

        // Every type but one can go; the last one cannot, since data sources always need a type.
        foreach (var name in new[] { "Local", ConnectionTypes.Production, "New type" })
        {
            u.Click(u.Find<TextBlock>(name));
            u.Click(u.Find<Button>(T("Types.Delete")));
            u.Click(u.Find<Button>("ConfirmYes"));
        }

        list.ItemCount.ShouldBe(1);
        u.Click(u.Find<Button>(T("Types.Delete")));
        types.Status.ShouldBe(T("Types.LastType"));

        // The data source editor offers the user's types, and a new data source starts with the first one.
        u.Click(u.Find<Button>(T("Explorer.NewConnection")));
        var typeBox = u.Find<ComboBox>(T("DataSource.Type"));
        typeBox.SelectedItem.ShouldBe("Staging");
        typeBox.ItemCount.ShouldBe(1);

        // The explorer menu opens the same manager tab.
        u.ChooseFromMenu(u.TreeRow("dev"), T("Explorer.ConnectionTypes"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(types);
    }

    [AvaloniaFact]
    [Feature("CONN-0055", "UIUX-0131", "UIUX-0054", "UIUX-0095")]
    public void Consoles_and_table_tabs_wear_their_connections_colour_and_icon()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        store.SaveConnectionType(new ConnectionType { Name = "Production", Color = "#F85149", Icon = "Flame" });
        store.Save(new DataSource { Name = "billing", ConnectionType = "Production" });
        store.Save(new DataSource { Name = "sandbox", Color = "#3FB950", Icon = "FlaskConical" });

        IReadOnlyList<Icon> TabIcons() => [.. h.Window.GetVisualDescendants().OfType<Icon>()
            .Where(i => i.IsEffectivelyVisible && i.DataContext is QueryConsoleViewModel && i.GetVisualAncestors().Any(a => a.GetType().Name.Contains("TabStripItem", StringComparison.Ordinal)))];

        u.ChooseFromMenu(u.TreeRow("billing"), T("Explorer.Console"));
        u.ChooseFromMenu(u.TreeRow("sandbox"), T("Explorer.Console"));
        var icons = TabIcons();
        icons.Select(i => i.Kind).ShouldBe(["Flame", "FlaskConical"], ignoreOrder: true);
        ((Avalonia.Media.ISolidColorBrush)icons.Single(i => i.Kind == "Flame").Foreground!).Color.ToString().ShouldBe("#fff85149");

        // Changing the data source from the explorer re-colours its open console tab at once.
        u.ChooseFromMenu(u.TreeRow("billing"), T("Explorer.Appearance"));
        u.Click(u.Find<Button>("Landmark"));
        u.Click(u.Find<Button>("#FB8F44"));
        u.Click("AppearanceOk");
        TabIcons().Select(i => i.Kind).ShouldContain("Landmark");

        // Renaming it in its editor renames the console tab too.
        u.ChooseFromMenu(u.TreeRow("billing"), T("Explorer.Edit"));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        u.TypeInto(u.Find<TextBox>(T("DataSource.Name")), "billing-eu");
        editor.Name.ShouldBe("billing-eu");
        u.Click(u.Find<Button>(T("DataSource.Save")));
        editor.Status.ShouldBe(T("DataSource.Saved"));
        h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Select(c => c.Title).ShouldContain("billing-eu");
        h.ViewModel.Factory.Show(h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().First());
        Harness.Pump();
        h.Screenshot("36-console-tab-look");

        // Tabs that belong to no connection (an editor of a new data source) show no connection icon.
        u.Click(u.Find<Button>(T("Explorer.NewConnection")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().HasTabIcon.ShouldBeFalse();
    }
}
