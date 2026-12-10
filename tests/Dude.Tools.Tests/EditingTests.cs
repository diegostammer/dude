using System.Runtime.CompilerServices;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;

namespace Dude.Tools.Tests;

/// <summary>A session that records statements and transaction calls; each statement's outcome is scripted.</summary>
internal sealed class EditorSession : IDbSession
{
    public List<string> Log { get; } = [];

    public List<IReadOnlyList<QueryParameter>> Parameters { get; } = [];

    /// <summary>Rows affected (negative: no RowsAffected event) and error for a statement.</summary>
    public Func<string, (long Affected, string? Error)> Respond { get; set; } = _ => (1, null);

    public ServerProfile Server { get; } = new() { Product = "Fake", Version = new Version(1, 0) };

    public string SessionId => "1";

    public bool IsOpen => true;

    public string? CurrentDatabase => null;

    public string? CurrentSchema => null;

    public TransactionMode TransactionMode { get; set; } = TransactionMode.Auto;

    public TransactionStatus TransactionStatus => TransactionStatus.Idle;

    public event EventHandler<ServerMessage>? MessageReceived;

    public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Log.Add(sql + (options!.SavepointOnError ? " [savepoint]" : string.Empty));
        Parameters.Add(options.Parameters);
        await Task.Yield();
        var (affected, error) = Respond(sql);
        yield return new MessageEvent(new ServerMessage(MessageSeverity.Notice, "notice"));
        if (affected >= 0)
        {
            yield return new RowsAffected(affected, null);
        }

        yield return new RequestCompleted(TimeSpan.Zero, error is null ? null : new ServerMessage(MessageSeverity.Error, error), false);
    }

    public Task CancelAsync() => Task.CompletedTask;

    public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    /// <summary>Mode changes finish later (as on a real server), not at once.</summary>
    public bool SlowModeChanges { get; set; }

    public async Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default)
    {
        Log.Add("mode " + mode);
        TransactionMode = mode;
        if (SlowModeChanges)
        {
            await Task.Yield();
        }
    }

    public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        Log.Add("commit");
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        Log.Add("rollback");
        return Task.CompletedTask;
    }

    public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        MessageReceived?.Invoke(this, new ServerMessage(MessageSeverity.Info, "bye"));
        return ValueTask.CompletedTask;
    }
}

public class TableDataSqlTests
{
    private static readonly SqlDialect Pg = new() { Name = "pg", IdentifierCase = IdentifierCase.Lower, RowIdColumn = "ctid", RowIdSelect = "ctid::text" };
    private static readonly SqlDialect Plain = new() { Name = "plain" };
    private static readonly TableRef Orders = new("sales", "Orders");

    [Fact]
    [Feature("GRID-0032", "GRID-0045", "GRID-0046", "GRID-0047", "GRID-0049", "GRID-0095", "GRID-0120")]
    public void Page_queries_filter_sort_and_page_on_the_server()
    {
        var request = new TableDataRequest(Orders) { PageSize = 50, Offset = 100 };
        TableDataSql.Select(request, Pg).ShouldBe("SELECT * FROM sales.\"Orders\" OFFSET 100 ROWS FETCH NEXT 50 ROWS ONLY");
        TableDataSql.Select(request with { IncludeRowId = true }, Pg).ShouldBe("SELECT ctid::text AS dude_row_id, sales.\"Orders\".* FROM sales.\"Orders\" OFFSET 100 ROWS FETCH NEXT 50 ROWS ONLY");
        TableDataSql.Select(request with { IncludeRowId = true }, Plain).ShouldBe("SELECT * FROM \"sales\".\"Orders\" OFFSET 100 ROWS FETCH NEXT 50 ROWS ONLY");
        var ordered = new SqlDialect { Name = "tsql", LimitNeedsOrderBy = true };
        TableDataSql.Select(request, ordered).ShouldBe("SELECT * FROM \"sales\".\"Orders\" ORDER BY (SELECT NULL) OFFSET 100 ROWS FETCH NEXT 50 ROWS ONLY", "OFFSET needs an ORDER BY");
        TableDataSql.Select(request with { PageSize = 0 }, ordered).ShouldBe("SELECT * FROM \"sales\".\"Orders\"");

        var sorted = request with { Where = "  total > 10 ", Order = [new("total", Descending: true), new("Id")], PageSize = 0 };
        TableDataSql.Select(sorted, Pg).ShouldBe("SELECT * FROM sales.\"Orders\" WHERE total > 10 ORDER BY total DESC, \"Id\"");
        TableDataSql.Select(sorted with { OrderBy = " id desc nulls last " }, Pg).ShouldBe("SELECT * FROM sales.\"Orders\" WHERE total > 10 ORDER BY id desc nulls last");
        TableDataSql.Select(sorted with { OrderBy = " ", Order = [] }, Pg).ShouldBe("SELECT * FROM sales.\"Orders\" WHERE total > 10");

        Should.Throw<ArgumentNullException>(() => TableDataSql.Select(null!, Pg));
        Should.Throw<ArgumentNullException>(() => TableDataSql.Select(request, null!));
    }

