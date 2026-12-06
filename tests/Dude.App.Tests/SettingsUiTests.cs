using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Notifications;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>Every option on every settings page, set by the user in the Settings tab, with its effect checked.</summary>
public class SettingsUiTests
{
    private static string T(string key) => Loc.Instance[key];

    private static AppSettings S(Harness h) => h.Services.Settings.Current;

    /// <summary>The settings as saved on disk (what the next start reads).</summary>
    private static AppSettings Saved(Harness h)
    {
        var store = new SettingsStore(h.Services.Paths.SettingsFile);
        store.Load();
        return store.Current;
    }

    [AvaloniaFact]
    [Feature("UIUX-0037", "UIUX-0057", "UIUX-0135", "UIUX-0070", "UIUX-0039", "UIUX-0066", "UIUX-0038", "UIUX-0053", "UIUX-0014")]
    public void Appearance_page_sets_theme_accent_fonts_zoom_background_and_layout()
    {
        using var h = new Harness();
        var u = new User(h);
        var app = Application.Current!;
        u.OpenSettingsPage(T("Settings.Page.Appearance"));
        h.ViewModel.Factory.ActiveDocument.ShouldBe(h.ViewModel.Settings);

        u.Pick(T("Settings.Theme"), "Dark");
        app.RequestedThemeVariant.ShouldBe(ThemeVariant.Dark);
        u.Pick(T("Settings.Theme"), "HighContrastLight");
        app.RequestedThemeVariant.ShouldBe(ThemeService.HighContrastLight);
        u.Pick(T("Settings.Theme"), "HighContrastDark");
        app.RequestedThemeVariant.ShouldBe(ThemeService.HighContrastDark);
        u.Pick(T("Settings.Theme"), "Light");
        app.RequestedThemeVariant.ShouldBe(ThemeVariant.Light);

        u.Fill(T("Settings.Accent"), "#2E86DE");
        app.Resources["DudeAccentColor"].ShouldBe(Color.Parse("#2E86DE"));

        u.Fill(T("Settings.UiFont"), "DejaVu Sans");
        h.ViewModel.UiFontFamily.ShouldStartWith("DejaVu Sans");
        u.SetNumber(T("Settings.UiFontSize"), 15);
        h.Window.FontSize.ShouldBe(15);
        u.Fill(T("Settings.UiFont"), "Inter");

        u.Fill(T("Settings.EditorFont"), "Fira Code");
        app.Resources["DudeEditorFontFamily"].ShouldBe(new FontFamily("Fira Code"));
        u.SetNumber(T("Settings.EditorFontSize"), 16);
        ((double)app.Resources["DudeEditorFontSize"]!).ShouldBe(16);

        u.Fill(T("Settings.GridFont"), "Noto Sans");
        ((FontFamily)app.Resources["DudeGridFontFamily"]!).Name.ShouldStartWith("Noto Sans");
        u.SetNumber(T("Settings.GridFontSize"), 11);
        ((double)app.Resources["DudeGridFontSize"]!).ShouldBe(11);
        u.Fill(T("Settings.FallbackFonts"), "Noto Sans CJK JP");
        h.ViewModel.UiFontFamily.ShouldEndWith("Noto Sans CJK JP");

        u.Click(u.Find<Slider>(T("Settings.Zoom")));
        S(h).Appearance.Zoom.ShouldNotBe(1.0);
        h.ViewModel.ZoomText.ShouldBe($"{S(h).Appearance.Zoom * 100:0}%");
        u.Click(u.Find<Button>(T("Cmd.ZoomReset"))); // the zoom shown in the status bar resets it
        S(h).Appearance.Zoom.ShouldBe(1.0);

        var image = Path.Combine(Harness.RepoRoot, "src", "Dude.App", "Assets", "dude.png");
        u.Fill(T("Settings.BackgroundImage"), image);
        h.ViewModel.BackgroundBrush.ShouldNotBeNull();
        u.SetNumber(T("Settings.Opacity"), 30);
        h.ViewModel.BackgroundBrush!.Opacity.ShouldBe(0.3, 0.001);
        u.Pick(T("Settings.BackgroundFill"), "Tile");
        ((ImageBrush)h.ViewModel.BackgroundBrush!).TileMode.ShouldBe(TileMode.Tile);
        h.Screenshot("40-settings-appearance-background");
        u.Fill(T("Settings.BackgroundImage"), string.Empty);
        h.ViewModel.BackgroundBrush.ShouldBeNull();

        u.Check(T("Settings.ClassicLayout"));
        h.Window.FindControl<Menu>("ClassicMenu")!.IsVisible.ShouldBeTrue();
        u.Check(T("Settings.ClassicLayout"), false);
        h.Window.FindControl<Menu>("ClassicMenu")!.IsVisible.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("UIUX-0065", "UIUX-0037")]
    public void Custom_themes_are_made_edited_live_renamed_and_deleted_in_the_appearance_page()
    {
        using var h = new Harness();
        var u = new User(h);
        var app = Application.Current!;
        u.OpenSettingsPage(T("Settings.Page.Appearance"));
        u.Fill(T("Settings.ThemeName"), "Ocean");
        u.Click(T("Settings.ThemeNew"));
        S(h).Appearance.CustomThemeFile.ShouldNotBeNull().ShouldEndWith("ocean.dude-theme.json");
        h.ViewModel.Settings.IsEditingTheme.ShouldBeTrue();
        u.Find<StackPanel>("ThemeEditor").IsVisible.ShouldBeTrue();

        // Each colour has a swatch and a hex box; a valid colour applies at once (live preview).
        u.Fill(Loc.Instance.Format("Settings.ThemeColorFor", "surface"), "#102030");
        ((SolidColorBrush)app.Resources["DudeSurfaceBrush"]!).Color.ShouldBe(Color.Parse("#102030"));
        Dude.Core.Appearance.ThemeLibrary.Load(S(h).Appearance.CustomThemeFile!).Colors["surface"].ShouldBe("#102030");
        u.Pick(T("Settings.ThemeBase"), "dark");
        app.RequestedThemeVariant.ShouldBe(ThemeVariant.Dark);
        u.Fill(T("Settings.ThemeAuthor"), "Ada");
        Dude.Core.Appearance.ThemeLibrary.Load(S(h).Appearance.CustomThemeFile!).Author.ShouldBe("Ada");
        h.Screenshot("41-settings-theme-editor");

        // An invalid colour is reported and not applied; clearing a colour removes it from the theme.
        u.Fill(Loc.Instance.Format("Settings.ThemeColorFor", "text"), "#12");
        u.Find<TextBlock>("ThemeErrors").IsVisible.ShouldBeTrue();
        u.Find<TextBlock>("ThemeErrors").Text.ShouldNotBeNull().ShouldContain("text");
        u.Fill(Loc.Instance.Format("Settings.ThemeColorFor", "text"), string.Empty);
        u.TryFind<TextBlock>("ThemeErrors").ShouldBeNull();
        Dude.Core.Appearance.ThemeLibrary.Load(S(h).Appearance.CustomThemeFile!).Colors.ShouldNotContainKey("text");

        u.Fill(T("Settings.ThemeName"), "Deep sea");
        u.Click(T("Settings.ThemeDuplicate"));
        S(h).Appearance.CustomThemeFile.ShouldNotBeNull().ShouldEndWith("deep-sea.dude-theme.json");
        u.Fill(T("Settings.ThemeName"), "Abyss");
        u.Click(T("Settings.ThemeRename"));
        S(h).Appearance.CustomThemeFile.ShouldNotBeNull().ShouldEndWith("abyss.dude-theme.json");
        File.Exists(Path.Combine(h.Services.Paths.Themes, "deep-sea.dude-theme.json")).ShouldBeFalse();
        u.Pick(T("Settings.CustomTheme"), "Ocean");
        S(h).Appearance.CustomThemeFile.ShouldNotBeNull().ShouldEndWith("ocean.dude-theme.json");
        // Deleting asks; "Don't ask again" turns the question off until "Ask again" (Advanced page).
        u.Click(T("Settings.ThemeDelete"));
        h.ViewModel.Confirm.Message.ShouldBe(Loc.Instance.Format("Settings.ThemeDeleteConfirm", "Ocean"));
        u.Click(u.Find<Button>(T("Common.No")));
        S(h).Appearance.CustomThemeFile.ShouldNotBeNull();
        u.Click(T("Settings.ThemeDelete"));
        u.Check(T("Confirm.DontAsk"));
        u.Click(u.Find<Button>(T("Common.Yes")));
        S(h).SuppressedConfirmations.ShouldBe(["settings.deleteTheme"]);
        S(h).Appearance.CustomThemeFile.ShouldBeNull();
        File.Exists(Path.Combine(h.Services.Paths.Themes, "ocean.dude-theme.json")).ShouldBeFalse();
        u.TryFind<StackPanel>("ThemeEditor").ShouldBeNull();
        u.Pick(T("Settings.CustomTheme"), "Abyss");
        u.Click(T("Settings.ThemeDelete"));
        h.ViewModel.Confirm.IsOpen.ShouldBeFalse("the question was turned off");
        S(h).Appearance.CustomThemeFile.ShouldBeNull();
        u.Fill(T("Settings.ThemeName"), "Sand");
        u.Click(T("Settings.ThemeNew"));
        u.Pick(T("Settings.CustomTheme"), T("Settings.NoCustomTheme"));
        S(h).Appearance.CustomThemeFile.ShouldBeNull();

        u.OpenSettingsPage(T("Settings.Page.Advanced"));
        u.Click(T("Settings.ResetConfirmations"));
        S(h).SuppressedConfirmations.ShouldBeEmpty();
        u.OpenSettingsPage(T("Settings.Page.Appearance"));
        u.Pick(T("Settings.CustomTheme"), "Sand");
        u.Click(T("Settings.ThemeDelete"));
        h.ViewModel.Confirm.IsOpen.ShouldBeTrue("the question is asked again");
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Confirm.IsOpen.ShouldBeFalse();
        S(h).Appearance.CustomThemeFile.ShouldNotBeNull();
    }

