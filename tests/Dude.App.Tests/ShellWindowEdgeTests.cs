using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The main window at its edges: object previews of columns without details, files found among open and closed tabs,
/// closing a console or a changed file, and saving a model.
/// </summary>
public class ShellWindowEdgeTests
{
    [AvaloniaFact]
    [Feature("UIUX-0018", "EXPL-0088")]
    public void An_object_preview_lists_columns_with_or_without_their_type()
    {
        var table = new DbObject(ObjectKind.Table, "orders");
        table.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        table.Add(new DbObject(ObjectKind.Column, "note"));
        var preview = MainWindowViewModel.ObjectPreview(table, "table");
        preview.ShouldContain("  id  int");
        preview.ShouldContain("  note  ");
    }

    [AvaloniaFact]
    [Feature("UIUX-0018", "EXPL-0088")]
    public async Task Files_are_found_once_among_open_and_closed_tabs_and_new_files_are_left_out()
    {
        using var h = new Harness();
        var factory = h.ViewModel.Factory;
        var a = Path.Combine(h.Root, "a.sql");
        var b = Path.Combine(h.Root, "b.sql");
        await File.WriteAllTextAsync(a, "SELECT 1;", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(b, "SELECT 2;", TestContext.Current.CancellationToken);

        // A new file closed, a file closed, and a file closed then opened again.
        factory.CloseDockable(h.ViewModel.NewFile());
        h.ViewModel.OpenFiles([a, b]);
        var files = factory.OpenDocuments.OfType<FileDocumentViewModel>().ToList();
        foreach (var file in files)
        {
            factory.CloseDockable(file);
        }

        h.ViewModel.OpenFiles([a]);
        factory.ClosedTabs.OfType<FileDocumentViewModel>().Count().ShouldBe(3);
        var found = h.ViewModel.FileItems().Where(i => i.Detail is { } d && d.StartsWith(h.Root, StringComparison.Ordinal)).Select(i => i.Detail).ToList();
        found.ShouldBe([a, b], ignoreOrder: true);
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task Closing_a_console_or_a_changed_file_asks_first()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Here", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var console = h.ViewModel.OpenConsole(source);
        var choice = h.ViewModel.Choice;

        // A console: cancelled, the tab stays.
        var closing = h.ViewModel.Factory.ConfirmClose(console);
        await Until(() => choice.IsOpen, "the transaction question");
        choice.Cancel();
        (await closing).ShouldBeFalse();

        // A changed file: not saved, the tab closes.
        var file = h.ViewModel.NewFile();
        file.Text = "changed";
        closing = h.ViewModel.Factory.ConfirmClose(file);
        await Until(() => choice.IsOpen, "the save question");
        choice.Choose(T("File.DontSave"));
        (await closing).ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("MODL-0001")]
    public async Task Saving_with_a_model_active_saves_the_model_file()
    {
        using var h = new Harness();
        var path = Path.Combine(h.Root, "m.dudemodel");
        var model = h.ViewModel.OpenModel(path);
        h.ViewModel.Factory.ActiveDocument.ShouldBe(model);
        await h.ViewModel.SaveFileAsync();
        File.Exists(path).ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("MODL-0001")]
    public void A_recent_model_on_the_welcome_page_opens_through_the_window_or_does_nothing_without_one()
    {
        using var h = new Harness();
        var path = Path.Combine(h.Root, "gone.dudemodel");
        h.Services.Settings.Current.RecentModels.Add(new Dude.Core.Settings.RecentModel { Path = path });
        var welcome = h.ViewModel.Factory.Welcome;
        var opened = new List<string>();
        var open = welcome.OpenModel;
        welcome.OpenModel = null;
        welcome.RecentModels.Single().Open.Execute(null);
        welcome.OpenModel = opened.Add;
        welcome.RecentModels.Single().Open.Execute(null);
        opened.ShouldBe([path]);
        welcome.OpenModel = open;
    }

    [AvaloniaFact]
    [Feature("UIUX-0018")]
    public void Commands_act_on_the_active_window_or_on_a_window_that_stands_alone()
    {
        using var h = new Harness();
        h.ViewModel.Windows.ShouldNotBeNull();
        h.ViewModel.ActiveWindow().ShouldBe(h.ViewModel.Windows.Active);
        var alone = new MainWindowViewModel(h.Services);
        alone.Windows.ShouldBeNull();
        alone.ActiveWindow().ShouldBe(alone);
    }

    [Fact]
    [Feature("UIUX-0018")]
    public void A_run_configuration_command_goes_through_the_system_shell()
    {
        var windows = Dude.App.Services.RunConfigurationRunner.ShellStart("echo hi", windows: true);
        (windows.FileName, string.Join(' ', windows.ArgumentList)).ShouldBe(("cmd.exe", "/c echo hi"));
        var unix = Dude.App.Services.RunConfigurationRunner.ShellStart("echo hi", windows: false);
        (unix.FileName, string.Join(' ', unix.ArgumentList), unix.UseShellExecute, unix.CreateNoWindow).ShouldBe(("/bin/sh", "-c echo hi", false, true));
    }
}
