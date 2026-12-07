using System.Text;
using System.Text.Json;
using Dude.Core.Appearance;
using Dude.Core.Commands;
using Dude.Core.Platform;
using Dude.Core.Settings;
using Dude.Core.Text;

namespace Dude.Core.Tests;

public class LayeredSettingsTests
{
    [Fact]
    [Feature("UIUX-0017")]
    public void Admin_defaults_user_file_and_policy_apply_in_order()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("defaults.json"), """{ "appearance": { "theme": "Dark", "uiFontSize": 15 }, "keymap": "IDE-style" }""");
        File.WriteAllText(temp.Combine("policy.json"), """{ "security": { "passwordStorage": "DoNotSave" }, "previewFeatures": false }""");
        File.WriteAllText(temp.Combine("settings.json"), """{ "appearance": { "uiFontSize": 17 }, "previewFeatures": true, "security": { "passwordStorage": "OsKeychain" } }""");
        var store = new SettingsStore(temp.Combine("settings.json"), temp.Combine("defaults.json"), temp.Combine("policy.json"));

        store.Load().ShouldBeNull();

        store.Current.Appearance.Theme.ShouldBe(ThemeMode.Dark); // admin default
        store.Current.Keymap.ShouldBe("IDE-style"); // admin default
        store.Current.Appearance.UiFontSize.ShouldBe(17); // user beats admin default
        store.Current.PreviewFeatures.ShouldBeFalse(); // policy beats user
        store.Current.Security.PasswordStorage.ShouldBe(PasswordStorage.DoNotSave);
        store.IsLocked("security.passwordStorage").ShouldBeTrue();
        store.IsLocked("security").ShouldBeFalse();
        store.IsLocked("appearance.theme").ShouldBeFalse();
        store.LockedPaths.Count.ShouldBe(2);
    }

    [Fact]
    [Feature("UIUX-0017")]
    public void Whole_section_policies_lock_every_child()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("policy.json"), """{ "proxy": null }""");
        var store = new SettingsStore(temp.Combine("s.json"), policyFile: temp.Combine("policy.json"));
        store.Load();
        store.IsLocked("proxy.host").ShouldBeTrue();
    }

    [Fact]
    [Feature("UIUX-0017")]
    public void User_file_keeps_only_changes_so_new_admin_defaults_still_arrive()
    {
        using var temp = new TempDir();
        var user = temp.Combine("settings.json");
        var defaults = temp.Combine("defaults.json");
        var store = new SettingsStore(user, defaults);
        store.Load();
        store.Current.Language = "pt-BR";
        store.Save();
        File.ReadAllText(user).ShouldNotContain("theme");
        File.ReadAllText(user).ShouldContain("pt-BR");

        File.WriteAllText(defaults, """{ "appearance": { "theme": "Light" } }""");
        var reloaded = new SettingsStore(user, defaults);
        reloaded.Load();
        reloaded.Current.Appearance.Theme.ShouldBe(ThemeMode.Light);
        reloaded.Current.Language.ShouldBe("pt-BR");
    }

    [Fact]
    public void Saving_defaults_writes_an_empty_object_and_reapplies_policy()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("policy.json"), """{ "logLevel": "Warning" }""");
        var store = new SettingsStore(temp.Combine("s.json"), policyFile: temp.Combine("policy.json"));
        store.Load();
        store.Current.LogLevel = Microsoft.Extensions.Logging.LogLevel.Trace;
        store.Save();
        store.Current.LogLevel.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Warning);

        var plain = new SettingsStore(temp.Combine("plain.json"));
        plain.Load();
        plain.Save();
        File.ReadAllText(temp.Combine("plain.json")).ShouldBe("{}");
    }

    [Fact]
    public void Unreadable_admin_files_are_ignored_with_a_message()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("defaults.json"), "[1,2]");
        File.WriteAllText(temp.Combine("policy.json"), "{ broken");
        var store = new SettingsStore(temp.Combine("s.json"), temp.Combine("defaults.json"), temp.Combine("policy.json"));
        var message = store.Load().ShouldNotBeNull();
        message.ShouldContain("defaults.json");
        message.ShouldContain("policy.json");
        store.LockedPaths.ShouldBeEmpty();
    }

    [Fact]
    public void Merge_replaces_non_objects_and_diff_reports_changes()
    {
        var target = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{ "a": { "b": 1, "c": [1] }, "d": 2 }""")!;
        SettingsStore.Merge(target, (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{ "a": { "c": [2] }, "d": { "x": 1 }, "e": null }""")!);
        target.ToJsonString().ShouldBe("""{"a":{"b":1,"c":[2]},"d":{"x":1},"e":null}""");

        var baseline = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{ "a": { "b": 1, "c": [2] }, "d": 3 }""")!;
        SettingsStore.Diff(target, baseline)!.ToJsonString().ShouldBe("""{"d":{"x":1}}"""); // null equals "not set"
        SettingsStore.Diff(baseline, baseline).ShouldBeNull();
        var cleared = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{ "d": null }""")!;
        SettingsStore.Diff(cleared, baseline)!.ToJsonString().ShouldBe("""{"d":null}""");
        Should.Throw<JsonException>(() => SettingsStore.Deserialize("null"));
    }

    [Theory]
    [Feature("UIUX-0081")]
    [InlineData("Ünïcödé 日本語 中文 한국어 العربية Ελληνικά 🦆")]
    public void Unicode_values_round_trip_through_settings(string text)
    {
        using var temp = new TempDir();
        var store = new SettingsStore(temp.Combine("s.json"));
        store.Current.Advanced["name"] = text;
        store.Current.RecentWorkspaces.Add("/home/user/プロジェクト");
        store.Save();
        var reloaded = new SettingsStore(temp.Combine("s.json"));
        reloaded.Load();
        reloaded.Current.Advanced["name"].ShouldBe(text);
        reloaded.Current.RecentWorkspaces.ShouldContain("/home/user/プロジェクト");
    }

    [Fact]
    public void New_sections_have_sensible_defaults()
    {
        var s = new AppSettings();
        s.Tabs.Placement.ShouldBe(TabPlacement.Top);
        s.Tabs.AllowMultipleTabsPerObject.ShouldBeFalse();
        s.Tabs.ClosedTabHistory.ShouldBe(20);
        s.Accessibility.AlwaysShowFocus.ShouldBeFalse();
        s.Text.DefaultEncoding.ShouldBe("utf-8");
        s.Text.WriteBom.ShouldBeFalse();
        s.Text.FallbackEncoding.ShouldBe("windows-1252");
        s.Runtime.HeapHardLimitMb.ShouldBeNull();
        s.Runtime.ServerGc.ShouldBeFalse();
        s.Runtime.ConcurrentGc.ShouldBeTrue();
        s.Runtime.TieredPgo.ShouldBeTrue();
        s.Runtime.Extra.ShouldBeEmpty();
        s.Appearance.GridFontFamily.ShouldBe("Inter");
        s.Appearance.GridFontSize.ShouldBe(12);
        s.Appearance.FallbackFontFamilies.ShouldContain("Noto Sans CJK");
        s.Appearance.BackgroundImageFill.ShouldBe(BackgroundFill.Fill);
        new QuickList().Shortcut.ShouldBeNull();
    }
}

