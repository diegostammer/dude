using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Notifications;
using Dude.Core.Search;
using Dude.Core.Settings;

namespace Dude.App.Tests;

public class ShellTests
{
    [AvaloniaFact]
    [Feature("UIUX-0003", "UIUX-0008", "UIUX-0083", "UIUX-0117", "UIUX-0034")]
    public void Main_window_shows_welcome_page_and_dockable_tools()
    {
        using var h = new Harness();
        h.ViewModel.Factory.Documents.VisibleDockables!.ShouldContain(h.ViewModel.Factory.Welcome);
        h.ViewModel.Factory.LeftDock.VisibleDockables!.ShouldContain(h.ViewModel.Factory.Explorer);
        // Like an IDE: explorer and editor open; the other tool windows wait on the edge stripes.
        h.ViewModel.Factory.IsSidebarVisible("right").ShouldBeFalse();
        h.ViewModel.Factory.IsSidebarVisible("bottom").ShouldBeFalse();
        h.ViewModel.LeftStripe.Select(s => (s.Tool.Id, s.IsVisible)).ShouldBe([("explorer", true), ("files", false), ("sqlprojects", false)]);
        h.ViewModel.LeftBottomStripe.Select(s => s.Tool.Id).ShouldBe(["log", "tasks", "history", "services", "todo", "terminal", "dboutput"]);
        h.ViewModel.RightStripe.Select(s => s.Tool.Id).ShouldBe(["properties", "notifications", "templates", "bookmarks"]);
        File.Exists(h.Screenshot("01-welcome-light")).ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("UIUX-0088")]
    public void Welcome_page_can_be_turned_off_for_next_start()
    {
        using var h = new Harness(s => s.Settings.Current.Startup.ShowWelcomeOnStartup = false);
        h.ViewModel.Factory.Documents.VisibleDockables!.ShouldNotContain(h.ViewModel.Factory.Welcome);
        h.ViewModel.ShowWelcome();
        h.ViewModel.Factory.Documents.VisibleDockables!.ShouldContain(h.ViewModel.Factory.Welcome);
        h.ViewModel.Factory.Welcome.ShowOnStartup = true;
        h.Services.Settings.Current.Startup.ShowWelcomeOnStartup.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("UIUX-0060", "UIUX-0018", "UIUX-0010")]
    public void Ctrl_K_opens_search_everywhere_and_enter_runs_the_selected_action()
    {
        using var h = new Harness();
        h.Window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        Harness.Pump();
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        h.ViewModel.Palette.Query = "zoom in";
        h.ViewModel.Palette.Results[0].Title.ShouldBe("Zoom in");
        h.Screenshot("02-search-everywhere");
        h.ViewModel.Palette.Accept();
        h.ViewModel.Palette.IsOpen.ShouldBeFalse();
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(1.1);
    }

    [AvaloniaFact]
    [Feature("UIUX-0021", "UIUX-0118")]
    public void Find_action_lists_only_actions_with_their_shortcuts()
    {
        using var h = new Harness();
        h.Services.Commands.TryExecute(CommandIds.FindAction).ShouldBeTrue();
        h.ViewModel.Palette.Mode.ShouldBe(PaletteMode.Actions);
        h.ViewModel.Palette.Query = "palette";
        var hit = h.ViewModel.Palette.Results.First();
        hit.Kind.ShouldBe(SearchResultKind.Action);
        hit.Shortcut.ShouldBe("Ctrl+Shift+P");
        h.ViewModel.Palette.MoveSelection(1);
        h.ViewModel.Palette.MoveSelection(-1);
        h.ViewModel.Palette.SelectedIndex.ShouldBe(0);
        h.ViewModel.Palette.Close();
    }

    [AvaloniaFact]
    [Feature("UIUX-0020")]
    public void Typing_arithmetic_in_the_palette_shows_the_result_first()
    {
        using var h = new Harness();
        h.ViewModel.OpenPalette(PaletteMode.Actions);
        h.ViewModel.Palette.Query = "6*7";
        h.ViewModel.Palette.Results[0].Title.ShouldBe("= 42");
        h.Screenshot("03-palette-calculator");
    }

