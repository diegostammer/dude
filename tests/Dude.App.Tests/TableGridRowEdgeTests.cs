using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;

namespace Dude.App.Tests;

/// <summary>
/// What a grid row shows: pending DEFAULT and expressions, a column's format, a format profile's text, the plain value
/// on one line, and heatmap colours, with or without a look, each worked out once.
/// </summary>
public class TableGridRowEdgeTests
{
    [AvaloniaFact]
    [Feature("GRID-0075")]
    public void A_row_shows_pending_edits_formats_texts_and_colours_with_or_without_a_look()
    {
        IReadOnlyList<ColumnInfo> columns =
        [
            new() { Ordinal = 0, Name = "id", TypeName = "int" },
            new() { Ordinal = 1, Name = "note", TypeName = "text" },
            new() { Ordinal = 2, Name = "plain", TypeName = "text" },
        ];
        var buffer = new EditBuffer(new TableRef("s", "t"), columns, new RowIdentity(["id"], true));
        buffer.Load([[1, "a\nb", "x"]]);
        var added = buffer.AddRow();
        var looks = new GridLook?[]
        {
            null,
            new(),
            new()
            {
                Format = (column, _) => column == 0 ? "#1" : null,
                Text = (column, _) => column == 1 ? "text" : null,
                Background = (_, column) => column == 0 ? "#FF00FF00" : null,
            },
        };
        var shown = new List<string>();
        foreach (var look in looks)
        {
            foreach (var row in buffer.Rows)
            {
                var grid = new GridRow(buffer, row, look);
                grid.Display.ShouldBeSameAs(grid.Display, "worked out once");
                grid.Backgrounds.ShouldBeSameAs(grid.Backgrounds);
                shown.Add(string.Join("|", grid.Display) + "/" + string.Join("|", grid.Backgrounds.Select(b => b ?? "-")));
            }
        }

        shown.ShouldBe(
        [
            "1|a ↵ b|x/-|-|-",
            "DEFAULT|DEFAULT|DEFAULT/-|-|-",
            "1|a ↵ b|x/-|-|-",
            "DEFAULT|DEFAULT|DEFAULT/-|-|-",
            "#1|text|x/#FF00FF00|-|-",
            "DEFAULT|DEFAULT|DEFAULT/#FF00FF00|-|-",
        ]);
        added.State.ShouldBe(RowState.Inserted);
    }
}