    [AvaloniaFact]
    [Feature("UIUX-0058", "UIUX-0041", "UIUX-0073", "UIUX-0129")]
    public void Language_page_switches_the_interface_and_sets_the_encodings_files_use()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.PickScrolling(T("Settings.Language"), "Deutsch (German)");
        Loc.Instance.Language.ShouldBe("de");
        S(h).Language.ShouldBe("de");
        u.Find<TextBlock>(Loc.Instance["Settings.Page.Language"]).ShouldNotBeNull();
        h.Screenshot("42-settings-language-german");
        u.PickScrolling(T("Settings.Language"), "English");
        Loc.Instance.Language.ShouldBe("en");

        string Display(string name) => Dude.Core.Text.TextEncodings.Available.Single(e => e.Name == name).DisplayName;

        // New files are written in the default encoding.
        u.PickScrolling(T("Settings.Encoding"), Display("windows-1252"));
        S(h).Text.DefaultEncoding.ShouldBe("windows-1252");
        u.Press(PhysicalKey.N, RawInputModifiers.Control);
        h.ViewModel.ActiveEncoding.ShouldBe("WINDOWS-1252");
        u.Find<TextBlock>("StatusEncoding").Text.ShouldBe("WINDOWS-1252");
        u.Click(u.Find<TextBox>("FileText"));
        u.Type("café");
        var latin = Path.Combine(h.Root, "latin.sql");
        dialogs.SaveAs.Enqueue(latin);
        u.Press(PhysicalKey.S, RawInputModifiers.Control);
        File.ReadAllBytes(latin).ShouldBe([0x63, 0x61, 0x66, 0xE9]);