    [Fact]
    [Feature("GRID-0036", "GRID-0096")]
    public void Row_counts_use_the_same_filter()
    {
        TableDataSql.Count(new TableDataRequest(Orders) { Where = "id > 1", PageSize = 10 }, Pg).ShouldBe("SELECT count(*) FROM sales.\"Orders\" WHERE id > 1");
        TableDataSql.Count(new TableDataRequest(Orders), Pg).ShouldBe("SELECT count(*) FROM sales.\"Orders\"");
        Should.Throw<ArgumentNullException>(() => TableDataSql.Count(null!, Pg));
        Should.Throw<ArgumentNullException>(() => TableDataSql.Count(new TableDataRequest(Orders), null!));
    }

    [Fact]
    [Feature("GRID-0050", "GRID-0026", "GRID-0247")]
    public void Quick_filters_compare_values_and_handle_null()
    {
        TableDataSql.EqualTo("total", 9.5m, Pg).ShouldBe("total = 9.5");
        TableDataSql.EqualTo("Note", null, Pg).ShouldBe("\"Note\" IS NULL");
        TableDataSql.EqualTo("note", DBNull.Value, Pg).ShouldBe("note IS NULL");
        TableDataSql.NotEqualTo("note", "a'b", Pg).ShouldBe("note <> 'a''b'");
        TableDataSql.NotEqualTo("note", null, Pg).ShouldBe("note IS NOT NULL");
        TableDataSql.Contains("note", "50%_off\\", Pg).ShouldBe("CAST(note AS VARCHAR(4000)) LIKE '%50\\%\\_off\\\\%' ESCAPE '\\'");
        TableDataSql.Contains("note", "ä", new SqlDialect { Name = "own", IdentifierCase = IdentifierCase.Lower, TextCastType = "CLOB" }).ShouldBe("CAST(note AS CLOB) LIKE '%ä%' ESCAPE '\\'");

        TableDataSql.In("id", [1, 2, 2, 3], Pg).ShouldBe("id IN (1, 2, 3)");
        TableDataSql.In("id", [1, null], Pg).ShouldBe("(id IN (1) OR id IS NULL)");
        TableDataSql.In("id", [DBNull.Value], Pg).ShouldBe("id IS NULL");
        TableDataSql.In("id", [], Pg).ShouldBe("1 = 0");

        TableDataSql.And().ShouldBeNull();
        TableDataSql.And(" a = 1 ", null, " ").ShouldBe("a = 1");
        TableDataSql.And("a = 1", "b = 2 OR c = 3").ShouldBe("(a = 1) AND (b = 2 OR c = 3)");

        Should.Throw<ArgumentNullException>(() => TableDataSql.EqualTo("a", 1, null!));
        Should.Throw<ArgumentNullException>(() => TableDataSql.NotEqualTo("a", 1, null!));
        Should.Throw<ArgumentNullException>(() => TableDataSql.Contains("a", null!, Pg));
        Should.Throw<ArgumentNullException>(() => TableDataSql.Contains("a", "x", null!));
        Should.Throw<ArgumentNullException>(() => TableDataSql.In("a", null!, Pg));
        Should.Throw<ArgumentNullException>(() => TableDataSql.In("a", [], null!));
        Should.Throw<ArgumentNullException>(() => TableDataSql.And(null!));
    }
}

public class RowIdentityTests
{
    private static readonly SqlDialect Pg = new() { Name = "pg", IdentifierCase = IdentifierCase.Lower, RowIdColumn = "ctid", RowIdSelect = "ctid::text" };
    private static readonly SqlDialect Plain = new() { Name = "plain" };

    private static DbObject Table(ObjectKind kind = ObjectKind.Table, params DbObject[] children)
    {
        var table = new DbObject(kind, "t");
        table.Add(new DbObject(ObjectKind.Column, "b") { Column = new ColumnDetails("int", Nullable: true, Position: 2) });
        table.Add(new DbObject(ObjectKind.Column, "a") { Column = new ColumnDetails("int", Nullable: false, Position: 1) });
        foreach (var child in children)
        {
            table.Add(child);
        }

        return table;
    }

    private static void Same(RowIdentity actual, string[] columns, bool unique, bool usesRowId = false)
    {
        actual.Columns.ShouldBe(columns);
        actual.IsUnique.ShouldBe(unique);
        actual.UsesRowId.ShouldBe(usesRowId);
    }

