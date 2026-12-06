using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The administration tab's form under the mouse and the keyboard: a check box half hidden at the bottom of a list ticks
/// when clicked (pressing it does not scroll the list away from the pointer), and Tab scrolls to the field it reaches.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAdminFormUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("AUTO-0076")]
    public async Task A_check_box_half_hidden_at_a_list_edge_ticks_and_tab_scrolls_to_the_next_one()
    {
        var (h, u, _) = Open();
        using (h)
        {
            var admin = await u.OpenMsAdminOn(h);
            await u.Category(admin, "server-audit-specs");
            await u.NewObject(admin);
            var groups = admin.Task!.Field("groups").Items.Select(i => i.Name).ToList();
            var boxes = groups.Select(g => u.Find<CheckBox>(g)).ToList();
            var list = boxes[0].GetVisualAncestors().OfType<ScrollViewer>().First();
            list.Extent.Height.ShouldBeGreaterThan(list.Viewport.Height, "the action groups' list scrolls");
            double Top(CheckBox box) => box.TranslatePoint(default, (Visual)list.Content!)!.Value.Y;

            // The last group of a row below the list's bottom edge, the next one starting the row after it.
            var index = Enumerable.Range(0, boxes.Count - 1).First(i => Top(boxes[i]) > list.Viewport.Height && Top(boxes[i + 1]) > Top(boxes[i]));
            var box = boxes[index];

            // Wheeled until that group is half hidden at the bottom edge: a click on its visible half ticks it.
            list.Offset = new Vector(0, Top(box) + (box.Bounds.Height / 2) - list.Viewport.Height + 2);
            Harness.Pump();
            var offset = list.Offset.Y;
            u.ClickAt(box, new Point(box.Bounds.Width / 2, (box.Bounds.Height / 2) - 4));
            box.IsChecked.ShouldBe(true);
            admin.Task.Ticked("groups").Select(i => i.Name).ShouldBe([groups[index]]);
            list.Offset.Y.ShouldBe(offset);

            // Tab: the next group, on the row below, is scrolled into view.
            u.Press(PhysicalKey.Tab);
            var next = boxes[index + 1];
            next.IsFocused.ShouldBeTrue();
            list.Offset.Y.ShouldBeGreaterThan(offset);
            (Top(next) + next.Bounds.Height).ShouldBeLessThanOrEqualTo(list.Offset.Y + list.Viewport.Height + 0.5);
            await h.Services.Connections.DisconnectAllAsync();
        }
    }
}
