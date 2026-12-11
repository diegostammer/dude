using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Drivers.SqlServer;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Tools.Grid;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The SQL Server leftovers of M4 the user-level tests reach only in part: names and rows of a duplicated table.</summary>
public sealed class SqlServerRestUnitTests
{
    [Fact]
    [Feature("EXPL-0162")]
    public void A_duplicated_table_renames_long_and_unnamed_constraints_and_keeps_other_schemas_references()
    {
        var old = new string('t', 100);
        var table = new ModelTable
        {
            Name = old,
            Columns = [new ModelColumn { Name = "id", Type = "INT" }, new ModelColumn { Name = "v", Type = "timestamp" }],
            Indexes = [new ModelIndex { Kind = IndexKind.Primary, Columns = [new ModelIndexColumn { Column = "id" }] }],
            Checks = [new ModelCheck { Expression = "id > 0" }, new ModelCheck { Name = "positive_" + new string('x', 100), Expression = "id < 9" }],
            ForeignKeys = [new ModelForeignKey { Name = "self", Columns = ["id"], ReferencedSchema = "other", ReferencedTable = old, ReferencedColumns = ["id"] }],
        };

        var sql = ObjectSql.SqlServerDuplicate(SqlServerModelSql.Instance, table, "dbo", "copy", withRows: true, SqlServerDialect.Instance);

        sql.ShouldContain("CHECK (id > 0)");
        sql.ShouldContain("[copy_positive_" + new string('x', 100) + "]");
        sql.ShouldContain("REFERENCES [other].[" + old + "]");
        sql.ShouldContain("INSERT INTO [dbo].[copy] ([id]) SELECT [id] FROM [dbo].[" + old + "];");
        sql.ShouldNotContain("IDENTITY_INSERT");

        var longer = ObjectSql.SqlServerDuplicate(SqlServerModelSql.Instance, table, "dbo", new string('n', 120), withRows: false, SqlServerDialect.Instance);
        longer.ShouldContain("[" + new string('n', 120) + "_positiv]");
    }

    [Fact]
    [Feature("UIUX-0116")]
    public void A_query_shortcut_takes_a_dotted_name_as_a_string_and_anything_else_as_it_is()
    {
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help;", "  dbo.[my_table]", SqlServerDialect.Instance).ShouldBe("EXEC sp_help N'dbo.[my_table]'");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help", "dbo.my table", SqlServerDialect.Instance).ShouldBe("EXEC sp_help dbo.my table");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_who", "52", SqlServerDialect.Instance).ShouldBe("EXEC sp_who 52");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_who", " ", SqlServerDialect.Instance).ShouldBe("EXEC sp_who");

        // Every character a name may hold: letters, digits, _ . [ ] " ` $ # @.
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help", "a1_.[b]\"c\"`d`$e#f@g", SqlServerDialect.Instance).ShouldBe("EXEC sp_help N'a1_.[b]\"c\"`d`$e#f@g'");
    }

    [Fact]
    [Feature("UIUX-0116")]
    public void A_query_shortcut_slot_left_without_text_is_empty()
    {
        var settings = new ExecutionSettings();
        var saved = 0;
        new QueryShortcutSlot(2, () => settings, () => saved++).Text = null!;
        settings.QueryShortcuts.ShouldBe([string.Empty, string.Empty]);
        saved.ShouldBe(1);
    }

    [AvaloniaFact]
    [Feature("UIUX-0116", "GRID-0008", "IOEX-0084")]
    public async Task Parts_without_a_window_or_a_listener_still_answer()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, new DataSource { Name = "x", DriverId = "sqlserver" }, () => null);
        await console.RunQueryShortcutAsync(9);
        console.Output.ShouldBe([string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Console.NoQueryShortcut"), 9)]);

        // A chart nobody draws or copies.
        var chart = new ResultChartViewModel("t", "SELECT", [new ColumnInfo { Ordinal = 0, Name = "n", TypeName = "int" }], [[1], [2]]);
        chart.CopyImage();
        await chart.CopiedAsync([1]);
        chart.Status.ShouldBe(T("Chart.Copied"));
        chart.Label = null;
        chart.Settings.LabelColumn.ShouldBeNull();

        // Import: a key column of nvarchar(max) is narrowed; other types and non-key columns stay.
        var column = new ImportColumn("a", "a", "nvarchar(max)");
        column.IsKey = true;
        column.TypeName.ShouldBe("nvarchar(450)");
        var other = new ImportColumn("b", "b", "int") { IsKey = true };
        other.TypeName.ShouldBe("int");
        other.IsKey = false;
        other.TypeName.ShouldBe("int");
    }

    [AvaloniaFact]
    [Feature("EDIT-0050")]
    public void A_table_without_a_schema_opens_in_the_preview_tab_by_its_name()
    {
        using var h = new Harness();
        h.Services.Settings.Current.Tabs.PreviewTabs = true;
        var source = new DataSource { Name = "flat", DriverId = "sqlserver", Host = "flat.invalid" };
        h.Services.DataSources.Save(source);
        var explorer = h.ViewModel.Factory.Explorer;
        h.ViewModel.PreviewObject(new ObjectNode(new DataSourceNode(explorer, source), null, new DbObject(ObjectKind.Table, "items")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.ShouldBe(new Dude.Sdk.Editing.TableRef(null, "items"));
    }

    [AvaloniaFact]
    [Feature("GRID-0008")]
    public void Every_chart_type_draws_missing_values_and_no_data()
    {
        ChartData[] shapes =
        [
            new(["a", "b"], [new ChartSeries("s", [null, 2]), new ChartSeries("t", [null, null])]),
            new(["a"], [new ChartSeries("s", [null])]),
        ];
        Draw(new ResultChart());
        foreach (var kind in Enum.GetValues<ChartKind>())
        {
            foreach (var data in shapes)
            {
                Draw(new ResultChart { Kind = kind, Data = data });
            }
        }

        static void Draw(ResultChart chart)
        {
            chart.Measure(new Size(400, 300));
            chart.Arrange(new Rect(0, 0, 400, 300));
            using var bitmap = new RenderTargetBitmap(new PixelSize(400, 300));
            bitmap.Render(chart);
        }
    }
}