        // A byte-order mark is written for UTF encodings when asked.
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.PickScrolling(T("Settings.Encoding"), Display("utf-8"));
        u.Check(T("Settings.WriteBom"));
        S(h).Text.WriteBom.ShouldBeTrue();
        u.Press(PhysicalKey.N, RawInputModifiers.Control);
        u.Click(u.Find<TextBox>("FileText"));
        u.Type("ação");
        var utf = Path.Combine(h.Root, "utf.sql");
        dialogs.SaveAs.Enqueue(utf);
        u.Press(PhysicalKey.S, RawInputModifiers.Control);
        File.ReadAllBytes(utf)[..3].ShouldBe([0xEF, 0xBB, 0xBF]);

        // Files that are not UTF-8 are read with the fallback encoding.
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.PickScrolling(T("Settings.FallbackEncoding"), Display("windows-1251"));
        S(h).Text.FallbackEncoding.ShouldBe("windows-1251");
        var cyrillic = Path.Combine(h.Root, "cyrillic.sql");
        Dude.Core.Text.TextEncodings.WriteAllText(cyrillic, "SELECT 'Привет';", "windows-1251", writeBom: false);
        u.Press(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        u.SelectAllAndType(cyrillic);
        u.Press(PhysicalKey.Enter);
        var file = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        file.Text.ShouldBe("SELECT 'Привет';");
        file.EncodingName.ShouldBe("windows-1251");
    }