public class SessionTests
{
    [Fact]
    [Feature("UIUX-0011")]
    public void Session_round_trips_windows_tabs_and_tools()
    {
        using var temp = new TempDir();
        var store = new SessionStore(temp.Combine("session.json"));
        store.Load().Windows.ShouldBeEmpty();
        var state = new SessionState
        {
            Windows =
            [
                new WindowSession
                {
                    X = 10, Y = 20, Width = 1200, Height = 800, Maximized = true, Groups = 2, ActiveDocument = "settings",
                    Documents =
                    [
                        new DocumentSession { Kind = "welcome", Id = "welcome", Pinned = true },
                        new DocumentSession { Kind = "settings", Id = "settings", CustomTitle = "Prefs", Group = 1, State = { ["page"] = "keymap" } },
                    ],
                    Tools = [new ToolSession { Id = "log", Visible = false, Side = "bottom" }],
                    SideProportions = { ["left"] = 0.3 },
                },
                new WindowSession(),
            ],
        };
        store.Save(state);

        var loaded = store.Load();
        loaded.Windows.Count.ShouldBe(2);
        var w = loaded.Windows[0];
        (w.X, w.Y, w.Width, w.Height, w.Maximized, w.Groups, w.ActiveDocument).ShouldBe((10d, 20d, 1200d, 800d, true, 2, "settings"));
        w.Documents[0].Pinned.ShouldBeTrue();
        w.Documents[1].CustomTitle.ShouldBe("Prefs");
        w.Documents[1].Group.ShouldBe(1);
        w.Documents[1].State["page"].ShouldBe("keymap");
        w.Tools.Single().Visible.ShouldBeFalse();
        w.Tools.Single().Side.ShouldBe("bottom");
        w.SideProportions["left"].ShouldBe(0.3);
        loaded.Windows[1].Groups.ShouldBe(1);
        new ToolSession().Visible.ShouldBeTrue();
        new ToolSession().Side.ShouldBe("left");

        store.Delete();
        File.Exists(temp.Combine("session.json")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("null")]
    public void Broken_session_gives_an_empty_one(string content)
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Combine("session.json"), content);
        new SessionStore(temp.Combine("session.json")).Load().Windows.ShouldBeEmpty();
    }
}

