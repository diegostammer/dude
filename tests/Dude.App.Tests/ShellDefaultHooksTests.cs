using Avalonia.Headless.XUnit;
using Dude.App.Controls;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Platform;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>
/// What the window's hooks do before the window sets them: view models and controls made on their own ask nobody,
/// open nothing and copy nothing, and the window's own file dialogs come from its storage provider.
/// </summary>
public sealed class ShellDefaultHooksTests
{
    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task Hooks_left_unset_do_nothing()
    {
        using var h = new Harness();

        // A model document, the SQL projects tool and the bookmarks tool on their own.
        var model = new ModelDocumentViewModel(h.Services, Path.Combine(h.Root, "alone" + Tools.Modeling.ModelFile.Extension));
        (await model.AskText("Title", "value")).ShouldBeNull();
        model.CopyText("text");
        model.OpenScript("SELECT 1");
        await model.CopyImage([1, 2, 3]);
        var projects = new SqlProjectsToolViewModel(h.Services);
        projects.OpenFile("a.sql", 1);
        projects.OpenDocument(model);
        projects.OpenComparison("a.scmp");
        projects.CompareProject(null!);
        var bookmarks = new BookmarksToolViewModel();
        bookmarks.Consoles().ShouldBeEmpty();
        (await bookmarks.AskText("Title", "value")).ShouldBeNull();
        bookmarks.ShowConsole(null!);

        // A scroll map, the dock factory and a second set of services.
        new ScrollMapBar().ScrollTo(0.5);
        (await new DockFactory(h.Services).ConfirmClose(model)).ShouldBeTrue();
        using var services = new AppServices(AppPaths.Resolve(new HostPlatform(), Path.Combine(h.Root, "second")), new HostPlatform(), "0.1.0-test");
        services.TrustHostKey("db.example", "SHA256:abc").ShouldBeFalse();

        // A connection picked from the catalogue with nobody listening, then with the window's editor listening.
        var catalog = new ConnectionCatalogViewModel(h.Services);
        catalog.Choose(ConnectionCatalogViewModel.Presets[0]);
        Core.Connections.DataSource? chosen = null;
        catalog.Chosen += (_, source) => chosen = source;
        catalog.Choose(ConnectionCatalogViewModel.Presets[0]);
        chosen.ShouldNotBeNull().Name.ShouldBe(ConnectionCatalogViewModel.Presets[0].Name);

        // The favourites listed in Settings are there to be removed: opening one there does nothing.
        h.Services.Settings.Current.Favorites = [new Favorite { Name = "Log", Target = "tool:log" }];
        var settings = new SettingsDocumentViewModel(h.Services, new MainWindowViewModel(h.Services), "settings-favourites");
        settings.Favorites.ShouldHaveSingleItem().Open.Execute(null);
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(d => d is SettingsDocumentViewModel);

        // The data editor's settings list the saved format profiles.
        h.Services.Settings.Current.DataEditor.Profiles = [new FormatProfile { Name = "German" }];
        new DataEditorSettingsViewModel(h.Services).Profiles.ShouldBe(["German"]);
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task The_window_picks_files_with_its_storage_provider()
    {
        using var h = new Harness();
        var dialogs = h.ViewModel.FileDialogs.ShouldBeOfType<StorageFileDialogs>();
        (await dialogs.OpenFolderAsync("Folder")).ShouldBeNull("the headless window has nothing to pick");
    }
}