    [AvaloniaFact]
    [Feature("UIUX-0068", "UIUX-0102", "UIUX-0133", "UIUX-0059", "UIUX-0042", "UIUX-0004", "UIUX-0049")]
    public void Tabs_accessibility_notifications_and_passwords_pages_take_effect()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Pick(T("Settings.TabPlacement"), "Left");
        h.ViewModel.Factory.Documents.TabsLayout.ShouldBe(Dock.Model.Core.DocumentTabLayout.Left);
        u.Pick(T("Settings.TabPlacement"), "Top");
        h.ViewModel.Factory.Documents.TabsLayout.ShouldBe(Dock.Model.Core.DocumentTabLayout.Top);

        // One object, several tabs; and how many closed tabs are remembered.
        var file = Path.Combine(h.Root, "twice.sql");
        File.WriteAllText(file, "select 1;");
        void OpenFile()
        {
            u.Press(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
            u.SelectAllAndType(file);
            u.Press(PhysicalKey.Enter);
        }

        OpenFile();
        OpenFile();
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(1);
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Check(T("Settings.MultipleTabs"));
        OpenFile();
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(2);
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.SetNumber(T("Settings.ClosedTabHistory"), 1);
        S(h).Tabs.ClosedTabHistory.ShouldBe(1);
        h.ViewModel.Factory.Show(h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().First());
        u.Press(PhysicalKey.W, RawInputModifiers.Control);
        u.Press(PhysicalKey.W, RawInputModifiers.Control);
        h.ViewModel.Factory.ClosedTabs.Count.ShouldBe(1);

        u.OpenSettingsPage(T("Settings.Page.Accessibility"));
        u.Check(T("Settings.AlwaysShowFocus"));
        h.Window.Classes.ShouldContain("alwaysFocus");
        u.Click(T("Settings.UseKeyboardOnly"));
        S(h).Keymap.ShouldBe("Keyboard-only");
        u.Press(PhysicalKey.Digit2, RawInputModifiers.Alt);
        h.ViewModel.Factory.IsSidebarVisible("bottom").ShouldBeTrue("Alt+2 shows the bottom panel in the keyboard-only keymap");
        u.Check(T("Settings.AlwaysShowFocus"), false);
        h.Window.Classes.ShouldNotContain("alwaysFocus");

        u.OpenSettingsPage(T("Settings.Page.Notifications"));
        u.Check(T("Settings.ShowToasts"), false);
        h.Services.Notifications.Post("quiet", "no toast");
        Harness.Pump();
        h.ViewModel.Toasts.ShouldBeEmpty();
        u.Check(T("Settings.ShowToasts"));
        u.Fill(T("Settings.MutedGroups"), "files, noisy");
        S(h).Notifications.MutedGroups.ShouldBe(["files", "noisy"]);
        h.Services.Notifications.Post("muted", "still quiet", group: "noisy");
        Harness.Pump();
        h.ViewModel.Toasts.ShouldBeEmpty();
        h.Services.Notifications.Post("heard", "a toast");
        Harness.Pump();
        h.ViewModel.Toasts.Single().Title.ShouldBe("heard");
        u.SetNumber(T("Settings.AutoClose"), 0);
        h.Services.Notifications.AutoCloseAfter(h.ViewModel.Toasts[0].Notification).ShouldBeNull();
        u.SetNumber(T("Settings.AutoClose"), 9);
        h.Services.Notifications.AutoCloseAfter(h.ViewModel.Toasts[0].Notification).ShouldBe(TimeSpan.FromSeconds(9));

        u.OpenSettingsPage(T("Settings.Page.Passwords"));
        u.Pick(T("Settings.PasswordStorage"), "DoNotSave");
        Saved(h).Security.PasswordStorage.ShouldBe(PasswordStorage.DoNotSave);
    }

