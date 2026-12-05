using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Drivers.MySql;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>The MySQL parts of the explorer's statements, the result filter and the console's edits, without a server.</summary>
public class MySqlGenericUnitTests
{
    private static readonly MySqlDialect My = MySqlDialect.Instance;

    private static (DbObject Schema, DbObject Table) Shop()
    {
        var schema = new DbObject(ObjectKind.Database, "server").Add(new DbObject(ObjectKind.Schema, "shop"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "items"));
        return (schema, table);
    }

    [Fact]
    [Feature("EXPL-0162", "EXPL-0059", "EXPL-0063")]
    public void Explorer_statements_are_written_in_mysqls_syntax()
    {
        var (schema, table) = Shop();
        ObjectSql.IsMySql(null).ShouldBeFalse();
        ObjectSql.IsMySql(My).ShouldBeTrue();
        foreach (var (kind, keyword) in new[]
        {
            (ObjectKind.Table, "TABLE"), (ObjectKind.View, "VIEW"), (ObjectKind.Sequence, "SEQUENCE"), (ObjectKind.Schema, "DATABASE"),
            (ObjectKind.Function, "FUNCTION"), (ObjectKind.Procedure, "PROCEDURE"), (ObjectKind.Trigger, "TRIGGER"), (ObjectKind.Job, "EVENT"),
            (ObjectKind.Index, "INDEX"), (ObjectKind.Role, "USER"), (ObjectKind.Column, "COLUMN"), (ObjectKind.PrimaryKey, "CONSTRAINT"),
            (ObjectKind.UniqueKey, "CONSTRAINT"), (ObjectKind.ForeignKey, "CONSTRAINT"), (ObjectKind.CheckConstraint, "CONSTRAINT"),
        })
        {
            ObjectSql.MySqlKeyword(kind).ShouldBe(keyword);
        }

        ObjectSql.MySqlKeyword(ObjectKind.Extension).ShouldBeNull();
        ObjectSql.MySqlKeyword(ObjectKind.Database).ShouldBeNull();
        ObjectSql.MySqlKeyword(ObjectKind.Other).ShouldBeNull();
        ObjectSql.MySqlKeyword(ObjectKind.DataSource).ShouldBeNull();

        // What can be renamed, dropped and commented.
        var column = table.Add(new DbObject(ObjectKind.Column, "price"));
        var index = table.Add(new DbObject(ObjectKind.Index, "items_price"));
        var job = schema.Add(new DbObject(ObjectKind.Job, "nightly"));
        var trigger = table.Add(new DbObject(ObjectKind.Trigger, "items_bi"));
        var function = schema.Add(new DbObject(ObjectKind.Function, "twice"));
        ObjectSql.CanRename(table, My).ShouldBeTrue();
        ObjectSql.CanRename(trigger, My).ShouldBeFalse();
        ObjectSql.CanDrop(column, My).ShouldBeFalse();
        ObjectSql.CanDrop(trigger, My).ShouldBeTrue();
        ObjectSql.CanDrop(new DbObject(ObjectKind.Extension, "x"), My).ShouldBeFalse();
        ObjectSql.CanComment(job, My).ShouldBeTrue();
        ObjectSql.CanComment(trigger, My).ShouldBeFalse();

        // Renames.
        ObjectSql.Rename(table, "goods", My).ShouldBe("RENAME TABLE shop.items TO shop.goods;");
        ObjectSql.Rename(index, "by_price", My).ShouldBe("ALTER TABLE shop.items RENAME INDEX items_price TO by_price;");
        ObjectSql.Rename(job, "daily", My).ShouldBe("ALTER EVENT shop.nightly RENAME TO shop.daily;");
        Should.Throw<InvalidOperationException>(() => ObjectSql.Rename(column, "cost", My));
        ObjectSql.Rename(new DbObject(ObjectKind.Table, "loose"), "kept", My).ShouldBe("RENAME TABLE loose TO kept;");
        ObjectSql.Rename(new DbObject(ObjectKind.Job, "tick"), "tock", My).ShouldBe("ALTER EVENT tick RENAME TO tock;");

        // Drops.
        ObjectSql.Drop(index, My).ShouldBe("DROP INDEX items_price ON shop.items;");
        ObjectSql.Drop(table.Add(new DbObject(ObjectKind.PrimaryKey, "PRIMARY")), My).ShouldBe("ALTER TABLE shop.items DROP PRIMARY KEY;");
        ObjectSql.Drop(table.Add(new DbObject(ObjectKind.UniqueKey, "u1")), My).ShouldBe("ALTER TABLE shop.items DROP INDEX u1;");
        ObjectSql.Drop(table.Add(new DbObject(ObjectKind.ForeignKey, "f1")), My).ShouldBe("ALTER TABLE shop.items DROP FOREIGN KEY f1;");
        ObjectSql.Drop(table.Add(new DbObject(ObjectKind.CheckConstraint, "c1")), My).ShouldBe("ALTER TABLE shop.items DROP CONSTRAINT c1;");
        var user = new DbObject(ObjectKind.Role, "ann@%");
        user.Properties["user"] = "ann";
        user.Properties["host"] = "localhost";
        ObjectSql.Drop(user, My).ShouldBe("DROP USER 'ann'@'localhost';");
        ObjectSql.Drop(new DbObject(ObjectKind.Role, "admin") { Subtype = "role" }, My).ShouldBe("DROP ROLE 'admin'@'%';");
        ObjectSql.Drop(trigger, My).ShouldBe("DROP TRIGGER shop.items_bi;");

        // Comments.
        ObjectSql.Comment(table, "goods", My).ShouldBe("ALTER TABLE shop.items COMMENT = 'goods';");
        ObjectSql.Comment(job, null, My).ShouldBe("ALTER EVENT shop.nightly COMMENT '';");
        ObjectSql.Comment(function, "x2", My).ShouldBe("ALTER FUNCTION shop.twice COMMENT 'x2';");
        Should.Throw<InvalidOperationException>(() => ObjectSql.Comment(column, "c", My));
    }

