using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>Edge cases of the shell's view models that no user action reaches (empty lists, failures, guards).</summary>
public class ShellUnitTests
{
    [AvaloniaFact]
    public void File_tabs_keep_their_encoding_for_new_or_changed_text_and_report_failed_saves()
    {
        using var h = new Harness();
        var text = new TextSettings { DefaultEncoding = "utf-16" };
        var untitled = new FileDocumentViewModel("u", null, text);
        untitled.EncodingName.ShouldBe("utf-16");
        untitled.Title.ShouldBe(Loc.Instance["File.Untitled"]);
        untitled.ObjectKey.ShouldBe("file:u");
        untitled.SelectedEncoding = untitled.Encodings.Single(e => e.Name == "utf-8");
        untitled.EncodingName.ShouldBe("utf-8", "a new file just takes the encoding it will be saved with");
        untitled.Save().ShouldBeFalse("a new file needs a path first");
        untitled.CaptureState().ShouldBe(new Dictionary<string, string> { ["encoding"] = "utf-8" });
        untitled.RestoreState(new Dictionary<string, string> { ["encoding"] = "utf-16" });
        untitled.EncodingName.ShouldBe("utf-8");

        var file = Path.Combine(h.Root, "x.sql");
        File.WriteAllText(file, "select 1;");
        var doc = new FileDocumentViewModel("f", file);
        doc.Text = "select 2;";
        doc.IsModified.ShouldBeTrue();
        doc.SelectedEncoding = doc.Encodings.Single(e => e.Name == "windows-1252");
        doc.Text.ShouldBe("select 2;", "changed text is not reloaded from disk");
        doc.SaveAs(Path.Combine(h.Root, "missing-folder", "y.sql")).ShouldBeFalse();
        doc.Error.ShouldNotBeNull();
        doc.SelectedEncoding = null;
        doc.SelectedEncoding = doc.SelectedEncoding;
    }

    [AvaloniaFact]
    public void The_switcher_prompt_palette_and_shortcut_editor_ignore_what_cannot_happen()
    {
        using var h = new Harness();
        var empty = new SwitcherViewModel(() => [], _ => { });
        empty.OpenOrNext();
        empty.IsOpen.ShouldBeFalse();
        empty.Selected.ShouldBeNull();
        empty.Move(1);
        empty.Commit();
        empty.Selected = null;

        h.ViewModel.Switcher.OpenOrNext();
        var selected = h.ViewModel.Switcher.Selected.ShouldNotBeNull();
        h.ViewModel.Switcher.Selected = null; // the other list reports "nothing selected"
        h.ViewModel.Switcher.Selected.ShouldBe(selected);
        h.ViewModel.Switcher.Cancel();

        h.ViewModel.Prompt.Accept(); // not open: nothing happens
        h.ViewModel.Palette.Accept();
        h.ViewModel.Palette.MoveSelection(1);
        h.ViewModel.Settings.SelectedShortcut = null;
        h.ViewModel.Settings.ApplyShortcut();
        h.Services.Settings.Current.Shortcuts.ShouldBeEmpty();
        h.ViewModel.Settings.CustomThemeFile.ShouldBeNull();
        h.ViewModel.Settings.SelectedPage = null!;
        h.ViewModel.Settings.SelectedPage.ShouldNotBeNull();

        var toast = new ToastViewModel(new Notification("t", "m", NotificationSeverity.Warning, "g", DateTimeOffset.UnixEpoch), _ => { });
        toast.Severity.ShouldBe("Warning");
        toast.Actions.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task The_main_window_model_creates_tabs_by_kind_and_handles_failures()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        vm.CreateDocument(WelcomeDocumentViewModel.KindName, "welcome-2").ShouldBeOfType<WelcomeDocumentViewModel>();
        vm.CreateDocument(FileDocumentViewModel.KindName, "file-1").ShouldBeNull();
        vm.CreateDocument(ConnectionTypesViewModel.KindName, "types").ShouldBeOfType<ConnectionTypesViewModel>();
        vm.CreateDocument("unknown", "x").ShouldBeNull();
        vm.BackgroundImage.ShouldBeNull();
        vm.BackgroundOpacity.ShouldBe(0.15);
        vm.SearchHint.ShouldContain("Ctrl+K");
        vm.AdvancedNumber("missing", 7).ShouldBe(7);
        h.Services.Settings.Current.Advanced["bad"] = "-3";
        vm.AdvancedNumber("bad", 7).ShouldBe(7);

        // A file where the workspace folder should be: the failure is reported.
        var blocker = Path.Combine(h.Root, "blocker");
        File.WriteAllText(blocker, "x");
        vm.OpenWorkspaceFolder(Path.Combine(blocker, "ws"));
        h.Services.Notifications.History[0].Title.ShouldBe(Loc.Instance["Workspace.OpenFailed"]);

        // Without file pickers nothing is asked; without a window manager, exit and close close this window.
        vm.FileDialogs = null;
        await vm.BrowseFilesAsync();
        await vm.RequestOpenWorkspaceAsync();
        await vm.SaveFileAsAsync();
        await vm.Settings.ExportSettingsAsync();
        await vm.Settings.ImportSettingsAsync();
        await vm.SaveFileAsync(); // not a file tab
        var lone = new MainWindowViewModel(h.Services);
        var closed = 0;
        lone.ExitRequested += (_, _) => closed++;
        lone.RequestExit();
        lone.RequestClose();
        closed.ShouldBe(2);

        // Host keys cannot be asked about on the UI thread; a cancelled password prompt gives no password.
        h.Services.TrustHostKey("db.example", "SHA256:abc").ShouldBeFalse();
        var asked = h.Services.PasswordPrompt!(new PasswordRequest(new DataSource { Name = "x" }, "me", "connect"), TestContext.Current.CancellationToken);
        Harness.Pump();
        vm.Prompt.IsSecret.ShouldBeTrue();
        vm.Prompt.Cancel();
        (await asked).ShouldBeNull();

        // A window that shows something else than the main window model does nothing.
        var other = new MainWindow { DataContext = "not a window model" };
        other.DataContext.ShouldBe("not a window model");
    }

    [AvaloniaFact]
    public void A_restored_window_takes_its_saved_position_and_maximised_state()
    {
        using var h = new Harness();
        var window = h.ViewModel.Windows!.Open(new WindowSession { X = 40, Y = 50, Width = 900, Height = 600, Maximized = true }, show: false);
        window.Position.ShouldBe(new Avalonia.PixelPoint(40, 50));
        window.WindowState.ShouldBe(WindowState.Maximized);
        window.Close();
    }
}