    [Fact]
    [Feature("DATA-0044", "DATA-0036", "DATA-0087")]
    public void Rows_are_identified_by_the_best_key_available()
    {
        var pk = new DbObject(ObjectKind.PrimaryKey, "t_pkey") { Key = new KeyDetails(["a"]) };
        Same(RowIdentity.Choose(Table(ObjectKind.Table, pk), Pg), ["a"], true);

        // A virtual key chosen by the user wins; an empty one is ignored.
        RowIdentity.Choose(Table(ObjectKind.Table, pk), Pg, ["b"]).Columns.ShouldBe(["b"]);
        RowIdentity.Choose(Table(ObjectKind.Table, pk), Pg, []).Columns.ShouldBe(["a"]);

        // A unique key counts only when its columns are NOT NULL; key objects without details are skipped.
        var nullable = new DbObject(ObjectKind.UniqueKey, "t_b_key") { Key = new KeyDetails(["b"]) };
        var unique = new DbObject(ObjectKind.UniqueKey, "t_a_key") { Key = new KeyDetails(["a"]) };
        var bare = new DbObject(ObjectKind.UniqueKey, "t_x_key");
        var bareKey = new DbObject(ObjectKind.PrimaryKey, "t_x_pkey");
        Same(RowIdentity.Choose(Table(ObjectKind.Table, bareKey, bare, nullable, unique), Pg), ["a"], true);

        // Without keys: the row id where the engine has one, else every column (then not unique).
        Same(RowIdentity.Choose(Table(ObjectKind.Table, nullable), Pg), ["ctid"], true, usesRowId: true);
        var all = RowIdentity.Choose(Table(ObjectKind.Table), Plain);
        all.Columns.ShouldBe(["a", "b"]);
        all.IsUnique.ShouldBeFalse();
        Same(RowIdentity.Choose(Table(ObjectKind.View), Pg), ["a", "b"], false);
        RowIdentity.Choose(Table(ObjectKind.ForeignTable, pk), Pg).CanEdit.ShouldBeTrue();
        RowIdentity.Choose(Table(ObjectKind.MaterializedView), Pg).CanEdit.ShouldBeFalse();
        RowIdentity.Choose(Table(ObjectKind.MaterializedView), Pg, ["a"]).CanEdit.ShouldBeFalse();
        RowIdentity.Choose(Table(ObjectKind.MaterializedView, pk), Pg).CanEdit.ShouldBeFalse();
        RowIdentity.Choose(Table(ObjectKind.MaterializedView, unique), Pg).CanEdit.ShouldBeFalse();

        Should.Throw<ArgumentNullException>(() => RowIdentity.Choose(null!, Pg));
        Should.Throw<ArgumentNullException>(() => RowIdentity.Choose(Table(), null!));
    }
}

public class CellStatisticsTests
{
    [Fact]
    [Feature("GRID-0056", "GRID-0057", "GRID-0105", "GRID-0163")]
    public void Selected_cells_are_summed_counted_and_ranged()
    {
        var numbers = CellStatistics.Of([3, 1.5m, null, DBNull.Value, 3, (byte)2, 4L, 2.5f, 0.5d]);
        numbers.Count.ShouldBe(9);
        numbers.Nulls.ShouldBe(2);
        numbers.Distinct.ShouldBe(6);
        numbers.Sum.ShouldBe(16.5m);
        numbers.Average.ShouldBe(16.5m / 7);
        numbers.Min.ShouldBe(0.5d);
        numbers.Max.ShouldBe(4L);

        var text = CellStatistics.Of(["pear", "apple", "fig"]);
        text.Sum.ShouldBeNull();
        text.Average.ShouldBeNull();
        text.Min.ShouldBe("apple");
        text.Max.ShouldBe("pear");

        var mixed = CellStatistics.Of(["a", 1]);
        mixed.Sum.ShouldBeNull();
        mixed.Min.ShouldBeNull();
        CellStatistics.Of([new byte[] { 1 }]).Min.ShouldBeNull();
        CellStatistics.Of([float.NaN, double.NaN, 1e30]).Sum.ShouldBeNull();

        var empty = CellStatistics.Of([]);
        empty.ShouldBe(new CellStatistics(0, 0, 0, null, null, null, null));
        Should.Throw<ArgumentNullException>(() => CellStatistics.Of(null!));
    }
}

public class EditBufferTests
{
    private static readonly SqlDialect Pg = new() { Name = "pg", IdentifierCase = IdentifierCase.Lower, RowIdColumn = "ctid", RowIdSelect = "ctid::text" };
    private static readonly TableRef Orders = new("sales", "orders");

    private static ColumnInfo Col(int ordinal, string name, bool generated = false) =>
        new() { Ordinal = ordinal, Name = name, TypeName = "text", IsGenerated = generated };

    private static readonly ColumnInfo[] Columns = [Col(0, "id"), Col(1, "note"), Col(2, "total"), Col(3, "stamp", generated: true)];