    [AvaloniaFact]
    [Feature("UIUX-0029", "UIUX-0120", "UIUX-0066")]
    public void Settings_open_in_a_tab_and_can_be_found_from_search()
    {
        using var h = new Harness();
        h.ViewModel.OpenPalette(PaletteMode.Settings);
        h.ViewModel.Palette.Query = "proxy";
        h.ViewModel.Palette.Results[0].Activate();
        h.ViewModel.Factory.Documents.ActiveDockable.ShouldBe(h.ViewModel.Settings);
        h.ViewModel.Settings.SelectedPage.Id.ShouldBe("network");
        h.ViewModel.Settings.Filter = "accent";
        h.ViewModel.Settings.VisiblePages.Select(p => p.Id).ShouldContain("appearance");
        h.ViewModel.Settings.VisiblePages.Select(p => p.Id).ShouldNotContain("network");
        h.ViewModel.Settings.Filter = string.Empty;
        foreach (var page in h.ViewModel.Settings.Pages)
        {
            h.ViewModel.Settings.SelectedPage = page;
            h.Screenshot($"10-settings-{page.Id}");
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0037", "UIUX-0057", "UIUX-0135")]
    public void Theme_changes_apply_immediately_including_high_contrast()
    {
        using var h = new Harness();
        var app = Avalonia.Application.Current!;
        h.ViewModel.Settings.Theme = ThemeMode.Dark;
        app.RequestedThemeVariant.ShouldBe(ThemeVariant.Dark);
        h.Screenshot("04-welcome-dark");
        h.ViewModel.Settings.Theme = ThemeMode.HighContrastDark;
        app.RequestedThemeVariant.ShouldBe(ThemeService.HighContrastDark);
        h.Screenshot("05-welcome-high-contrast");
        h.ViewModel.Settings.Theme = ThemeMode.System;
        app.RequestedThemeVariant.ShouldBe(ThemeVariant.Default);
        h.ViewModel.Settings.AccentColor = "#2E86DE";
        app.Resources["DudeAccentColor"].ShouldBe(Avalonia.Media.Color.Parse("#2E86DE"));
        h.ViewModel.Settings.Theme = ThemeMode.Light;
    }

    [AvaloniaFact]
    [Feature("UIUX-0058", "UIUX-0082", "UIUX-0123", "UIUX-0129", "UIUX-0041")]
    public void Interface_switches_to_brazilian_portuguese_live()
    {
        using var h = new Harness();
        h.ViewModel.Settings.Language = Loc.Languages.First(l => l.Key == "pt-BR");
        Loc.Instance.Language.ShouldBe("pt-BR");
        Loc.Instance["Welcome.Title"].ShouldBe("E aí, dude.");
        h.Screenshot("06-welcome-pt-BR");
    }

    /// <summary>English, Spanish, Portuguese, the 20 most spoken languages and every national language of Europe.</summary>
    public static readonly string[] RequiredLanguages =
    [
        // Most spoken (Ethnologue, total speakers); dialect entries use their written standard.
        "en", "zh-Hans", "zh-Hant", "hi", "es", "ar", "fr", "bn", "pt-BR", "pt-PT", "ru", "ur", "id", "de", "ja", "pcm",
        "mr", "te", "tr", "ta", "vi", "ko",
        // Europe: the 24 EU languages and the other national and co-official languages.
        "bg", "hr", "cs", "da", "nl", "et", "fi", "el", "hu", "ga", "it", "lv", "lt", "mt", "pl", "ro", "sk", "sl", "sv",
        "nb", "is", "uk", "be", "sr-Cyrl", "sr-Latn", "bs", "mk", "sq", "lb", "rm", "fo", "ka", "hy", "az", "ca", "eu", "gl", "cy",
    ];

    [AvaloniaFact]
    [Feature("UIUX-0058", "UIUX-0073")]
    public void Every_required_language_ships_complete()
    {
        Loc.Instance.Codes.ShouldBe(RequiredLanguages, ignoreOrder: true);
        var placeholder = new System.Text.RegularExpressions.Regex(@"\{\d+\}");
        foreach (var code in Loc.Instance.Codes)
        {
            Loc.Instance.MissingKeys(code).ShouldBeEmpty($"missing in {code}");
            Loc.Instance.ExtraKeys(code).ShouldBeEmpty($"stale keys in {code}");
            foreach (var key in Loc.Instance.MissingKeys("en").Concat(EnglishKeys()))
            {
                var english = placeholder.Matches(Loc.Instance.Raw("en", key)!).Select(m => m.Value).Order();
                placeholder.Matches(Loc.Instance.Raw(code, key)!).Select(m => m.Value).Order().ShouldBe(english, $"{code}: {key}");
            }

            Loc.Instance.Raw(code, "Language.Direction").ShouldBeOneOf("ltr", "rtl");
        }

        Loc.Languages[0].Key.ShouldBe("system");
        Loc.Languages.Select(l => l.Value).ShouldContain("Deutsch (German)");
        Loc.Languages.Select(l => l.Value).ShouldContain("English");
        Loc.Languages.Count.ShouldBe(RequiredLanguages.Length + 1);
    }

    private static IEnumerable<string> EnglishKeys() =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            typeof(Loc).Assembly.GetManifestResourceStream("Dude.App.Localization.en.json")!)!.Keys;

    [AvaloniaTheory]
    [Feature("UIUX-0058")]
    [InlineData("pt", "pt-BR")]
    [InlineData("pt-PT", "pt-PT")]
    [InlineData("pt-AO", "pt-PT")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh", "zh-Hans")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("sr", "sr-Cyrl")]
    [InlineData("sr-Latn-RS", "sr-Latn")]
    [InlineData("sr-ME", "sr-Latn")]
    [InlineData("nn", "nb")]
    [InlineData("no", "nb")]
    [InlineData("fr-CA", "fr")]
    [InlineData("es-MX", "es")]
    [InlineData("de-AT", "de")]
    [InlineData("xx-YY", "en")]
    [InlineData("system", "en")]
    public void Os_languages_resolve_to_the_closest_table(string requested, string expected) =>
        Loc.Instance.Resolve(requested).ShouldBe(expected);

    [AvaloniaFact]
    public void Unknown_keys_fall_back_to_the_key() => Loc.Instance["No.Such.Key"].ShouldBe("No.Such.Key");

    [AvaloniaTheory]
    [Feature("UIUX-0058", "UIUX-0081")]
    [InlineData("ar", true)]
    [InlineData("ur", true)]
    [InlineData("ja", false)]
    [InlineData("hi", false)]
    [InlineData("uk", false)]
    [InlineData("el", false)]
    [InlineData("ka", false)]
    [InlineData("zh-Hans", false)]
    public void Languages_render_and_right_to_left_scripts_mirror_the_window(string code, bool rtl)
    {
        using var h = new Harness();
        h.ViewModel.Settings.Language = Loc.Languages.First(l => l.Key == code);
        Harness.Pump();
        Loc.Instance.IsRightToLeft.ShouldBe(rtl);
        h.Window.FlowDirection.ShouldBe(rtl ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight);
        h.ViewModel.Factory.Welcome.Title.ShouldNotBe("Welcome");
        h.ViewModel.Factory.Welcome.Actions[0].Title.ShouldBe(Loc.Instance["Cmd.OpenWorkspace"]);
        h.ViewModel.Factory.Explorer.Title.ShouldBe(Loc.Instance["Explorer.Title"]);
        h.Screenshot($"30-language-{code}");
    }

    [AvaloniaFact]
    [Feature("UIUX-0098", "UIUX-0035")]
    public void Focus_mode_hides_tool_windows_and_restores_them()
    {
        using var h = new Harness();
        h.Services.Commands.TryExecute(CommandIds.ToggleFocusMode);
        h.ViewModel.IsFocusMode.ShouldBeTrue();
        h.ViewModel.Factory.LeftDock.VisibleDockables!.ShouldBeEmpty();
        h.Screenshot("07-focus-mode");
        h.Services.Commands.TryExecute(CommandIds.ToggleFocusMode);
        h.ViewModel.Factory.LeftDock.VisibleDockables!.ShouldContain(h.ViewModel.Factory.Explorer);
        // Like an IDE: explorer and editor open; the other tool windows wait on the edge stripes.
        h.ViewModel.Factory.IsSidebarVisible("right").ShouldBeFalse();
        h.ViewModel.Factory.IsSidebarVisible("bottom").ShouldBeFalse();
        h.ViewModel.LeftStripe.Select(s => (s.Tool.Id, s.IsVisible)).ShouldBe([("explorer", true), ("files", false), ("sqlprojects", false)]);
        h.ViewModel.LeftBottomStripe.Select(s => s.Tool.Id).ShouldBe(["log", "tasks", "history", "services", "todo", "terminal", "dboutput"]);
        h.ViewModel.RightStripe.Select(s => s.Tool.Id).ShouldBe(["properties", "notifications", "templates", "bookmarks"]);
    }

    [AvaloniaFact]
    [Feature("UIUX-0115", "UIUX-0036", "UIUX-0039")]
    public void Presenter_mode_enlarges_and_announces_actions()
    {
        using var h = new Harness();
        h.ViewModel.ZoomText.ShouldBe("100%");
        h.Services.Commands.TryExecute(CommandIds.TogglePresenterMode);
        h.ViewModel.EffectiveZoom.ShouldBe(1.5);
        h.Services.Commands.TryExecute(CommandIds.ShowLog);
        h.ViewModel.ActionOverlay.ShouldBe("Show log  ·  Ctrl+Shift+L");
        h.Screenshot("08-presenter-mode");
        h.Services.Commands.TryExecute(CommandIds.TogglePresenterMode);
        h.ViewModel.ZoomIn();
        h.ViewModel.ZoomOut();
        h.ViewModel.ZoomOut();
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(0.9);
        h.ViewModel.ZoomReset();
        h.ViewModel.SetZoom(10);
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(3.0);
    }

    [AvaloniaFact]
    [Feature("UIUX-0042", "UIUX-0004", "UIUX-0071")]
    public void Notifications_show_toasts_badge_and_history()
    {
        using var h = new Harness();
        h.Services.Notifications.Post("Exported", "42 rows written", NotificationSeverity.Success);
        h.Services.Notifications.Post("Slow query", "Took 12 s", NotificationSeverity.Warning);
        Harness.Pump();
        h.ViewModel.Toasts.Count.ShouldBe(2);
        h.ViewModel.UnreadCount.ShouldBe(2);
        h.Screenshot("09-toasts");
        h.ViewModel.ShowTool("notifications");
        h.ViewModel.UnreadCount.ShouldBe(0);
        h.ViewModel.Factory.NotificationsTool.Items.Count.ShouldBe(2);
        h.ViewModel.Toasts[0].DismissCommand.Execute(null);
        h.ViewModel.Toasts.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    [Feature("UIUX-0056")]
    public async Task Background_tasks_appear_in_the_tasks_window()
    {
        using var h = new Harness();
        var gate = new TaskCompletionSource();
        var task = h.Services.Tasks.Run("Long export", async (p, token) =>
        {
            p.Report(0.4);
            await gate.Task.WaitAsync(token);
        });
        Harness.Pump();
        h.ViewModel.ShowTool("tasks");
        var row = h.ViewModel.Factory.TasksTool.Items.Single();
        row.Title.ShouldBe("Long export");
        row.Percent.ShouldBe(40);
        row.CanCancel.ShouldBeTrue();
        h.Screenshot("11-background-tasks");
        row.CancelCommand.Execute(null);
        await task.Completion;
        Harness.Pump();
        h.ViewModel.Factory.TasksTool.Items.Single().State.ShouldBe("Cancelled");
    }

    [AvaloniaFact]
    [Feature("UIUX-0136", "UIUX-0091")]
    public void Log_window_shows_live_entries()
    {
        using var h = new Harness();
        var logger = h.Services.LoggerFactory.CreateLogger("Test");
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "hello from the test");
        Harness.Pump();
        h.ViewModel.Factory.LogTool.Entries.ShouldContain(e => e.Message == "hello from the test");
        h.ViewModel.Settings.LogLevel = Microsoft.Extensions.Logging.LogLevel.Warning;
        h.Services.Logs.MinimumLevel.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [AvaloniaFact]
    [Feature("UIUX-0009", "UIUX-0130", "UIUX-0031")]
    public void Keymap_editor_rebinds_shortcuts_and_flags_conflicts()
    {
        using var h = new Harness();
        var settings = h.ViewModel.Settings;
        settings.SelectedShortcut = settings.Shortcuts.Single(r => r.CommandId == CommandIds.ShowLog);
        settings.SelectedShortcut.Gestures = "shift+ctrl+p";
        settings.ApplyShortcut();
        h.Services.Settings.Current.Shortcuts[CommandIds.ShowLog].ShouldBe(["Ctrl+Shift+P"]);
        settings.Shortcuts.Single(r => r.CommandId == CommandIds.ShowLog).HasConflict.ShouldBeTrue();
        settings.KeymapPreset = "Emacs-style";
        h.Services.Keymap.GesturesFor(CommandIds.Exit).ShouldBe(["Ctrl+X Ctrl+C"]);
        settings.ResetShortcuts();
        h.Services.Settings.Current.Shortcuts.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0053", "UIUX-0067", "UIUX-0033")]
    public void Classic_layout_shows_the_menu_bar()
    {
        using var h = new Harness();
        h.ViewModel.IsClassicLayout.ShouldBeFalse();
        h.ViewModel.Settings.ClassicLayout = true;
        Harness.Pump();
        h.Window.FindControl<Menu>("ClassicMenu")?.IsVisible.ShouldBeTrue();
        h.ViewModel.IsClassicLayout.ShouldBeTrue();
        h.Screenshot("12-classic-layout");
    }

    [AvaloniaFact]
    [Feature("UIUX-0052")]
    public void Opening_a_folder_creates_a_trusted_workspace_and_shows_its_name()
    {
        using var h = new Harness();
        var folder = Path.Combine(h.Root, "sales-db");
        h.ViewModel.OpenWorkspaceFolder(folder);
        h.ViewModel.WorkspaceName.ShouldBe("sales-db");
        h.Services.Settings.Current.RecentWorkspaces[0].ShouldBe(folder);
        h.Services.Workspaces.Distrust(folder);
        h.ViewModel.OpenWorkspaceFolder(folder);
        h.Services.Notifications.History[0].Title.ShouldBe("Untrusted workspace");
    }

    [AvaloniaFact]
    [Feature("UIUX-0046", "PLAT-0017", "PLAT-0015")]
    public async Task Diagnostics_page_exports_settings_bundles_logs_and_clears_caches()
    {
        using var h = new Harness();
        var s = h.ViewModel.Settings;
        var export = Path.Combine(h.Root, "exported.json");
        s.ExportSettings(export);
        File.Exists(export).ShouldBeTrue();
        s.UiFontSize = 15;
        s.ImportSettings(export);
        h.Services.Settings.Current.Appearance.UiFontSize.ShouldBe(13);
        File.WriteAllText(Path.Combine(h.Services.Paths.Cache, "x.bin"), "1234");
        s.ClearCaches();
        Directory.GetFiles(h.Services.Paths.Cache).ShouldBeEmpty();
        s.CreateSupportBundle();
        await Task.WhenAll(h.Services.Tasks.Tasks.Select(t => t.Completion));
        Directory.GetFiles(h.Services.Paths.Logs, "dude-support-*.zip").ShouldHaveSingleItem();
        s.ResetSettings();
        h.Services.Settings.Current.Appearance.UiFontSize.ShouldBe(13);
    }

    [AvaloniaFact]
    [Feature("UIUX-0049", "UIUX-0050", "UIUX-0051", "UIUX-0048", "PLAT-0006", "UIUX-0063", "UIUX-0090", "UIUX-0119")]
    public void Every_settings_page_persists_its_options()
    {
        using var h = new Harness();
        var s = h.ViewModel.Settings;
        s.PasswordStorage = PasswordStorage.MasterPassword;
        s.ProxyMode = ProxyMode.Manual;
        s.IsManualProxy.ShouldBeTrue();
        s.ProxyHost = "proxy.local";
        s.ProxyPort = 3128;
        s.ProxyBypass = "localhost, *.corp";
        s.TrustedCertificates = "/etc/ca.pem\n/etc/other.pem";
        s.ShowWelcomeOnStartup = false;
        s.RestoreLayout = false;
        s.AllowMultipleInstances = true;
        s.ReopenLastWorkspace = false;
        s.PresenterScalePercent = 200;
        s.ShowActionOverlay = true;
        s.PreviewFeatures = true;
        s.AdvancedOptions = "grid.maxRows = 500\nbad line\neditor.tabs = 4";
        s.AutoCloseSeconds = 10;
        s.ShowToasts = false;
        s.MutedGroups = "diagnostics, files";
        s.EditorFontFamily = "Fira Code";
        s.EditorFontSize = 15;
        s.UiFontFamily = "Inter";
        s.ZoomPercent = 120;
        s.BackgroundImageFile = "/tmp/none.png";
        s.BackgroundImageOpacity = 30;
        s.CustomThemeFile = "/tmp/theme.json";
        h.Services.Settings.Current.SuppressedConfirmations.Add("app.exit");
        s.SuppressedConfirmationCount.ShouldBe(1);
        s.ResetConfirmations();

        var saved = new SettingsStore(h.Services.Paths.SettingsFile);
        saved.Load();
        var c = saved.Current;
        c.Security.PasswordStorage.ShouldBe(PasswordStorage.MasterPassword);
        c.Proxy.Host.ShouldBe("proxy.local");
        c.Proxy.Port.ShouldBe(3128);
        c.Proxy.Bypass.ShouldBe(["localhost", "*.corp"]);
        c.Security.TrustedCertificateFiles.Count.ShouldBe(2);
        c.Startup.AllowMultipleInstances.ShouldBeTrue();
        c.Presentation.PresenterScale.ShouldBe(2);
        c.Advanced.ShouldBe(new Dictionary<string, string> { ["grid.maxRows"] = "500", ["editor.tabs"] = "4" });
        c.Notifications.MutedGroups.ShouldBe(["diagnostics", "files"]);
        c.Appearance.Zoom.ShouldBe(1.2);
        c.Appearance.BackgroundImageOpacity.ShouldBe(0.3);
        c.SuppressedConfirmations.ShouldBeEmpty();
        s.AdvancedOptions.ShouldContain("editor.tabs = 4");
    }
}

public class KeyRouterTests
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (KeyRouter Router, List<string> Ran, FakeClock Clock) Create(string keymap = "Default")
    {
        var registry = new CommandRegistry();
        var ran = new List<string>();
        foreach (var id in new[] { CommandIds.SearchEverywhere, CommandIds.CommandPalette, CommandIds.Exit, CommandIds.ZoomIn })
        {
            registry.Register(new CommandDefinition(id, id, "t", () => ran.Add(id)));
        }

        var clock = new FakeClock();
        return (new KeyRouter(() => new Keymap(KeymapPresets.ByName(keymap)), registry, clock), ran, clock);
    }

    [Fact]
    [Feature("UIUX-0001")]
    public void Single_gestures_run_their_command()
    {
        var (router, ran, _) = Create();
        router.Handle(Key.P, KeyModifiers.Control | KeyModifiers.Shift).ShouldBeTrue();
        router.Handle(Key.OemPlus, KeyModifiers.Control).ShouldBeTrue();
        router.Handle(Key.Q, KeyModifiers.None).ShouldBeFalse();
        ran.ShouldBe([CommandIds.CommandPalette, CommandIds.ZoomIn]);
    }

    [Fact]
    public void Two_step_chords_run_after_the_second_gesture()
    {
        var (router, ran, _) = Create("Emacs-style");
        router.Handle(Key.X, KeyModifiers.Control).ShouldBeTrue();
        ran.ShouldBeEmpty();
        router.Handle(Key.C, KeyModifiers.Control).ShouldBeTrue();
        ran.ShouldBe([CommandIds.Exit]);
    }

    [Fact]
    [Feature("UIUX-0018")]
    public void Double_shift_opens_search_everywhere_in_the_ide_keymap()
    {
        var (router, ran, clock) = Create("IDE-style");
        router.Handle(Key.LeftShift, KeyModifiers.Shift).ShouldBeFalse();
        clock.Now += TimeSpan.FromMilliseconds(200);
        router.Handle(Key.LeftShift, KeyModifiers.Shift).ShouldBeTrue();
        ran.ShouldBe([CommandIds.SearchEverywhere]);
        router.Handle(Key.LeftShift, KeyModifiers.Shift).ShouldBeFalse();
        clock.Now += TimeSpan.FromSeconds(2);
        router.Handle(Key.LeftShift, KeyModifiers.Shift).ShouldBeFalse();
        router.Handle(Key.LeftCtrl, KeyModifiers.Control).ShouldBeFalse();
        router.Handle(Key.LeftAlt, KeyModifiers.Alt | KeyModifiers.Shift).ShouldBeFalse();

        // Some platforms report the modifier itself as already released: the double tap still counts.
        clock.Now += TimeSpan.FromSeconds(2);
        router.Handle(Key.RightShift, KeyModifiers.None).ShouldBeFalse();
        clock.Now += TimeSpan.FromMilliseconds(200);
        router.Handle(Key.RightShift, KeyModifiers.None).ShouldBeTrue();
        ran.ShouldBe([CommandIds.SearchEverywhere, CommandIds.SearchEverywhere]);
    }

    [Theory]
    [InlineData(Key.OemComma, "Comma")]
    [InlineData(Key.OemMinus, "Minus")]
    [InlineData(Key.OemPeriod, "Period")]
    [InlineData(Key.Return, "Enter")]
    [InlineData(Key.Back, "Backspace")]
    [InlineData(Key.OemPipe, "Backslash")]
    [InlineData(Key.OemQuestion, "Slash")]
    [InlineData(Key.F5, "F5")]
    public void Keys_are_named_like_the_keymap(Key key, string name) => KeyRouter.KeyName(key).ShouldBe(name);

    [Fact]
    public void Chords_list_modifiers_in_canonical_order() =>
        KeyRouter.ToChord(Key.A, KeyModifiers.Meta | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Control).ShouldBe("Ctrl+Alt+Shift+Meta+A");
}