    [Fact]
    [Feature("EXPL-0162", "EXPL-0063")]
    public void Mysql_columns_change_with_their_whole_definition()
    {
        var (_, table) = Shop();
        var column = table.Add(new DbObject(ObjectKind.Column, "price"));
        const string Ddl = "CREATE TABLE `items` (\n  `id` int NOT NULL,\n  `price` decimal(8,2) DEFAULT '0.00' COMMENT 'it''s \\'net\\'',\n  PRIMARY KEY (`id`)\n)";
        ObjectSql.MySqlColumnChange(column, Ddl, My, newName: "cost").ShouldBe("ALTER TABLE shop.items CHANGE COLUMN `price` `cost` decimal(8,2) DEFAULT '0.00' COMMENT 'it''s \\'net\\'';");
        ObjectSql.MySqlColumnChange(column, Ddl, My, comment: "gross").ShouldBe("ALTER TABLE shop.items MODIFY COLUMN `price` decimal(8,2) DEFAULT '0.00' COMMENT 'gross';");
        ObjectSql.MySqlColumnChange(column, Ddl, My).ShouldBe("ALTER TABLE shop.items MODIFY COLUMN `price` decimal(8,2) DEFAULT '0.00';");
        ObjectSql.MySqlColumnChange(table.Add(new DbObject(ObjectKind.Column, "gone")), Ddl, My).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ObjectSql.MySqlColumnChange(null!, Ddl, My));
        Should.Throw<ArgumentNullException>(() => ObjectSql.MySqlColumnChange(column, null!, My));
        Should.Throw<ArgumentNullException>(() => ObjectSql.MySqlColumnChange(column, Ddl, null!));

