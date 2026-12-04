using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class ExplorerSettingsTests
{
    [Fact]
    public void Explorer_options_default_sensibly_and_survive_a_save()
    {
        var s = new AppSettings();
        var e = s.Explorer;
        (e.GroupByKind, e.ShowTableChildren, e.BoldOpenObjects, e.SyncAfterDdl).ShouldBe((true, true, true, true));
        (e.ShowSystemObjects, e.ShowOnlyFavourites, e.ShowConnectedOnly, e.ShowHidden, e.HideHosts, e.ShowComments, e.ShowSizes, e.ShowRefreshTime)
            .ShouldBe((false, false, false, false, false, false, false, false));
        (e.GroupByPrefix, e.CompactFolders, e.ConstraintsUnderSchema, e.NonEmptyTablesOnly, e.DefaultSchemaOnly, e.LoadSources).ShouldBe((false, false, false, false, false, false));
        (e.SortOrder, e.ViewMode, e.DoubleClick, e.RefreshMinutes).ShouldBe((ExplorerSortOrder.Alphabetical, ExplorerViewMode.Advanced, ExplorerDoubleClick.OpenData, 0));

        var id = Guid.NewGuid();
        s.Explorer = new ExplorerSettings
        {
            ShowSystemObjects = true,
            ShowOnlyFavourites = true,
            ShowConnectedOnly = true,
            ShowHidden = true,
            HiddenDataSources = [id],
            HideHosts = true,
            ShowComments = true,
            ShowSizes = true,
            ShowRefreshTime = true,
            SortOrder = ExplorerSortOrder.Natural,
            ViewMode = ExplorerViewMode.Custom,
            HiddenKinds = ["Sequence"],
            GroupByKind = false,
            GroupByPrefix = true,
            CompactFolders = true,
            ShowTableChildren = false,
            ConstraintsUnderSchema = true,
            NonEmptyTablesOnly = true,
            DefaultSchemaOnly = true,
            DoubleClick = ExplorerDoubleClick.ShowDefinition,
            BoldOpenObjects = false,
            LoadSources = true,
            RefreshMinutes = 5,
            SyncAfterDdl = false,
            FollowActiveTab = true,
            HiddenObjects = [new ObjectBookmark(id, null, ["db", "x"], "Table")],
            OnlyObjects = [new ObjectBookmark(id, null, ["db", "y"], "Schema")],
            Bookmarks = [new ObjectBookmark(id, "db", ["db", "public", "t"], "Table")],
        };
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(s)).Explorer;
        back.HiddenDataSources.ShouldBe([id]);
        back.HiddenKinds.ShouldBe(["Sequence"]);
        back.FollowActiveTab.ShouldBeTrue();
        back.HiddenObjects.Single().Path.ShouldBe(["db", "x"]);
        back.OnlyObjects.Single().Kind.ShouldBe("Schema");
        (e.HiddenObjects.Count, e.OnlyObjects.Count).ShouldBe((0, 0));
        e.FollowActiveTab.ShouldBeFalse();
        back.Bookmarks.Single().Path.ShouldBe(["db", "public", "t"]);
        (back.Bookmarks.Single() with { Path = [] }).ShouldBe(new ObjectBookmark(id, "db", [], "Table"));
        (back.SortOrder, back.ViewMode, back.DoubleClick, back.RefreshMinutes).ShouldBe((ExplorerSortOrder.Natural, ExplorerViewMode.Custom, ExplorerDoubleClick.ShowDefinition, 5));
        (back.ShowSystemObjects, back.ShowOnlyFavourites, back.ShowConnectedOnly, back.ShowHidden, back.HideHosts, back.ShowComments, back.ShowSizes, back.ShowRefreshTime)
            .ShouldBe((true, true, true, true, true, true, true, true));
        (back.GroupByKind, back.GroupByPrefix, back.CompactFolders, back.ShowTableChildren, back.ConstraintsUnderSchema, back.NonEmptyTablesOnly, back.DefaultSchemaOnly, back.BoldOpenObjects, back.LoadSources, back.SyncAfterDdl)
            .ShouldBe((false, true, true, false, true, true, true, false, true, false));
    }
}