    private static EditBuffer Buffer(RowIdentity? identity = null)
    {
        var buffer = new EditBuffer(Orders, Columns, identity ?? new RowIdentity(["id"], true));
        buffer.Load([[1, "a", 10m, "t1"], [2, "b", 20m, "t2"], [3, null, 30m, "t3"]]);
        return buffer;
    }

    [Fact]
    public void A_row_is_found_again_by_its_key_and_a_value_read_again_fills_it()
    {
        var buffer = Buffer();
        var row = buffer.Rows[0];
        buffer.KeyCondition(row, Pg).ShouldBe("id = 1");
        new EditBuffer(Orders, [.. Columns, Col(4, TableDataSql.RowIdAlias)], new RowIdentity(["ctid"], true, UsesRowId: true)).KeyCondition(row, Pg).ShouldBeNull();
        new EditBuffer(Orders, Columns, new RowIdentity(["nope"], true) { CanEdit = false }).KeyCondition(row, Pg).ShouldBeNull();
        Buffer(new RowIdentity(["id"], false)).KeyCondition(row, Pg).ShouldBeNull();
        Buffer(new RowIdentity([], true)).KeyCondition(row, Pg).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => buffer.KeyCondition(null!, Pg));

        Buffer().Fill(Buffer().Rows[0], 1, "nobody listens");
        var changes = 0;
        buffer.Changed += (_, _) => changes++;
        buffer.Fill(row, 1, "all of it");
        (row.Values[1], row.Original[1], row.State, changes).ShouldBe(("all of it", "all of it", RowState.Unchanged, 1));
        buffer.SetValue(row, 2, 99m);
        buffer.Fill(row, 2, 11m);
        (row.Values[2], row.Original[2]).ShouldBe((99m, 11m)); // the edit stays
        Should.Throw<ArgumentNullException>(() => buffer.Fill(null!, 0, null));
    }

    [Fact]
    public void Changes_are_announced_to_listeners_and_work_without_any()
    {
        foreach (var listen in new[] { false, true })
        {
            var buffer = new EditBuffer(Orders, Columns, new RowIdentity(["id"], true));
            var changed = 0;
            if (listen)
            {
                buffer.Changed += (_, _) => changed++;
            }

            buffer.Load([[1, "a", 10m, "t1"]]);
            buffer.SetValue(buffer.Rows[0], 1, "b");
            buffer.Undo();
            buffer.Redo();
            buffer.AcceptChanges();
            buffer.Rows[0].Values[1].ShouldBe("b");
            changed.ShouldBe(listen ? 5 : 0);
        }
    }

    [Fact]
    [Feature("DATA-0003", "DATA-0007", "DATA-0011", "DATA-0012", "DATA-0052", "DATA-0086", "DATA-0022")]
    public void Edits_are_staged_per_cell_and_can_set_null_default_or_sql()
    {
        var buffer = Buffer();
        var changed = 0;
        buffer.Changed += (_, _) => changed++;
        buffer.HasChanges.ShouldBeFalse();
        var row = buffer.Rows[0];

        buffer.SetValue(row, 1, "z");
        row.State.ShouldBe(RowState.Modified);
        row.IsChanged(1).ShouldBeTrue();
        row.IsChanged(0).ShouldBeFalse();
        row.Values[1].ShouldBe("z");
        row.Original[1].ShouldBe("a");
        row.EditOf(1).ShouldBe(new CellAssignment("note", "z"));

        // Setting the original value back clears the edit and the row's state.
        buffer.SetValue(row, 1, "a");
        row.State.ShouldBe(RowState.Unchanged);
        buffer.HasChanges.ShouldBeFalse();

        buffer.SetValue(buffer.Rows[1], 1, null);
        buffer.SetDefault(buffer.Rows[1], 2);
        buffer.SetExpression(buffer.Rows[2], 1, " upper('x') ");
        buffer.Rows[1].Values[2].ShouldBeNull();
        buffer.Rows[1].EditOf(2)!.IsDefault.ShouldBeTrue();
        buffer.Rows[2].EditOf(1)!.Expression.ShouldBe("upper('x')");
        buffer.ChangeCount.ShouldBe(2);
        changed.ShouldBe(5);

        Should.Throw<ArgumentException>(() => buffer.SetExpression(row, 1, " "));
        Should.Throw<InvalidOperationException>(() => buffer.SetValue(row, 3, "x")).Message.ShouldContain("stamp");
        buffer.IsReadOnly(3).ShouldBeTrue();
        buffer.IsReadOnly(1).ShouldBeFalse();

        var statements = buffer.Preview(new DmlBuilder(Pg));
        statements.Select(s => s.Preview).ShouldBe([
            "UPDATE sales.orders SET note = NULL, total = DEFAULT WHERE id = 2",
            "UPDATE sales.orders SET note = upper('x') WHERE id = 3",
        ]);
        Should.Throw<ArgumentNullException>(() => buffer.Preview(null!));
        Should.Throw<ArgumentNullException>(() => buffer.SetMany(null!, new CellAssignment("note", 1)));
        Should.Throw<ArgumentNullException>(() => buffer.SetMany([], null!));
    }

    [Fact]
    [Feature("DATA-0008", "DATA-0085", "DATA-0084", "DATA-0031", "DATA-0018")]
    public void Multi_cell_edits_undo_redo_and_revert()
    {
        var buffer = Buffer();
        buffer.CanUndo.ShouldBeFalse();
        buffer.Undo();
        buffer.Redo();

        buffer.SetMany([(buffer.Rows[0], 1), (buffer.Rows[1], 1), (buffer.Rows[1], 2)], new CellAssignment("ignored", "same"));
        buffer.Rows.Select(r => r.Values[1]).ShouldBe(["same", "same", null]);
        buffer.Rows[1].Values[2].ShouldBe("same");

        var added = buffer.AddRow(0);
        buffer.Rows[0].ShouldBe(added);
        buffer.Delete([buffer.Rows[3]]);
        buffer.Rows[3].State.ShouldBe(RowState.Deleted);
        buffer.ChangeCount.ShouldBe(4);

        buffer.Undo(); // delete
        buffer.Rows[3].State.ShouldBe(RowState.Unchanged);
        buffer.Undo(); // add
        buffer.Rows.Count.ShouldBe(3);
        buffer.Undo(); // multi-cell edit, one step
        buffer.HasChanges.ShouldBeFalse();
        buffer.CanUndo.ShouldBeFalse();
        buffer.CanRedo.ShouldBeTrue();

        buffer.Redo();
        buffer.Redo();
        buffer.Rows[0].ShouldBe(added);
        buffer.Rows[1].Values[1].ShouldBe("same");
        buffer.Redo();
        buffer.Rows[3].State.ShouldBe(RowState.Deleted);

        // A new edit clears redo.
        buffer.Undo();
        buffer.SetValue(buffer.Rows[3], 1, "q");
        buffer.CanRedo.ShouldBeFalse();

        // Revert selected rows: modified rows get their values back, new rows go away; unchanged rows are ignored.
        buffer.Revert([buffer.Rows[1], added]);
        buffer.Rows.Count.ShouldBe(3);
        buffer.Rows[0].Values[1].ShouldBe("a");
        buffer.Rows[0].State.ShouldBe(RowState.Unchanged);
        buffer.Undo();
        buffer.Rows[0].ShouldBe(added);
        buffer.Rows[1].Values[1].ShouldBe("same");

        buffer.Delete([buffer.Rows[2]]);
        buffer.RevertAll();
        buffer.HasChanges.ShouldBeFalse();
        buffer.Rows.Count.ShouldBe(3);
        buffer.Revert([buffer.Rows[0]]);

        Should.Throw<ArgumentNullException>(() => buffer.Revert(null!));
        Should.Throw<ArgumentNullException>(() => buffer.Delete(null!));
        Should.Throw<ArgumentNullException>(() => buffer.Load(null!));
    }

    [Fact]
    [Feature("DATA-0050", "DATA-0060", "DATA-0015", "DATA-0043")]
    public void New_duplicated_and_deleted_rows_become_inserts_and_deletes()
    {
        var buffer = Buffer();
        var row = buffer.AddRow();
        buffer.Rows[^1].ShouldBe(row);
        buffer.SetValue(row, 1, "new");
        row.State.ShouldBe(RowState.Inserted);

        buffer.SetDefault(buffer.Rows[0], 2);
        buffer.SetExpression(buffer.Rows[0], 1, "lower('Q')");
        var copy = buffer.DuplicateRow(buffer.Rows[0]);
        buffer.Rows[1].ShouldBe(copy);
        copy.Values[0].ShouldBe(1);
        copy.EditOf(2)!.IsDefault.ShouldBeTrue();
        copy.EditOf(1)!.Expression.ShouldBe("lower('Q')");
        copy.EditOf(3).ShouldBeNull(); // generated columns are not copied

        var empty = buffer.AddRow();
        buffer.Delete([buffer.Rows[2], empty]);
        buffer.Rows.ShouldNotContain(empty);

        var changes = buffer.Changes();
        changes.Select(c => c.Change.Kind).ShouldBe([ChangeKind.Delete, ChangeKind.Update, ChangeKind.Insert, ChangeKind.Insert]);
        changes[0].Change.Key.ShouldBe([new KeyValuePair<string, object?>("id", 2)]);
        changes[2].Change.Key.ShouldBeEmpty();
        buffer.Preview(new DmlBuilder(Pg)).Select(s => s.Preview).ShouldBe([
            "DELETE FROM sales.orders WHERE id = 2",
            "UPDATE sales.orders SET note = lower('Q'), total = DEFAULT WHERE id = 1",
            "INSERT INTO sales.orders (id, note, total) VALUES (1, lower('Q'), DEFAULT)",
            "INSERT INTO sales.orders (note) VALUES ('new')",
        ]);

        buffer.AcceptChanges();
        buffer.HasChanges.ShouldBeFalse();
        buffer.CanUndo.ShouldBeFalse();
        buffer.Rows.Count.ShouldBe(4);
        buffer.Rows[0].Original[1].ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => buffer.DuplicateRow(null!));
    }

    [Fact]
    [Feature("DATA-0005", "DATA-0009", "DATA-0033", "DATA-0088")]
    public void Pasted_cells_fill_rows_and_add_new_ones()
    {
        var buffer = Buffer();
        buffer.Paste(1, 1, [["x", "11", "skipped-generated", "past-the-end"], ["", "12"], ["new", "13"], [null]]);
        buffer.Rows[1].Values.ShouldBe(new object?[] { 2, "x", "11", "t2" });
        buffer.Rows[2].Values[1].ShouldBe(string.Empty);
        buffer.Rows[3].State.ShouldBe(RowState.Inserted);
        buffer.Rows[3].Values[1].ShouldBe("new");
        buffer.Rows[4].Values[1].ShouldBeNull();
        buffer.Undo();
        buffer.Rows.Count.ShouldBe(3);
        buffer.HasChanges.ShouldBeFalse();

        buffer.Paste(0, 1, [[""]], emptyIsNull: true);
        buffer.Rows[0].Values[1].ShouldBeNull();
        buffer.Paste(0, 1, [["v"]], emptyIsNull: true);
        buffer.Rows[0].Values[1].ShouldBe("v");
        Should.Throw<ArgumentNullException>(() => buffer.Paste(0, 0, null!));
    }

    [Fact]
    [Feature("DATA-0020")]
    public void Read_only_tables_and_row_ids()
    {
        var view = new EditBuffer(Orders, Columns, new RowIdentity(["nope"], false) { CanEdit = false });
        view.Load([[1, "a", 1m, "t"]]);
        view.IsReadOnly(1).ShouldBeTrue();
        Should.Throw<InvalidOperationException>(() => view.SetValue(view.Rows[0], 1, "b"));
        Should.Throw<InvalidOperationException>(() => view.Delete(view.Rows));
        Should.Throw<InvalidOperationException>(() => view.Paste(0, 0, [["1"]]));

        Should.Throw<ArgumentException>(() => new EditBuffer(Orders, Columns, new RowIdentity(["nope"], true))).Message.ShouldContain("nope");
        Should.Throw<ArgumentNullException>(() => new EditBuffer(null!, Columns, new RowIdentity([], true)));
        Should.Throw<ArgumentNullException>(() => new EditBuffer(Orders, null!, new RowIdentity([], true)));
        Should.Throw<ArgumentNullException>(() => new EditBuffer(Orders, Columns, null!));

        // A keyless table is edited through its row id, read into a hidden column.
        ColumnInfo[] withRowId = [Col(0, TableDataSql.RowIdAlias), Col(1, "note")];
        var keyless = new EditBuffer(Orders, withRowId, new RowIdentity(["ctid"], true, UsesRowId: true));
        keyless.RowIdOrdinal.ShouldBe(0);
        keyless.IsReadOnly(0).ShouldBeTrue();
        keyless.Load([["(0,1)", "a"]]);
        keyless.SetValue(keyless.Rows[0], 1, "b");
        keyless.Preview(new DmlBuilder(Pg)).Single().Preview.ShouldBe("UPDATE sales.orders SET note = 'b' WHERE ctid = '(0,1)'");
        var copy = keyless.DuplicateRow(keyless.Rows[0]);
        copy.Values[0].ShouldBeNull();

        var table = new DbObject(ObjectKind.Table, "orders");
        table.Add(new DbObject(ObjectKind.Column, "note") { Column = new ColumnDetails("text", true, 2) });
        table.Add(new DbObject(ObjectKind.Column, "total") { Column = new ColumnDetails("numeric", true, 3) { GeneratedExpression = "1" } });
        table.Add(new DbObject(ObjectKind.Column, "id"));
        EditBuffer.MarkGenerated([Col(0, "id"), Col(1, "note"), Col(2, "total")], table).Select(c => c.IsGenerated).ShouldBe([false, false, true]);

        // Server-numbered columns (AUTO_INCREMENT, identity) are left out of duplicated rows; their type goes with each change.
        var numbered = new DbObject(ObjectKind.Table, "orders");
        numbered.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) { IsIdentity = true } });
        var marked = EditBuffer.MarkGenerated([Col(0, "id"), Col(1, "note")], numbered);
        marked.Select(c => c.IsAutoIncrement).ShouldBe([true, false]);
        var counted = new EditBuffer(Orders, marked, new RowIdentity(["id"], true));
        counted.Load([[1, "a"]]);
        var twin = counted.DuplicateRow(counted.Rows[0]);
        twin.Values.ShouldBe([null, "a"]);
        counted.Changes().Single().Change.Values.Single().TypeName.ShouldBe("text");
        Should.Throw<ArgumentNullException>(() => EditBuffer.MarkGenerated(null!, table));
        Should.Throw<ArgumentNullException>(() => EditBuffer.MarkGenerated([], null!));

        var all = new EditBuffer(Orders, Columns, new RowIdentity(["id", "note"], false));
        all.RowIdOrdinal.ShouldBe(-1);
        all.Load([[1, "a", 1m, "t"]]);
        all.Delete(all.Rows);
        all.Changes().Single().Change.KeyIsUnique.ShouldBeFalse();
    }
}

