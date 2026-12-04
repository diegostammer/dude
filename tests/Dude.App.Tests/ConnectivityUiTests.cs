using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Connectivity features end to end, without a database server.</summary>
public class ConnectivityUiTests
{
    [AvaloniaFact]
    [Feature("UIUX-0127")]
    public void Closing_a_second_window_gives_the_keyboard_back_to_the_first()
    {
        using var h = new Harness();
        var u = new User(h);
        u.Press(PhysicalKey.W, RawInputModifiers.Control | RawInputModifiers.Shift);
        var windows = h.ViewModel.Windows!;
        windows.Windows.Count.ShouldBe(2);
        windows.Windows[1].Activate();
        Harness.Pump();
        u.Click(u.Find<Button>(T("Cmd.OpenSettings")));
        windows.Windows[1].Close();
        Harness.Pump();
        windows.Active.ShouldBe(h.ViewModel);

        // The same after a window restored from the saved session.
        windows.SaveSession();
        var restored = windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        restored.Close();
        Harness.Pump();
        windows.Active.ShouldBe(h.ViewModel);
        u.Click(u.Find<Button>(T("Cmd.OpenSettings")));

        // Shortcuts reach the remaining window again.
        u.Press(PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
    }
}
