using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Models on the welcome page and in the File menu: recent ones with their date and database, new and open.</summary>
public class RecentModelsUiTests
{
    private static string T(string key) => Localization.Loc.Instance[key];

    private static ItemsControl RecentList(Harness h)
    {
        Harness.Pump();
        return h.Window.GetVisualDescendants().OfType<Views.WelcomeView>().Single().FindControl<ItemsControl>("RecentModels")!;
    }

    private static Button Entry(Harness h, string path) =>
        RecentList(h).GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == path);

    private static async Task<ModelDocumentViewModel> Opened(Harness h, string path)
    {
        await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel m && m.Path == path, "the model " + path);
        return (ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
    }

    private static void Welcome(User u, Harness h) => u.Click(u.TabHeader(h, h.ViewModel.Factory.Welcome));

    [AvaloniaFact]
    [Feature("UIUX-0084")]
    public async Task Recent_models_open_from_the_welcome_page_and_the_file_menu()
    {
        using var h = new Harness();
        var u = new User(h);
        u.Find<TextBlock>(T("Welcome.NoModels")).IsVisible.ShouldBeTrue();

        // A new model from the welcome page joins the recent models, with when it was opened and no database yet.
        u.Click(u.Find<Button>(T("Welcome.NewModel")));
        await u.AnswerPrompt(h, Path.Combine(h.Root, "shop"));
        await u.ChooseEngine(h);
        var shop = Path.Combine(h.Root, "shop.dudemodel");
        await Opened(h, shop);
        Welcome(u, h);
        u.TryFind<TextBlock>(T("Welcome.NoModels")).ShouldBeNull();
        var item = h.ViewModel.Factory.Welcome.RecentModels.ShouldHaveSingleItem();
        (item.Name, item.Path).ShouldBe(("shop", shop));
        item.Detail.ShouldEndWith(" · " + T("Welcome.NoDatabase"));
        Entry(h, shop).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ShouldContain(item.Detail);
        h.Screenshot("welcome-recent-models");

        // Closed, it opens again from its entry, and from File › Recent models.
        u.Click(u.TabHeader(h, h.ViewModel.Factory.OpenDocuments.OfType<ModelDocumentViewModel>().Single()));
        u.Press(PhysicalKey.W, RawInputModifiers.Control);
        await Until(() => !h.ViewModel.Factory.OpenDocuments.OfType<ModelDocumentViewModel>().Any(), "the model to close");
        Welcome(u, h);
        u.Click(Entry(h, shop));
        await Opened(h, shop);
        u.Press(PhysicalKey.W, RawInputModifiers.Control);
        await Until(() => !h.ViewModel.Factory.OpenDocuments.OfType<ModelDocumentViewModel>().Any(), "the model to close");
        u.Menu(T("Menu.File"), T("Menu.RecentModels"));
        u.Click(u.Find<MenuItem>(h.ViewModel.RecentModels.Single().Title));
        await Opened(h, shop);

        // File › Open data model asks for the file; the newest comes first.
        u.Menu(T("Menu.File"), T("Cmd.NewModel"));
        await u.AnswerPrompt(h, Path.Combine(h.Root, "plans"));
        await u.ChooseEngine(h);
        await Opened(h, Path.Combine(h.Root, "plans.dudemodel"));
        u.Menu(T("Menu.File"), T("Cmd.OpenModel"));
        await u.AnswerPrompt(h, shop);
        await Opened(h, shop);
        h.ViewModel.RecentModels.Select(m => m.Name).ShouldBe(["shop", "plans"]);

        // An entry can be opened or taken off with its menu; one whose file went away says so and leaves the list.
        Welcome(u, h);
        u.ChooseFromMenu(Entry(h, shop), T("Welcome.OpenRecent"));
        await Opened(h, shop);
        Welcome(u, h);
        u.ChooseFromMenu(Entry(h, shop), T("Welcome.RemoveRecent"));
        h.Services.Settings.Current.RecentModels.Select(m => Path.GetFileName(m.Path)).ShouldBe(["plans.dudemodel"]);
        var plans = Path.Combine(h.Root, "plans.dudemodel");
        foreach (var model in h.ViewModel.Factory.OpenDocuments.OfType<ModelDocumentViewModel>().Where(m => m.Path == plans).ToList())
        {
            u.Click(u.TabHeader(h, model));
            u.Press(PhysicalKey.W, RawInputModifiers.Control);
        }

        File.Delete(plans);
        Welcome(u, h);
        u.Click(Entry(h, plans));
        h.ViewModel.Factory.NotificationsTool.Items.ShouldContain(n => n.Message == Localization.Loc.Instance.Format("File.NotFound", plans));
        h.Services.Settings.Current.RecentModels.ShouldBeEmpty();
        u.Find<TextBlock>(T("Welcome.NoModels")).IsVisible.ShouldBeTrue();

        // Open model from the welcome page, answered with nothing, opens nothing.
        u.Click(u.Find<Button>(T("Welcome.OpenModel")));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the prompt");
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<WelcomeDocumentViewModel>();
    }

    [AvaloniaFact]
    [Feature("UIUX-0084")]
    public void Recent_models_are_kept_with_no_window_listening()
    {
        using var h = new Harness();
        var root = Directory.CreateDirectory(Path.Combine(h.Root, "headless")).FullName;
        using var services = new Services.AppServices(Dude.Core.Platform.AppPaths.Resolve(new Dude.Core.Platform.HostPlatform(), root), new Dude.Core.Platform.HostPlatform(), "0.1.0-test");
        var path = Path.Combine(root, "a.dudemodel");
        services.RememberModel(path, "Shop");
        services.Settings.Current.RecentModels.ShouldHaveSingleItem().DataSource.ShouldBe("Shop");
        services.ForgetModel(path);
        services.Settings.Current.RecentModels.ShouldBeEmpty();
    }
}