public class ChangeSubmitterTests
{
    private static readonly SqlDialect Pg = new() { Name = "pg", IdentifierCase = IdentifierCase.Lower };
    private static readonly TableRef Orders = new(null, "orders");

    private static RowChange Update(int id) => new(ChangeKind.Update, Orders) { Key = [new("id", id)], Values = [new CellAssignment("note", "x")] };

    private static RowChange Insert() => new(ChangeKind.Insert, Orders) { Values = [new CellAssignment("note", "x")] };

    private static Task<SubmitResult> Submit(IDbSession session, IReadOnlyList<RowChange> changes, bool commit = false, DmlBuilder? builder = null) =>
        ChangeSubmitter.SubmitAsync(session, builder ?? new DmlBuilder(Pg), changes, commit, cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    [Feature("DATA-0016", "DATA-0062")]
    public async Task Auto_commit_sessions_run_changes_in_one_transaction()
    {
        var session = new EditorSession { Respond = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? (3, null) : (1, null) };
        var result = await Submit(session, [Update(1), Insert()]);
        result.ShouldBe(new SubmitResult(2, 4));
        result.Succeeded.ShouldBeTrue();
        session.Log.ShouldBe(["mode Manual", "UPDATE orders SET note = @p1 WHERE id = @p2", "INSERT INTO orders (note) VALUES (@p1)", "commit", "mode Auto"]);
        session.Parameters[0].Select(p => p.Value).ShouldBe(["x", (object)1]);

        // Any failure rolls everything back and names the change that failed.
        session = new EditorSession { TransactionMode = TransactionMode.Smart, Respond = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? (-1, "duplicate key") : (1, null) };
        result = await Submit(session, [Update(1), Insert()]);
        result.ShouldBe(new SubmitResult(1, 1, SubmitFailure.ServerError, "duplicate key", 1));
        result.Succeeded.ShouldBeFalse();
        session.Log.ShouldBe(["mode Manual", "UPDATE orders SET note = @p1 WHERE id = @p2", "INSERT INTO orders (note) VALUES (@p1)", "rollback", "mode Smart"]);
    }

    [Fact]
    [Feature("DATA-0024", "DATA-0047")]
    public async Task Rows_changed_by_someone_else_stop_the_submit()
    {
        var session = new EditorSession { Respond = _ => (0, null) };
        var result = await Submit(session, [Update(5)]);
        result.Failure.ShouldBe(SubmitFailure.RowNotFound);
        result.Error.ShouldBe("UPDATE orders SET note = 'x' WHERE id = 5");
        session.Log.ShouldContain("rollback");

        session = new EditorSession { Respond = _ => (2, null) };
        (await Submit(session, [Update(5)])).Failure.ShouldBe(SubmitFailure.TooManyRows);

        // An insert affecting no rows (e.g. a rule or trigger skipped it) is not a conflict.
        session = new EditorSession { Respond = _ => (0, null) };
        (await Submit(session, [Insert()])).Succeeded.ShouldBeTrue();
    }

    [Fact]
    [Feature("DATA-0016", "DATA-0062")]
    public async Task Manual_transactions_are_joined_and_committed_only_on_request()
    {
        var session = new EditorSession { TransactionMode = TransactionMode.Manual };
        (await Submit(session, [Update(1)])).Succeeded.ShouldBeTrue();
        session.Log.ShouldBe(["UPDATE orders SET note = @p1 WHERE id = @p2 [savepoint]"]);

        session.Log.Clear();
        (await Submit(session, [Update(1)], commit: true)).Succeeded.ShouldBeTrue();
        session.Log.ShouldBe(["UPDATE orders SET note = @p1 WHERE id = @p2 [savepoint]", "commit"]);

        // A failure leaves the user's transaction open (the statement was rolled back to its savepoint).
        session.Log.Clear();
        session.Respond = _ => (-1, "boom");
        (await Submit(session, [Update(1)], commit: true)).Error.ShouldBe("boom");
        session.Log.ShouldBe(["UPDATE orders SET note = @p1 WHERE id = @p2 [savepoint]"]);

        Should.Throw<ArgumentNullException>(() => ChangeSubmitter.SubmitAsync(null!, new DmlBuilder(Pg), [], cancellationToken: TestContext.Current.CancellationToken));
        Should.Throw<ArgumentNullException>(() => ChangeSubmitter.SubmitAsync(session, null!, [], cancellationToken: TestContext.Current.CancellationToken));
        Should.Throw<ArgumentNullException>(() => Submit(session, null!));
    }

    [Fact]
    [Feature("DATA-0016")]
    public async Task A_session_that_fails_mid_submit_gets_its_transaction_mode_back()
    {
        var auto = new EditorSession { Respond = _ => throw new TimeoutException("lost") };
        await Should.ThrowAsync<TimeoutException>(() => Submit(auto, [Update(1)]));
        auto.Log.ShouldBe(["mode Manual", "UPDATE orders SET note = @p1 WHERE id = @p2", "mode Auto"]);
        auto.TransactionMode.ShouldBe(TransactionMode.Auto);

        var manual = new EditorSession { TransactionMode = TransactionMode.Manual, Respond = _ => throw new TimeoutException("lost") };
        await Should.ThrowAsync<TimeoutException>(() => Submit(manual, [Update(1)]));
        manual.Log.ShouldBe(["UPDATE orders SET note = @p1 WHERE id = @p2 [savepoint]"]);
    }
}

public class EditableResultTests
{
    private static ColumnInfo Col(int ordinal, string name, ColumnSource? source, bool key = false) =>
        new() { Ordinal = ordinal, Name = name, TypeName = "text", Source = source, IsKey = key };