    [AvaloniaFact]
    [Feature("UIUX-0050", "UIUX-0051", "UIUX-0119", "UIUX-0090", "UIUX-0088", "UIUX-0052", "PLAT-0021")]
    public void Network_and_startup_pages_keep_proxy_certificates_startup_and_workspace_choices()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        u.OpenSettingsPage(T("Settings.Page.Network"));
        u.TryFind<TextBox>(T("Settings.ProxyHost")).ShouldBeNull("host and port only show for a manual proxy");
        u.Pick(T("Settings.Proxy"), "Manual");
        u.Fill(T("Settings.ProxyHost"), "proxy.local");
        u.SetNumber(T("Settings.ProxyPort"), 3128);
        u.Fill(T("Settings.ProxyUser"), "alice");
        u.Fill(T("Settings.ProxyBypass"), "localhost, *.corp");
        u.Fill(T("Settings.Certificates"), "/etc/ca.pem\n/etc/other.pem");
        h.Screenshot("43-settings-network");
        var saved = Saved(h);
        saved.Proxy.Mode.ShouldBe(ProxyMode.Manual);
        saved.Proxy.Host.ShouldBe("proxy.local");
        saved.Proxy.Port.ShouldBe(3128);
        saved.Proxy.User.ShouldBe("alice");
        saved.Proxy.Bypass.ShouldBe(["localhost", "*.corp"]);
        saved.Security.TrustedCertificateFiles.ShouldBe(["/etc/ca.pem", "/etc/other.pem"]);
        u.Fill(T("Settings.ProxyUser"), " ");
        S(h).Proxy.User.ShouldBeNull();

        // The proxy password goes to the secret store, never to settings.json.
        u.Fill(T("Settings.ProxyPassword"), "s3cret");
        h.Services.Secrets.Get(Dude.Core.Connections.GlobalProxy.SecretKey).ShouldBe("s3cret");
        File.ReadAllText(h.Services.Paths.SettingsFile).ShouldNotContain("s3cret");
        u.Find<TextBox>(T("Settings.ProxyPassword")).PasswordChar.ShouldBe('•');
        u.Fill(T("Settings.ProxyPassword"), string.Empty);
        h.Services.Secrets.Get(Dude.Core.Connections.GlobalProxy.SecretKey).ShouldBeNull();

        u.OpenSettingsPage(T("Settings.Page.Startup"));
        u.Check(T("Settings.MultipleInstances"));
        S(h).Startup.AllowMultipleInstances.ShouldBeTrue();
        u.Check(T("Settings.ShowWelcome"), false);
        u.Press(PhysicalKey.W, RawInputModifiers.Control | RawInputModifiers.Shift); // a new window starts without the welcome page
        h.ViewModel.Windows!.Active.Factory.OpenDocuments.ShouldNotContain(h.ViewModel.Windows.Active.Factory.Welcome);
        h.ViewModel.Windows.Windows[^1].Close();