public class ThemeTests
{
    private static ColorTheme Sample(string name = "Night Owl") => new()
    {
        Name = name,
        Base = "dark",
        Author = "me",
        Colors = { ["Dude.Background"] = "#101418", ["Dude.Accent"] = "#80FFAA00" },
    };

    [Fact]
    [Feature("UIUX-0065")]
    public void Library_saves_lists_duplicates_renames_imports_and_deletes_themes()
    {
        using var temp = new TempDir();
        var library = new ThemeLibrary(temp.Combine("themes"));
        library.List().ShouldBeEmpty();
        library.Directory.ShouldBe(temp.Combine("themes"));

        var file = library.Save(Sample());
        file.ShouldEndWith("night-owl" + ThemeLibrary.Extension);
        File.WriteAllText(temp.Combine("themes", "bad" + ThemeLibrary.Extension), "{ nope");
        File.WriteAllText(temp.Combine("themes", "invalid" + ThemeLibrary.Extension), """{ "name": "", "base": "pink" }""");
        library.List().Select(t => t.Theme.Name).ShouldBe(["Night Owl"]);

        var copy = library.Duplicate(file, "Morning Owl");
        library.List().Select(t => t.Theme.Name).ShouldBe(["Morning Owl", "Night Owl"]);

        var renamed = library.Rename(copy, "Dawn");
        File.Exists(copy).ShouldBeFalse();
        ThemeLibrary.Load(renamed).Name.ShouldBe("Dawn");
        library.Rename(renamed, "Dawn").ShouldBe(renamed); // same name keeps the file
        File.Exists(renamed).ShouldBeTrue();

        var shared = temp.Combine("shared.json");
        File.WriteAllText(shared, JsonSerializer.Serialize(Sample("Shared Theme")));
        library.Import(shared).ShouldBe(library.PathFor("Shared Theme"));
        Path.GetFileName(library.PathFor(" My-Theme_2 (dark) ")).ShouldBe("my-theme_2--dark-" + ThemeLibrary.Extension);

        ThemeLibrary.Delete(renamed);
        library.List().Count.ShouldBe(2);
        ThemeLibrary.Load(file).Colors["Dude.Accent"].ShouldBe("#80FFAA00");
        ThemeLibrary.Load(file).Author.ShouldBe("me");
    }

    [Fact]
    public void Invalid_themes_are_rejected()
    {
        using var temp = new TempDir();
        var library = new ThemeLibrary(temp.Path);
        var bad = new ColorTheme { Name = " ", Base = "blue", Colors = { ["x"] = "red" } };
        bad.Validate().Count.ShouldBe(3);
        Should.Throw<ArgumentException>(() => library.Save(bad));
        Should.Throw<ArgumentNullException>(() => library.Save(null!));
        File.WriteAllText(temp.Combine("null.json"), "null");
        Should.Throw<JsonException>(() => ThemeLibrary.Load(temp.Combine("null.json")));
        new ColorTheme { Name = "ok", Base = "light" }.Validate().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("#112233", true)]
    [InlineData("#AA112233", true)]
    [InlineData("#11223", false)]
    [InlineData("112233", false)]
    [InlineData("#GG2233", false)]
    public void Colours_are_hex(string value, bool valid) => ColorTheme.IsColor(value).ShouldBe(valid);

    [Fact]
    public void Colours_parse_to_argb()
    {
        ColorTheme.ParseColor("#102030").ShouldBe(((byte)0xFF, (byte)0x10, (byte)0x20, (byte)0x30));
        ColorTheme.ParseColor("#80102030").ShouldBe(((byte)0x80, (byte)0x10, (byte)0x20, (byte)0x30));
        Should.Throw<FormatException>(() => ColorTheme.ParseColor("red"));
    }
}

