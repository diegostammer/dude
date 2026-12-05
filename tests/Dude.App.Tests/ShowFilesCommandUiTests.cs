using Avalonia.Headless.XUnit;
using Shouldly;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The "Show files" command, run the way a user runs it.</summary>
public sealed class ShowFilesCommandUiTests
{
    [AvaloniaFact]
    [Feature("EXPL-0017")]
    public void The_show_files_command_from_the_palette_brings_up_the_files_tool()
    {
        using var h = new Harness();
        var u = new User(h);
        var files = h.ViewModel.Factory.Files;
        bool Shown() => h.ViewModel.Factory.IsToolVisible(files) && (files.Owner as Dock.Model.Core.IDock)?.ActiveDockable == files;
        Shown().ShouldBeFalse(); // the explorer is in front
        u.RunFromPalette(T("Cmd.ShowFiles"));
        Shown().ShouldBeTrue();
        h.Screenshot("100-show-files");
    }
}
