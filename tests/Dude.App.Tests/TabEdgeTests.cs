using Avalonia.Headless.XUnit;
using Dock.Model.Core;
using Dude.App.ViewModels;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>
/// The tab commands at their edges: nothing closed to reopen, no tab at all, a tab outside any group, a tab that cannot
/// be copied, and a saved session naming a tab nobody can make.
/// </summary>
public class TabEdgeTests
{
    /// <summary>A tab that belongs to no group.</summary>
    private sealed class Loose() : DudeDocument("loose", "loose-1", "Loose");

    [AvaloniaFact]
    [Feature("UIUX-0011")]
    public void Tab_commands_without_a_tab_or_outside_a_group_do_nothing()
    {
        using var h = new Harness();
        var factory = h.ViewModel.Factory;

        // Nothing closed yet: nothing to reopen. A closed tab comes back.
        factory.ReopenClosedTab().ShouldBeNull();
        h.ViewModel.Settings.Open("keymap");
        factory.CloseTab(h.ViewModel.Settings);
        factory.ReopenClosedTab().ShouldBe(h.ViewModel.Settings);

        // A tab renamed, then given its own title back with a blank name.
        factory.RenameTab("  Prefs  ", h.ViewModel.Settings);
        h.ViewModel.Settings.CustomTitle.ShouldBe("Prefs");
        factory.RenameTab(" ", h.ViewModel.Settings);
        h.ViewModel.Settings.CustomTitle.ShouldBeNull();

        // A tab outside any group: it cannot be pinned, and its copy goes nowhere but is shown.
        var loose = new Loose();
        factory.TogglePin(loose);
        loose.IsPinned.ShouldBeFalse();
        factory.DuplicateTab(loose).ShouldBeNull("nothing makes loose tabs");
        var made = new List<string>();
        var creator = factory.DocumentCreator;
        factory.DocumentCreator = (kind, id) =>
        {
            made.Add(kind);
            return kind == "loose" ? new Loose() : creator!(kind, id);
        };
        factory.DuplicateTab(loose).ShouldBeOfType<Loose>();
        made.ShouldBe(["loose"]);

        // No tab at all: every command does nothing.
        foreach (var doc in factory.OpenDocuments.ToList())
        {
            doc.IsPinned = false;
            factory.CloseTab(doc);
        }

        factory.ActiveDocument.ShouldBeNull();
        factory.TogglePin();
        factory.DuplicateTab().ShouldBeNull();
        factory.RenameTab("x");
        factory.CycleTab(1);
        factory.MoveTab(1);
        factory.SortTabs();
        factory.Split(DockOperation.Right);
        factory.CloseAllTabs();
        factory.OpenDocuments.ShouldBeEmpty();

        // Without anything to make tabs, a copy is not made.
        factory.DocumentCreator = null;
        factory.DuplicateTab(loose).ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("UIUX-0068")]
    public void A_saved_tab_nobody_can_make_is_left_out()
    {
        using var h = new Harness();
        var factory = h.ViewModel.Factory;
        var session = new WindowSession();
        session.Documents.Add(new DocumentSession { Kind = WelcomeDocumentViewModel.KindName, Id = "welcome" });
        session.Documents.Add(new DocumentSession { Kind = "settings", Id = "settings" });
        factory.DocumentCreator = null;
        factory.RestoreSession(session);
        factory.OpenDocuments.Select(d => d.Kind).ShouldBe([WelcomeDocumentViewModel.KindName]);
    }
}