        // Opening a folder as the workspace trusts it; the trusted list revokes it.
        var folder = Path.Combine(h.Root, "sales");
        dialogs.Folders.Enqueue(folder);
        u.Press(PhysicalKey.O, RawInputModifiers.Control);
        h.ViewModel.WorkspaceName.ShouldBe("sales");
        u.Find<TextBlock>(Loc.Instance.Format("Settings.RecentWorkspacesCount", 1)).ShouldNotBeNull();
        h.Screenshot("44-settings-startup");
        u.Click(Loc.Instance.Format("Settings.RevokeTrust", folder));
        h.Services.Workspaces.TrustOf(folder).ShouldBe(Dude.Core.Workspaces.TrustDecision.Untrusted);
        u.Find<TextBlock>(T("Settings.NoTrustedWorkspaces")).ShouldNotBeNull();
        u.Click(T("Settings.ClearRecentWorkspaces"));
        S(h).RecentWorkspaces.ShouldBeEmpty();
        u.Find<TextBlock>(Loc.Instance.Format("Settings.RecentWorkspacesCount", 0)).ShouldNotBeNull();

        // Restore layout off: the next start opens a fresh window.
        h.ViewModel.OpenSettings();
        h.ViewModel.Windows.SaveSession();
        u.Check(T("Settings.RestoreLayout"), false);
        var fresh = h.ViewModel.Windows.OpenStartupWindows();
        ((MainWindowViewModel)fresh.DataContext!).Factory.OpenDocuments.OfType<SettingsDocumentViewModel>().ShouldBeEmpty();
        fresh.Close();
        u.Check(T("Settings.ReopenWorkspace"), false);
        S(h).Startup.ReopenLastWorkspace.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("UIUX-0115", "UIUX-0036", "PLAT-0006", "UIUX-0091", "UIUX-0048", "PLAT-0014", "PLAT-0032", "UIUX-0018")]
    public void Presentation_and_advanced_pages_change_presenter_size_overlay_logging_runtime_and_limits()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Presentation"));
        u.SetNumber(T("Settings.PresenterScale"), 200);
        u.Click(u.Find<Button>(T("Cmd.PresenterMode")));
        h.ViewModel.ZoomText.ShouldBe("200%");
        u.Click(u.Find<Button>(T("Cmd.PresenterMode")));
        h.ViewModel.ZoomText.ShouldBe("100%");
        u.Check(T("Settings.ActionOverlay"));
        u.Press(PhysicalKey.L, RawInputModifiers.Control | RawInputModifiers.Shift);
        h.ViewModel.ActionOverlay.ShouldNotBeNull().ShouldStartWith(T("Cmd.ShowLog"));
        u.Check(T("Settings.ActionOverlay"), false);

        u.OpenSettingsPage(T("Settings.Page.Advanced"));
        u.Check(T("Settings.Preview"));
        S(h).PreviewFeatures.ShouldBeTrue();
        u.Pick(T("Settings.LogLevel"), "Warning");
        h.Services.Logs.MinimumLevel.ShouldBe(Microsoft.Extensions.Logging.LogLevel.Warning);

        // A documented advanced option: how many results Search Everywhere shows.
        u.Fill(T("Settings.AdvancedOptions"), "search.maxResults = 3\nbad line");
        S(h).Advanced.ShouldBe(new Dictionary<string, string> { ["search.maxResults"] = "3" });
        u.Press(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        h.ViewModel.Palette.Results.Count.ShouldBe(3);
        u.Press(PhysicalKey.Escape);

        u.SetNumber(T("Settings.HeapLimit"), 512);
        u.Check(T("Settings.ServerGc"));
        u.Check(T("Settings.ConcurrentGc"), false);
        u.Check(T("Settings.TieredPgo"), false);
        u.Fill(T("Settings.RuntimeExtra"), "DOTNET_TieredCompilation=0\nnot a variable");
        S(h).Runtime.Extra.ShouldBe(new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" });
        var summary = h.ViewModel.Settings.RuntimeSummary;
        summary.ShouldContain("DOTNET_GCHeapHardLimit=20000000");
        summary.ShouldContain("DOTNET_gcServer=1");
        summary.ShouldContain("DOTNET_gcConcurrent=0");
        summary.ShouldContain("DOTNET_TieredPGO=0");
        summary.ShouldContain("DOTNET_TieredCompilation=0");
        u.Find<SelectableTextBlock>(summary).ShouldNotBeNull();
        h.Screenshot("45-settings-advanced");
        u.SetNumber(T("Settings.HeapLimit"), 0);
        S(h).Runtime.HeapHardLimitMb.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("UIUX-0046", "PLAT-0017", "PLAT-0015", "UIUX-0075", "UIUX-0029", "EXPL-0135", "ADMN-0010")]
    public async Task Diagnostics_page_bundles_clears_copies_opens_the_log_and_exports_imports_and_resets()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        u.OpenSettingsPage(T("Settings.Page.Diagnostics"));

        u.Click(T("Settings.SupportBundle"));
        await Task.WhenAll(h.Services.Tasks.Tasks.Select(t => t.Completion));
        Directory.GetFiles(h.Services.Paths.Logs, "dude-support-*.zip").ShouldHaveSingleItem();
        File.WriteAllText(Path.Combine(h.Services.Paths.Cache, "x.bin"), "1234");
        u.Click(T("Settings.ClearCaches"));
        Directory.GetFiles(h.Services.Paths.Cache).ShouldBeEmpty();

        u.Click(u.Find<Button>(T("Cmd.CopySystemInfo")));
        (await h.Window.Clipboard!.TryGetTextAsync()).ShouldNotBeNull().ShouldContain("DUDE 0.1.0-test");
        h.Services.Notifications.History[0].Message.ShouldBe(T("Diagnostics.Copied"));

        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(h.Services.LoggerFactory.CreateLogger("test"), "a line for the log file");
        u.Click(u.Find<Button>(T("Cmd.OpenLogFile")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldContain("a line for the log file");

        // Export and import with the system's file pickers; cancelling a picker does nothing.
        u.OpenSettingsPage(T("Settings.Page.Diagnostics"));
        var export = Path.Combine(h.Root, "exported.json");
        dialogs.SaveAs.Enqueue(export);
        u.Click(u.Find<Button>(T("Cmd.ExportSettings")));
        File.Exists(export).ShouldBeTrue();
        u.Click(u.Find<Button>(T("Cmd.ExportSettings")));
        dialogs.Asked.Count.ShouldBe(2);
        h.ViewModel.Settings.UiFontSize = 17;
        dialogs.Files.Enqueue([export]);
        u.Click(u.Find<Button>(T("Cmd.ImportSettings")));
        S(h).Appearance.UiFontSize.ShouldBe(13);
        h.Services.Notifications.History[0].Message.ShouldBe(Loc.Instance.Format("Diagnostics.Imported", export));
        var broken = Path.Combine(h.Root, "broken.json");
        File.WriteAllText(broken, "{ not json");
        dialogs.Files.Enqueue([broken]);
        u.Click(u.Find<Button>(T("Cmd.ImportSettings")));
        h.Services.Notifications.History[0].Severity.ShouldBe(NotificationSeverity.Error);
        u.Click(u.Find<Button>(T("Cmd.ImportSettings")));

        // The same actions from the palette.
        File.WriteAllText(Path.Combine(h.Services.Paths.Cache, "y.bin"), "1234");
        u.RunFromPalette(T("Cmd.ClearCaches"));
        Directory.GetFiles(h.Services.Paths.Cache).ShouldBeEmpty();
        var again = Path.Combine(h.Root, "again.json");
        dialogs.SaveAs.Enqueue(again);
        u.RunFromPalette(T("Cmd.ExportSettings"));
        File.Exists(again).ShouldBeTrue();
        h.ViewModel.Settings.UiFontSize = 18;
        dialogs.Files.Enqueue([again]);
        u.RunFromPalette(T("Cmd.ImportSettings"));
        S(h).Appearance.UiFontSize.ShouldBe(13);

        // Reset asks first.
        u.DismissToasts();
        h.ViewModel.Toasts.ShouldBeEmpty();
        h.ViewModel.Settings.UiFontSize = 17;
        u.Click(T("Settings.Reset"));
        u.Click(u.Find<Button>(T("Common.No")));
        S(h).Appearance.UiFontSize.ShouldBe(17);
        u.Click(T("Settings.Reset"));
        u.TryFind<CheckBox>(T("Confirm.DontAsk")).ShouldBeNull("resetting cannot be turned off");
        u.Click(u.Find<Button>(T("Common.Yes")));
        S(h).Appearance.UiFontSize.ShouldBe(13);

        // Nothing is collected or sent: the privacy page says so.
        u.OpenSettingsPage(T("Settings.Page.Privacy"));
        u.Find<TextBlock>("PrivacyStatement").Text.ShouldBe(T("Settings.PrivacyStatement"));

        // Speed search over the pages.
        u.Fill(T("Settings.Filter"), "proxy");
        u.Find<ListBox>(T("Settings.Tab")).Items.Cast<SettingsPage>().Select(p => p.Id).ShouldBe(["network"]);
        u.Fill(T("Settings.Filter"), string.Empty);
        u.Find<ListBox>(T("Settings.Tab")).Items.Count.ShouldBe(22); // Modeling joined the pages in M3
    }

    [AvaloniaFact]
    [Feature("UIUX-0120", "UIUX-0017", "ADMN-0011")]
    public void Settings_fixed_by_the_administrator_are_disabled_and_marked()
    {
        using var h = new Harness(paths: p => p with { SystemConfig = Path.Combine(p.Config, "..", "system") }, configure: s =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(s.Paths.AdminPolicyFile!)!);
            File.WriteAllText(s.Paths.AdminPolicyFile!, """{ "appearance": { "theme": "Dark" }, "proxy": { "mode": "None" } }""");
            s.Settings.Load();
        });
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Appearance"));
        u.Find<Border>("LockedBanner").IsVisible.ShouldBeTrue();
        var theme = h.Window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "ThemeBox");
        theme.IsEnabled.ShouldBeFalse();
        theme.Classes.ShouldContain("locked");
        ToolTip.GetTip(theme).ShouldBe(T("Settings.Locked"));
        u.Find<TextBox>(T("Settings.Accent")).IsEnabled.ShouldBeTrue();
        h.Screenshot("46-settings-locked");
        u.OpenSettingsPage(T("Settings.Page.Network"));
        h.Window.GetVisualDescendants().OfType<ComboBox>().Single(c => Avalonia.Automation.AutomationProperties.GetName(c) == T("Settings.Proxy")).IsEnabled.ShouldBeFalse();
        S(h).Appearance.Theme.ShouldBe(ThemeMode.Dark);
    }

    [AvaloniaFact]
    [Feature("MONI-0016")]
    public async Task The_diagnostics_page_shows_performance_finds_freezes_and_saves_a_performance_report()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.Performance.WindowShown();
        h.Services.Performance.StartupTime.ShouldNotBeNull();
        h.Services.Performance.Start();
        await ExplorerUserExtensions.Until(() => true, "a heartbeat");

        // The user interface is blocked for over a second: the heartbeat notices.
        Thread.Sleep(1400);
        await ExplorerUserExtensions.Until(() => h.Services.Performance.Freezes.Count > 0, "the freeze to be noticed", seconds: 5);
        u.OpenSettingsPage(T("Settings.Page.Diagnostics"));
        var summary = u.Find<SelectableTextBlock>("PerformanceSummary");
        summary.Text.ShouldNotBeNull().ShouldContain("MiB");
        summary.Text.ShouldContain(": " + h.Services.Performance.Freezes.Count);
        u.Click(u.Find<Button>(T("Diagnostics.RefreshName")));
        h.Screenshot("69-diagnostics-performance");
        u.Click(u.Find<Button>(T("Diagnostics.SaveReport")));
        var report = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        report.Path.ShouldNotBeNull().ShouldStartWith(h.Services.Paths.Logs);
        report.Text.ShouldContain("Startup to first window (s)");
        report.Text.ShouldContain("GC collections (gen 0/1/2)");
        report.Text.ShouldContain("Freezes (UI blocked over 1 s): " + h.Services.Performance.Freezes.Count);
        h.Services.Notifications.History[0].Message.ShouldBe(Loc.Instance.Format("Diagnostics.ReportSaved", report.Path));
    }
}