public class TextEncodingTests
{
    [Fact]
    [Feature("UIUX-0073")]
    public void Legacy_code_pages_are_available()
    {
        TextEncodings.Available.Select(e => e.Name).ShouldContain("shift_jis");
        TextEncodings.Available.Select(e => e.Name).ShouldContain("windows-1251");
        TextEncodings.Available[0].CodePage.ShouldBe(65001);
        TextEncodings.Resolve("1252").WebName.ShouldBe("windows-1252");
        TextEncodings.Resolve("latin1").CodePage.ShouldBe(28591);
    }

    [Theory]
    [Feature("UIUX-0073", "UIUX-0081")]
    [InlineData("utf-8", true)]
    [InlineData("utf-8", false)]
    [InlineData("utf-16", true)]
    [InlineData("utf-16BE", true)]
    [InlineData("utf-32", true)]
    public void Unicode_text_round_trips_with_and_without_bom(string encoding, bool bom)
    {
        using var temp = new TempDir();
        const string text = "SELECT 'Olá', '日本語', 'Привет', '🦆';";
        var file = temp.Combine("x.sql");
        TextEncodings.WriteAllText(file, text, encoding, bom);
        var (read, detected) = TextEncodings.ReadAllText(file);
        read.ShouldBe(text);
        detected.CodePage.ShouldBe(TextEncodings.Resolve(encoding).CodePage);
    }

    [Fact]
    [Feature("UIUX-0073")]
    public void Files_without_bom_fall_back_to_the_chosen_code_page()
    {
        using var temp = new TempDir();
        var file = temp.Combine("cyrillic.txt");
        TextEncodings.WriteAllText(file, "Привет", "windows-1251", writeBom: true);
        TextEncodings.ReadAllText(file, "windows-1251").Text.ShouldBe("Привет");
        TextEncodings.ReadAllText(file).Encoding.WebName.ShouldBe("windows-1252");
        TextEncodings.Decode(Encoding.UTF8.GetBytes("ação")).Text.ShouldBe("ação");
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0xEF })]
    [InlineData(new byte[] { 0xEF, 0xBB })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0x00 })]
    [InlineData(new byte[] { 0xEF, 0x00, 0xBF })]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0xFF, 0x00 })]
    [InlineData(new byte[] { 0xFE })]
    [InlineData(new byte[] { 0xFE, 0x00 })]
    [InlineData(new byte[] { 0x00 })]
    [InlineData(new byte[] { 0x00, 0x00 })]
    [InlineData(new byte[] { 0x00, 0x00, 0xFE })]
    [InlineData(new byte[] { 0x00, 0x00, 0xFE, 0x00 })]
    [InlineData(new byte[] { 0x00, 0x00, 0x00, 0xFF })]
    [InlineData(new byte[] { 0x00, 0x01, 0xFE, 0xFF })]
    public void Prefixes_that_only_look_like_a_bom_are_not_one(byte[] bytes) => TextEncodings.DetectBom(bytes).ShouldBeNull();

    [Theory]
    [InlineData("utf-16", false)]
    [InlineData("utf-16BE", false)]
    [InlineData("utf-32", false)]
    [InlineData("utf-32BE", true)]
    [InlineData("iso-8859-1", false)]
    [InlineData("ibm437", false)]
    public void Every_encoding_kind_can_be_written(string encoding, bool bom)
    {
        using var temp = new TempDir();
        var file = temp.Combine("x.txt");
        TextEncodings.WriteAllText(file, "abc", encoding, bom);
        TextEncodings.Resolve(encoding).GetString(File.ReadAllBytes(file)).TrimStart('\uFEFF').ShouldBe("abc");
    }

    [Fact]
    public void Bom_detection_covers_every_unicode_form()
    {
        TextEncodings.DetectBom([0xEF, 0xBB, 0xBF])!.Value.BomLength.ShouldBe(3);
        TextEncodings.DetectBom([0xFF, 0xFE, 0, 0])!.Value.Encoding.CodePage.ShouldBe(12000);
        TextEncodings.DetectBom([0, 0, 0xFE, 0xFF])!.Value.Encoding.CodePage.ShouldBe(12001);
        TextEncodings.DetectBom([0xFF, 0xFE, 0x41])!.Value.Encoding.CodePage.ShouldBe(1200);
        TextEncodings.DetectBom([0xFE, 0xFF])!.Value.Encoding.CodePage.ShouldBe(1201);
        TextEncodings.DetectBom([0x41]).ShouldBeNull();
        TextEncodings.DetectBom([0xFF, 0xFE, 0x00, 0x41])!.Value.Encoding.CodePage.ShouldBe(1200);
        TextEncodings.IsValidUtf8([0xC3, 0x28]).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => TextEncodings.Decode(null!));
    }
}