    [Fact]
    [Feature("DATA-0042", "DATA-0047", "GRID-0133")]
    public void Results_from_one_table_with_its_key_are_editable()
    {
        ColumnInfo[] columns =
        [
            Col(0, "id", new("sales", "orders", "id"), key: true),
            Col(1, "who", new("sales", "orders", "customer")),
            Col(2, "twice", null),
            Col(3, "id2", new("sales", "orders", "id"), key: true),
        ];
        var result = EditableResult.Of(columns).ShouldNotBeNull();
        result.Table.ShouldBe(new TableRef("sales", "orders"));
        result.Identity.Columns.ShouldBe(["id"]);
        result.Columns.Select(c => c.Name).ShouldBe(["id", "customer", "twice", "id2"]);
        result.Columns.Select(c => c.IsGenerated).ShouldBe([false, false, true, true]);

        // A joined table without its key in the result stays read-only; no table at all, or no key: not editable.
        var joined = EditableResult.Of([.. columns, Col(4, "x", new("sales", "items", "x"))]).ShouldNotBeNull();
        joined.Columns[4].IsGenerated.ShouldBeTrue();
        joined.Sources.ShouldHaveSingleItem().Table.ShouldBe(new TableRef("sales", "orders"));
        EditableResult.Of([Col(0, "n", null)]).ShouldBeNull();
        EditableResult.Of([Col(0, "note", new(null, "notes", "note"))]).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => EditableResult.Of(null!));
    }

