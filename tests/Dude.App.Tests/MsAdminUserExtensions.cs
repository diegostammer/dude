using Avalonia.Controls;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;
using ExplorerUser = Dude.App.Tests.ExplorerUserExtensions;


namespace Dude.App.Tests;

/// <summary>How a user works the SQL Server administration tab: open it, pick a category and an object, fill and run forms.</summary>
public static class MsAdminUserExtensions
{
    /// <summary>Connects the "Shop" data source on <paramref name="database"/> and opens the administration tab from its menu.</summary>
    public static async Task<MsAdminViewModel> OpenMsAdmin(this User u, Harness h, SqlServerUi ms, string database = "shop")
    {
        ms.Add(h, database: database);
        await u.ExpandSource(h, "Shop");
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Ms.Open"));
        var admin = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsAdminViewModel>();
        await Until(() => admin.Major > 0 && !admin.IsBusy, "the administration tab");
        admin.StatusIsError.ShouldBeFalse(admin.Status);
        return admin;
    }

    /// <summary>Opens the administration tab from the menu of a data source already in the tree (the tools tests' "Ms").</summary>
    public static async Task<MsAdminViewModel> OpenMsAdminOn(this User u, Harness h, string sourceRow = "Ms")
    {
        await u.ExpandSource(h, sourceRow);
        u.ChooseFromSubmenu(u.TreeRow(sourceRow), T("Explorer.AdminMenu"), T("Ms.Open"));
        var admin = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsAdminViewModel>();
        await Until(() => admin.Major > 0 && !admin.IsBusy, "the administration tab");
        admin.StatusIsError.ShouldBeFalse(admin.Status);
        return admin;
    }

    /// <summary>Clicks the entry showing <paramref name="text"/> in a list, scrolling it into view first.</summary>
    public static void ClickInList(this User u, ListBox list, string text)
    {
        var items = list.Items.Cast<object>().ToList();
        var index = items.FindIndex(i => i.ToString() == text || (i is MsRow row && row.Name == text));
        index.ShouldBeGreaterThanOrEqualTo(0, $"the list has no \"{text}\"");
        list.ScrollIntoView(index);
        Harness.Pump();
        var container = list.ContainerFromIndex(index).ShouldNotBeNull();
        var label = container.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text || t.Text == items[index].ToString());
        u.Click(label);
    }

    /// <summary>Picks a category and waits for its objects.</summary>
    public static async Task Category(this User u, MsAdminViewModel admin, string key)
    {
        var title = Loc.Instance["Ms.Cat." + key];
        u.ClickInList(u.Find<ListBox>(T("Ms.Categories")), title);
        await Until(() => admin.Category.Key == key && !admin.IsBusy, "the " + key);
        admin.StatusIsError.ShouldBeFalse(admin.Status);
    }

    /// <summary>Picks the database the database categories show.</summary>
    public static async Task Database(this User u, MsAdminViewModel admin, string database)
    {
        u.Pick(T("Console.Database"), database);
        await Until(() => admin.Database == database && !admin.IsBusy, "the database");
    }

    /// <summary>Selects an object of the list by its name.</summary>
    public static void Select(this User u, MsAdminViewModel admin, string name)
    {
        u.ClickInList(u.Find<ListBox>(T("Backup.Objects")), name);
        admin.Selected.ShouldNotBeNull().Name.ShouldBe(name);
    }

    /// <summary>Clicks an action of the selected object (or a tool of the category) and waits for its form or result.</summary>
    public static async Task Act(this User u, MsAdminViewModel admin, string labelKey)
    {
        u.Click(u.Find<Button>(T(labelKey)));
        await Until(() => !admin.IsBusy, labelKey);
    }

    /// <summary>Opens the form for a new object.</summary>
    public static async Task NewObject(this User u, MsAdminViewModel admin)
    {
        u.Click(u.Find<Button>(T("Explorer.NewObject")));
        await Until(() => admin.Task is not null, "the form");
    }

    /// <summary>Runs the form (or a confirmed action) and waits until the tab reloaded; the run must succeed.</summary>
    public static async Task RunForm(this User u, MsAdminViewModel admin, bool succeeds = true)
    {
        var before = admin.Completed;
        u.Click(u.Find<Button>(T("Design.Run")));
        await u.Confirm(admin, before, succeeds);
    }

    /// <summary>Answers yes to the statements shown and waits for them to run.</summary>
    public static async Task Confirm(this User u, MsAdminViewModel admin, int before, bool succeeds = true)
    {
        u.Click(u.Find<Button>("ConfirmYes"));
        try
        {
            await Until(() => admin.Completed > before && !admin.IsBusy, "the statements", 180);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"{e.Message} (busy: {admin.IsBusy}, status: {admin.Status})", e);
        }

        admin.StatusIsError.ShouldBe(!succeeds, admin.Status);
    }

    /// <summary>Ticks or clears a check box of a form, waiting for the form to show it (lists of roles fill as the form opens).</summary>
    public static async Task Tick(this User u, string name, bool value = true)
    {
        await Until(() => { Harness.Pump(); return u.TryFind<CheckBox>(name) is not null; }, name, 10);
        u.Check(name, value);
    }

    /// <summary>Clicks an action that runs statements, confirms them and waits.</summary>
    public static async Task Do(this User u, MsAdminViewModel admin, string labelKey, bool succeeds = true)
    {
        var before = admin.Completed;
        u.Click(u.Find<Button>(T(labelKey)));
        await u.Confirm(admin, before, succeeds);
    }
}