public class PathInputTests
{
    private static readonly FakePlatform Platform = new() { HomeDirectory = "/home/user", Environment = { ["DATA"] = "/srv/data", ["APPDATA"] = "C:/Roaming" } };

    [Theory]
    [Feature("UIUX-0074")]
    [InlineData("~", "/home/user")]
    [InlineData("~/scripts/a.sql", "/home/user/scripts/a.sql")]
    [InlineData("  \"~/x y\"  ", "/home/user/x y")]
    [InlineData("'/tmp/q'", "/tmp/q")]
    [InlineData("$DATA/dump.sql", "/srv/data/dump.sql")]
    [InlineData("${DATA}x", "/srv/datax")]
    [InlineData("%APPDATA%/DUDE", "C:/Roaming/DUDE")]
    [InlineData("$NOPE/a", "$NOPE/a")]
    [InlineData("100% sure %", "100% sure %")]
    [InlineData("%%", "%%")]
    [InlineData("${}", "${}")]
    [InlineData("${DATA", "${DATA")]
    [InlineData("cost $", "cost $")]
    [InlineData("$-x", "$-x")]
    [InlineData("$DATA_DIR/x", "$DATA_DIR/x")]
    [InlineData("/x/$DATA", "/x//srv/data")]
    [InlineData("~user/x", "~user/x")]
    [InlineData("\"", "\"")]
    public void Expands_home_and_variables(string input, string expected) =>
        PathInput.Expand(input, Platform).ShouldBe(expected.StartsWith("/home/user/", StringComparison.Ordinal) ? Path.Combine("/home/user", expected["/home/user/".Length..]) : expected);

    [Fact]
    public void Windows_style_home_paths_expand_too() =>
        PathInput.Expand(@"~\a", Platform).ShouldBe(Path.Combine("/home/user", "a"));

    [Fact]
    public void Rejects_nulls()
    {
        Should.Throw<ArgumentNullException>(() => PathInput.Expand(null!, Platform));
        Should.Throw<ArgumentNullException>(() => PathInput.Expand("x", null!));
    }
}

public class RuntimeOptionTests
{
    [Fact]
    [Feature("PLAT-0014", "PLAT-0032")]
    public void Runtime_settings_become_dotnet_variables()
    {
        var settings = new RuntimeSettings
        {
            HeapHardLimitMb = 2048,
            ServerGc = true,
            ConcurrentGc = false,
            TieredPgo = false,
            Extra = { ["DOTNET_GCgen0size"] = "4000000", ["PATH"] = "/evil" },
        };
        var env = RuntimeOptions.ToEnvironment(settings);
        env["DOTNET_GCHeapHardLimit"].ShouldBe("80000000");
        env["DOTNET_gcServer"].ShouldBe("1");
        env["DOTNET_gcConcurrent"].ShouldBe("0");
        env["DOTNET_TieredPGO"].ShouldBe("0");
        env["DOTNET_GCgen0size"].ShouldBe("4000000");
        env.ContainsKey("PATH").ShouldBeFalse();
        RuntimeOptions.ToEnvironment(new RuntimeSettings()).ShouldBeEmpty();
        RuntimeOptions.ToEnvironment(new RuntimeSettings { HeapHardLimitMb = 0 }).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => RuntimeOptions.ToEnvironment(null!));
    }

    [Fact]
    [Feature("PLAT-0014", "PLAT-0032")]
    public void Relaunch_happens_once_and_only_when_needed()
    {
        var settings = new RuntimeSettings { ServerGc = true };
        var empty = new Dictionary<string, string>();
        var relaunch = RuntimeOptions.RelaunchEnvironment(settings, empty.GetValueOrDefault).ShouldNotBeNull();
        relaunch["DOTNET_gcServer"].ShouldBe("1");
        relaunch[RuntimeOptions.AppliedMarker].ShouldBe("1");

        var applied = new Dictionary<string, string> { [RuntimeOptions.AppliedMarker] = "1" };
        RuntimeOptions.RelaunchEnvironment(settings, applied.GetValueOrDefault).ShouldBeNull();

        var already = new Dictionary<string, string> { ["DOTNET_gcServer"] = "1" };
        RuntimeOptions.RelaunchEnvironment(settings, already.GetValueOrDefault).ShouldBeNull();
        RuntimeOptions.RelaunchEnvironment(new RuntimeSettings(), empty.GetValueOrDefault).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => RuntimeOptions.RelaunchEnvironment(settings, null!));
    }
}

