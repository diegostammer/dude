using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class FilesSettingsTests
{
    [Fact]
    public void Files_options_default_sensibly_and_survive_a_save()
    {
        var s = new AppSettings();
        var f = s.Files;
        (f.ShowHome, f.ShowScratches, f.ShowBookmarks, f.ShowMonitors, f.QueryFilesInExplorer).ShouldBe((true, true, true, true, true));
        (f.ShowDetails, f.ShowExcluded).ShouldBe((false, false));
        (f.Mounts.Count + f.Excluded.Count + f.Bookmarks.Count + f.Scopes.Count).ShouldBe(0);

        s.Files = new FilesSettings
        {
            Mounts = [new MountedFolder("/a") { Workspace = "/w" }, new MountedFolder("/b")],
            Excluded = ["/a/tmp"],
            Bookmarks = ["/a/x.sql"],
            Scopes = [new FileScope("Reports", "reports/**,!*.tmp", "#ff0000")],
            ShowDetails = true,
            ShowExcluded = true,
            ShowHome = false,
            ShowScratches = false,
            ShowBookmarks = false,
            ShowMonitors = false,
            QueryFilesInExplorer = false,
        };
        var back = SettingsStore.Deserialize(SettingsStore.Serialize(s)).Files;
        back.Mounts.ShouldBe([new MountedFolder("/a") { Workspace = "/w" }, new MountedFolder("/b")]);
        (back.Excluded.Single(), back.Bookmarks.Single()).ShouldBe(("/a/tmp", "/a/x.sql"));
        back.Scopes.Single().ShouldBe(new FileScope("Reports", "reports/**,!*.tmp", "#ff0000"));
        (back.ShowDetails, back.ShowExcluded, back.ShowHome, back.ShowScratches, back.ShowBookmarks, back.ShowMonitors, back.QueryFilesInExplorer)
            .ShouldBe((true, true, false, false, false, false, false));
    }
}
