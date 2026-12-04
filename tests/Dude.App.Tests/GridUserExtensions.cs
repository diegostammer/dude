using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>User steps on data grids: clicking cells and headers, editing cells, cell menus, and opening tables.</summary>
internal static class GridUserExtensions
{
    /// <summary>
    /// Drops the schemas the data editor tests create (named ed_…), so the shared "shop" database looks the same to
    /// the other tests (the explorer tests count what it holds).
    /// </summary>
    public static async ValueTask DropTestSchemas(PostgresUi pg)
    {
        var builder = new Npgsql.NpgsqlConnectionStringBuilder { Host = pg.Host, Port = pg.Port, Database = "shop", Username = "dude", Password = PostgresUi.Password };
        await using var connection = new Npgsql.NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("""
            DO $$
            DECLARE s text;
            BEGIN
              FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'ed\_%' LOOP
                EXECUTE format('DROP SCHEMA %I CASCADE', s);
              END LOOP;
            END $$;
            """, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs SQL on the data source through a console (test set-up, not a user step).</summary>
    public static async Task RunSql(this Harness h, Core.Connections.DataSource source, string sql)
    {
        var active = h.ViewModel.Factory.ActiveDocument;
        var console = h.ViewModel.OpenConsole(source, sql);
        await console.RunScriptAsync();
        h.ViewModel.Factory.CloseDockable(console);
        if (active is not null)
        {
            h.ViewModel.Factory.Show(active);
        }

        Harness.Pump();
    }

    /// <summary>Expands the data source, the schema and its tables, and double-clicks the table; waits for its rows.</summary>
    public static async Task<TableEditorViewModel> OpenTable(this User u, Harness h, string schema, string table, string source = "Shop", string group = "Explorer.Tables")
    {
        await u.ExpandSource(h, source);
        u.Open(schema);
        var tables = h.Nodes().OfType<GroupNode>().First(g => g.Label == T(group) && g.Parent?.Label == schema);
        if (!tables.IsExpanded)
        {
            Harness.Pump();
            var item = h.Window.GetVisualDescendants().OfType<TreeViewItem>().First(i => i.DataContext == tables);
            u.Click(item.GetVisualDescendants().OfType<ToggleButton>().First(t => t.FindAncestorOfType<TreeViewItem>() == item));
        }

        await Until(() => h.Nodes().Any(n => n.Label == table && n.Parent == tables), "the table in the explorer");
        u.DoubleClick(u.TreeRow(table));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
        await editor.Loaded();
        return editor;
    }

    /// <summary>Waits until the editor has finished loading.</summary>
    public static Task Loaded(this TableEditorViewModel editor) => Until(() => editor.Buffer is not null && !editor.IsBusy, "the table data");

    public static TableEditorView EditorView(this Harness h)
    {
        Harness.Pump();
        return h.Window.GetVisualDescendants().OfType<TableEditorView>().First(v => v.IsEffectivelyVisible);
    }

    public static DataGrid Grid(this Harness h) => h.EditorView().FindControl<DataGrid>("Grid")!;

    /// <summary>The header of a column (its text starts with the column name; a sort arrow may follow).</summary>
    public static DataGridColumnHeader Header(this DataGrid grid, string column)
    {
        Harness.Pump();
        return grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .FirstOrDefault(c => c.IsEffectivelyVisible && c.Content is string text && (text == column || text.StartsWith(column + " ", StringComparison.Ordinal) || text.StartsWith(column + "\n", StringComparison.Ordinal)))
            ?? throw new InvalidOperationException($"No column header \"{column}\".");
    }

    /// <summary>The cell of the <paramref name="row"/>-th shown row under the header of <paramref name="column"/>.</summary>
    public static DataGridCell Cell(this DataGrid grid, int row, string column)
    {
        var item = grid.ItemsSource!.Cast<object>().ElementAt(row);
        var gridColumn = grid.Columns.First(c => (string?)c.Tag == column || c.Header as string == column);
        grid.ScrollIntoView(item, gridColumn); // a user scrolls to the cell
        Harness.Pump();
        var header = grid.Header(column);
        var left = header.TranslatePoint(new Point(0, 0), grid)!.Value.X;
        var right = left + header.Bounds.Width;
        var shownRow = grid.GetVisualDescendants().OfType<DataGridRow>().First(r => r.DataContext == item && r.IsEffectivelyVisible);
        return shownRow.GetVisualDescendants().OfType<DataGridCell>().First(c =>
        {
            var x = c.TranslatePoint(new Point(c.Bounds.Width / 2, 0), grid)!.Value.X;
            return x > left && x < right;
        });
    }

    /// <summary>Clicks a cell to make it the current one (a click on the current cell would start editing it).</summary>
    public static void ClickCell(this User u, DataGrid grid, int row, string column, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var cell = grid.Cell(row, column);
        if (modifiers != RawInputModifiers.None || !IsCurrent(grid, row, column))
        {
            u.Click(cell, modifiers: modifiers);
        }
        else if (TopLevel.GetTopLevel(grid)?.FocusManager?.GetFocusedElement() is not Visual focused || !focused.GetSelfAndVisualAncestors().Contains(grid))
        {
            // Back to the grid without editing the current cell: click its row header.
            u.Click(cell.FindAncestorOfType<DataGridRow>()!.GetVisualDescendants().OfType<DataGridRowHeader>().First());
        }
    }

    private static bool IsCurrent(DataGrid grid, int row, string column) =>
        grid.SelectedItems.Count == 1 && grid.SelectedItem == grid.ItemsSource!.Cast<object>().ElementAt(row) && (string?)grid.CurrentColumn?.Tag == column;

    /// <summary>Clicks a cell, starts editing with F2, types over its text and commits with Enter.</summary>
    public static void EditCell(this User u, DataGrid grid, int row, string column, string text)
    {
        u.ClickCell(grid, row, column);
        u.Press(PhysicalKey.F2);
        u.SelectAllAndType(text);
        u.Press(PhysicalKey.Enter);
    }

    /// <summary>Clicks a cell, then right-clicks it and chooses a menu item.</summary>
    public static void ChooseFromCellMenu(this User u, DataGrid grid, int row, string column, string item)
    {
        u.ClickCell(grid, row, column);
        u.ChooseFromMenu(grid.Cell(row, column), item);
    }

    /// <summary>Moves the pointer to a point of a control (in the control's coordinates), and clicks there when asked.</summary>
    public static void PointAt(this User u, Harness h, Control control, Point at, bool click = false)
    {
        var point = control.TranslatePoint(at, h.Window)!.Value;
        h.Window.MouseMove(point);
        if (click)
        {
            h.Window.MouseDown(point, MouseButton.Left);
            h.Window.MouseUp(point, MouseButton.Left);
        }

        Harness.Pump();
    }

    /// <summary>Presses on a column header, drags it in small steps onto another header and lets go (column reordering).</summary>
    public static void DragHeader(this User u, Harness h, DataGrid grid, string column, string onto)
    {
        Point CentreOf(Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), h.Window)!.Value;
        var from = CentreOf(grid.Header(column));
        var to = CentreOf(grid.Header(onto)) - new Point(grid.Header(onto).Bounds.Width / 4, 0); // the left half: before that column
        h.Window.MouseMove(from);
        h.Window.MouseDown(from, MouseButton.Left);
        Harness.Pump();
        for (var step = 1; step <= 10; step++)
        {
            h.Window.MouseMove(from + ((to - from) * step / 10), RawInputModifiers.LeftMouseButton);
            Harness.Pump();
        }

        h.Window.MouseUp(to, MouseButton.Left);
        Harness.Pump();
    }

    /// <summary>Clicks a cell, then right-clicks it, opens a submenu and chooses one of its items.</summary>
    public static void ChooseFromCellMenu(this User u, DataGrid grid, int row, string column, string submenu, string item)
    {
        u.ClickCell(grid, row, column);
        u.ChooseFromSubmenu(grid.Cell(row, column), submenu, item);
    }

    /// <summary>Right-clicks <paramref name="target"/>, opens a submenu of its context menu and chooses one of its items.</summary>
    public static void ChooseFromSubmenu(this User u, Control target, string submenu, string item)
    {
        // Under load a submenu can still be opening or closing when the pointer gets there: close the menus and choose again.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                u.ChooseFromMenu(target, submenu);
                Harness.Pump();
                if (u.TryFind<MenuItem>(item) is not { } choice)
                {
                    u.Click(u.Find<MenuItem>(submenu)); // the click closed a submenu left open: open it again
                    choice = u.Find<MenuItem>(item);
                }

                u.Click(choice);
                return;
            }
            catch (InvalidOperationException) when (attempt < 3)
            {
                for (var i = 0; i < 3; i++)
                {
                    u.Press(Avalonia.Input.PhysicalKey.Escape);
                }
            }
        }
    }

    public static void ClickHeader(this User u, DataGrid grid, string column, bool shift = false) =>
        u.Click(grid.Header(column), modifiers: shift ? RawInputModifiers.Shift : RawInputModifiers.None);

    /// <summary>Clicks the visible button with this accessible name.</summary>
    public static void Button(this User u, string name) => u.Click(u.Find<Button>(name));

    /// <summary>A visible toggle button (side panels, transpose) by its accessible name.</summary>
    public static void Toggle(this User u, string name) => u.Click(u.Find<ToggleButton>(name));

    /// <summary>Answers the open text prompt with <paramref name="text"/> and Enter.</summary>
    public static async Task AnswerPrompt(this User u, Harness h, string text)
    {
        await Until(() => h.ViewModel.Prompt.IsOpen, "the prompt");
        u.Answer(text);
    }
}