    [Fact]
    [Feature("DATA-0019")]
    public void Joined_results_update_each_table_by_its_own_key()
    {
        ColumnInfo[] columns =
        [
            Col(0, "id", new("s", "orders", "id"), key: true),
            Col(1, "total", new("s", "orders", "total")),
            Col(2, "id", new("s", "customers", "id"), key: true),
            Col(3, "name", new("s", "customers", "name")),
        ];
        var result = EditableResult.Of(columns).ShouldNotBeNull();
        result.Sources.Select(t => t.Table.Name).ShouldBe(["orders", "customers"]);
        result.Sources[1].KeyOrdinals.ShouldBe([2]);
        var buffer = new EditBuffer(result.Table, result.Columns, result.Identity) { Sources = result.Sources };
        buffer.CanAddRows.ShouldBeFalse();
        buffer.Load([[1, 10m, 7, "Ada"], [2, 20m, 8, "Bob"]]);
        buffer.SetValue(buffer.Rows[0], 1, 11m);
        buffer.SetValue(buffer.Rows[0], 3, "Ada L.");
        buffer.SetValue(buffer.Rows[1], 3, "Bo");
        var changes = buffer.Changes();
        changes.Select(c => (c.Change.Table.Name, string.Join(",", c.Change.Key.Select(k => $"{k.Key}={k.Value}")), string.Join(",", c.Change.Values.Select(v => v.Column))))
            .ShouldBe([("orders", "id=1", "total"), ("customers", "id=7", "name"), ("customers", "id=8", "name")]);
        Should.Throw<InvalidOperationException>(() => buffer.AddRow());
        Should.Throw<InvalidOperationException>(() => buffer.DuplicateRow(buffer.Rows[0]));
        Should.Throw<InvalidOperationException>(() => buffer.Delete([buffer.Rows[0]]));
    }
}