public class ChannelTests
{
    [Fact]
    [Feature("PLAT-0053")]
    public void Channels_live_side_by_side()
    {
        var linux = new FakePlatform();
        AppPaths.Resolve(linux).Config.ShouldBePath("/home/user/.config/dude");
        AppPaths.Resolve(linux, channel: "preview").Config.ShouldBePath("/home/user/.config/dude-preview");
        AppPaths.Resolve(linux, channel: "preview").SystemConfig.ShouldBePath("/etc/dude-preview");

        var mac = new FakePlatform { Os = OsFamily.MacOS, HomeDirectory = "/Users/u" };
        AppPaths.Resolve(mac, channel: "PREVIEW").Config.ShouldBePath("/Users/u/Library/Application Support/DUDE Preview");
        AppPaths.Resolve(mac).SystemConfig.ShouldBePath("/Library/Application Support/DUDE");

        var windows = new FakePlatform { Os = OsFamily.Windows, HomeDirectory = "/users/u" };
        AppPaths.Resolve(windows, channel: "nightly").Config.ShouldEndWith("DUDE Nightly");
        AppPaths.Resolve(windows).SystemConfig.ShouldBe(Path.Combine(@"C:\ProgramData", "DUDE"));
        windows.Environment["ProgramData"] = "/pd";
        AppPaths.Resolve(windows).SystemConfig.ShouldBe(Path.Combine("/pd", "DUDE"));

        AppPaths.ProductFolder(OsFamily.Linux, " ").ShouldBe("dude");
        AppPaths.ProductFolder(OsFamily.Windows, "Stable").ShouldBe("DUDE");
    }

    [Fact]
    [Feature("UIUX-0017")]
    public void Admin_files_and_session_have_fixed_places()
    {
        var paths = AppPaths.Resolve(new FakePlatform());
        paths.AdminDefaultsFile.ShouldBePath("/etc/dude/defaults.json");
        paths.AdminPolicyFile.ShouldBePath("/etc/dude/policy.json");
        paths.SessionFile.ShouldBePath("/home/user/.config/dude/session.json");
        paths.Themes.ShouldBePath("/home/user/.config/dude/themes");
        var portable = AppPaths.Resolve(new FakePlatform(), portableFlag: true);
        portable.SystemConfig.ShouldBePath("/etc/dude");
        var bare = new AppPaths("/c", "/d", "/k", "/l", Portable: false);
        bare.AdminDefaultsFile.ShouldBeNull();
        bare.AdminPolicyFile.ShouldBeNull();
    }
}

public class KeyboardOnlyTests
{
    [Fact]
    [Feature("UIUX-0059")]
    public void Keyboard_only_preset_reaches_every_pane_without_double_taps()
    {
        var map = new Keymap(KeymapPresets.KeyboardOnly);
        KeymapPresets.ByName("keyboard-only").ShouldBeSameAs(KeymapPresets.KeyboardOnly);
        foreach (var id in new[] { CommandIds.NextPane, CommandIds.PreviousPane, CommandIds.ToggleLeftSidebar, CommandIds.ToggleRightSidebar,
            CommandIds.ToggleBottomPanel, CommandIds.ShowMenu, CommandIds.ShowContextMenu, CommandIds.SearchEverywhere, CommandIds.NextTab })
        {
            map.GesturesFor(id).ShouldNotBeEmpty(id);
        }

        map.Bindings().ShouldAllBe(b => !b.Gesture.Contains(' ', StringComparison.Ordinal) || b.Gesture.Contains('+', StringComparison.Ordinal));
        map.Conflicts().ShouldBeEmpty();
        new Keymap(KeymapPresets.Default).Conflicts().ShouldBeEmpty();
        CommandIds.QuickListNamed("db").ShouldBe("quickList.db");
        Keymap.Normalize("alt+ctrl+1").ShouldBe("Ctrl+Alt+D1");
        var registry = new CommandRegistry();
        registry.Register(new CommandDefinition("quickList.db", "db", "View", () => { }));
        registry.Unregister("quickList.db").ShouldBeTrue();
        registry.Unregister("quickList.db").ShouldBeFalse();
    }
}