        // A table's COMMENT='…' option goes only when asked; an unterminated string runs to the end.
        ObjectSql.WithoutComment(") ENGINE=InnoDB COMMENT='a''b'", "=").ShouldBe(") ENGINE=InnoDB");
        ObjectSql.WithoutComment(") ENGINE=InnoDB COMMENT='a'").ShouldBe(") ENGINE=InnoDB COMMENT='a'");
        ObjectSql.WithoutComment("int COMMENT 'open").ShouldBe("int");
        ObjectSql.WithoutComment("DEFAULT 'x\\").ShouldBe("DEFAULT 'x\\");
    }

    [Fact]
    [Feature("GRID-0185", "GRID-0186")]
    public void Enum_and_set_lists_are_read_as_mysql_writes_them() =>
        TableEditorViewModel.QuotedList("'a','it''s','back\\'slash','x\\").ShouldBe(["a", "it's", "back'slash"]);

    [AvaloniaFact]
    [Feature("GRID-0185", "GRID-0186")]
    public void A_set_member_ticked_without_a_cell_changes_nothing()
    {
        using var h = new Harness();
        var editor = new TableEditorViewModel(h.Services, new DataSource { Name = "N", DriverId = "mysql", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None }, new Dude.Sdk.Editing.TableRef(null, "t"));
        var member = new SetMember(editor.Value, "red", isChecked: false) { IsChecked = true };
        member.Name.ShouldBe("red");
        editor.Rows.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("GRID-0176", "GRID-0177", "EDIT-0140", "EDIT-0141")]
    public void Result_filters_value_copies_and_selection_edits()
    {
        using var h = new Harness();
        var c = new QueryConsoleViewModel(h.Services, h.Services.DataSources.Save(new DataSource { Name = "Unit", DriverId = "mysql", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None }));

        // The filter matches the text the grid shows; hidden values never match.
        var tab = new ResultTabViewModel("r", [new ColumnInfo { Ordinal = 0, Name = "a", TypeName = "text" }, new ColumnInfo { Ordinal = 1, Name = "b", TypeName = "blob" }], "select 1");
        object?[] row = ["Secret", new byte[] { 0xAB }];
        tab.Matches(row).ShouldBeTrue();
        tab.Filter = "0xab";
        tab.Matches(row).ShouldBeTrue();
        tab.Filter = "secret";
        tab.Matches(row).ShouldBeTrue();
        tab.Masked.Add(0);
        tab.Matches(row).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => tab.Matches(null!));
        ResultTabViewModel.ValueText(null).ShouldBe("NULL");
        ResultTabViewModel.ValueText(1.5m).ShouldBe(1.5m.ToString(System.Globalization.CultureInfo.CurrentCulture));
        ResultTabViewModel.ValueText(new Uri("https://x.test/")).ShouldBe("https://x.test/");
        tab.FieldTypes.Select(f => f.Name).ShouldBe(["a", "b"]);

        ResultTabViewModel.ValueText(new Nameless()).ShouldBeEmpty();
        Dude.App.Views.QueryConsoleView.CellText.Text(null).ShouldBe("NULL");

        // A value copied as shown or as a literal (nobody listening: nothing happens).
        c.CopyValue(1, quoted: false);
        var copied = new List<string>();
        c.CopyRequested += (_, text) => copied.Add(text);
        c.CopyValue(null, quoted: true);
        c.CopyValue("it's", quoted: true);
        c.CopyValue(7, quoted: false);
        copied.ShouldBe(["NULL", "'it''s'", "7"]);

        // Keyword case and invisible characters change the selection only.
        c.Text = "select 1;\nselect​ 2;";
        c.SelectionStart = 0;
        c.SelectionLength = 9;
        c.RecaseKeywords(upper: true);
        c.Text.ShouldStartWith("SELECT 1;\nselect");
        c.SelectionStart = 10;
        c.SelectionLength = c.Text.Length - 10;
        c.RemoveInvisible();
        c.Text.ShouldBe("SELECT 1;\nselect 2;");
        c.SelectionLength = 0;
        c.RecaseKeywords(upper: false);
        c.RemoveInvisible();
        c.Text.ShouldBe("select 1;\nselect 2;");
    }

    private sealed class Nameless
    {
        public override string? ToString() => null;
    }

    [AvaloniaFact]
    [Feature("EXPL-0179", "EXPL-0074")]
    public void Explorer_folders_and_drags_name_mysql_objects()
    {
        using var h = new Harness();
        var source = new DataSourceNode(h.ViewModel.Factory.Explorer, new DataSource { Name = "S", DriverId = "mysql" });
        var (schema, table) = Shop();
        ObjectNode.FolderOf(source, new DbObject(ObjectKind.Job, "e") { Subtype = "event" }, "k", "i").ShouldBe(("Explorer.Events", "Timer"));
        ObjectNode.FolderOf(source, new DbObject(ObjectKind.Job, "j"), "k", "i").ShouldBe(("k", "i"));
        ObjectNode.FolderOf(source, new DbObject(ObjectKind.Other, "p") { Subtype = "partition" }, "k", "i").ShouldBe(("Explorer.Partitions", "Columns2"));
        ObjectNode.FolderOf(source, new DbObject(ObjectKind.Other, "o"), "k", "i").ShouldBe(("k", "i"));
        ObjectNode.FolderOf(source, new DbObject(ObjectKind.Role, "r"), "k", "i").ShouldBe(("k", "i"), "users get a folder of their own once the server says databases are schemas");
        Dude.App.Views.ExplorerToolView.DragKey(null).ShouldBeNull();
        Dude.App.Views.ExplorerToolView.DragKey(new FolderNode("a/b")).ShouldBe("folder:a/b");
        Dude.App.Views.ExplorerToolView.DragKey(source).ShouldBe("source:" + source.Source.Id.ToString("N"));
        Dude.App.Views.ExplorerToolView.DragKey(new ObjectNode(source, null, table)).ShouldBe($"object:{source.Source.Id:N}:shop.items");
        Dude.App.Views.ExplorerToolView.DragKey(new ObjectNode(source, null, table.Add(new DbObject(ObjectKind.Column, "c")))).ShouldBeNull();
        schema.Name.ShouldBe("shop");
    }

    [AvaloniaFact]
    [Feature("EXPL-0069", "EXPL-0070", "EXPL-0071")]
    public void Data_search_conditions_follow_the_engine_and_its_version()
    {
        using var h = new Harness();
        var pg = h.Services.DataSources.Save(new DataSource { Name = "P", Host = "h", Port = 1, PasswordSource = PasswordSource.None });
        var my = h.Services.DataSources.Save(new DataSource { Name = "M", DriverId = "mysql", Host = "h", Port = 1, PasswordSource = PasswordSource.None });
        var column = new DbObject(ObjectKind.Column, "c");
        string Condition(DataSource source, Dude.Sdk.Servers.ServerProfile? server, MatchMode mode, bool caseSensitive) =>
            new FindInDataViewModel(h.Services, source, () => null) { Text = "a", Mode = mode, CaseSensitive = caseSensitive, Server = () => server }.Condition(column);

        Condition(pg, null, MatchMode.Exact, false).ShouldBe("lower(c::text) = lower('a')");
        Condition(pg, null, MatchMode.StartsWith, true).ShouldBe("c::text LIKE 'a%'");
        Condition(pg, null, MatchMode.Regex, true).ShouldBe("c::text ~ 'a'");
        Condition(pg, null, MatchMode.Regex, false).ShouldBe("c::text ~* 'a'");
        var maria = new Dude.Sdk.Servers.ServerProfile { Product = "MariaDB", Version = new Version(10, 6) };
        var mysql5 = new Dude.Sdk.Servers.ServerProfile { Product = "MySQL", Version = new Version(5, 7) };
        var mysql8 = new Dude.Sdk.Servers.ServerProfile { Product = "MySQL", Version = new Version(8, 4) };
        Condition(my, maria, MatchMode.Regex, true).ShouldBe("CAST(c AS CHAR) REGEXP '(?-i)a'");
        Condition(my, maria, MatchMode.Regex, false).ShouldBe("CAST(c AS CHAR) REGEXP '(?i)a'");
        Condition(my, mysql5, MatchMode.Regex, true).ShouldBe("CAST(c AS CHAR) REGEXP BINARY 'a'");
        Condition(my, mysql5, MatchMode.Regex, false).ShouldBe("CONVERT(CAST(c AS CHAR) USING utf8mb4) COLLATE utf8mb4_general_ci REGEXP 'a'");
        Condition(my, mysql8, MatchMode.Regex, true).ShouldBe("REGEXP_LIKE(CAST(c AS CHAR), 'a', 'c')");
        Condition(my, mysql8, MatchMode.Regex, false).ShouldBe("REGEXP_LIKE(CAST(c AS CHAR), 'a', 'i')");
        Condition(my, null, MatchMode.Regex, false).ShouldBe("CONVERT(CAST(c AS CHAR) USING utf8mb4) COLLATE utf8mb4_general_ci REGEXP 'a'", "an unknown version gets what every version has");
        Condition(my, null, MatchMode.Exact, true).ShouldBe("CAST(CAST(c AS CHAR) AS BINARY) = CAST('a' AS BINARY)");
    }
}
