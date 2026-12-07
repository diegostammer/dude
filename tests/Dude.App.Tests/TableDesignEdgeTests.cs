using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Drivers.MySql;
using Dude.Drivers.SqlServer;
using Dude.Sdk.Modeling;

namespace Dude.App.Tests;

/// <summary>The table designer's column flags and options: keys and indexes following a renamed column, primary keys made and emptied, per-server names and options.</summary>
public class TableDesignEdgeTests
{
    private static ModelTable Table(params string[] columns) => new()
    {
        Name = "orders",
        Columns = [.. columns.Select(c => new ModelColumn { Name = c, Type = "INT" })],
    };

    [AvaloniaFact]
    [Feature("DSGN-0011")]
    public void A_renamed_column_takes_its_indexes_and_keys_along()
    {
        var table = Table("id", "customer", "note");
        table.Indexes.Add(new ModelIndex { Name = "ix", Columns = [new() { Column = "customer" }, new() { Column = "note" }] });
        table.ForeignKeys.Add(new ModelForeignKey { Name = "fk", Columns = ["customer", "id"], ReferencedTable = "customers", ReferencedColumns = ["id", "x"] });
        var designer = new TableDesignViewModel(table, MySqlModelSql.Instance, () => [], _ => { }, () => { });
        designer.Columns.Single(c => c.Name == "customer").Name = " buyer ";
        table.Indexes[0].Columns.Select(c => c.Column).ShouldBe(["buyer", "note"]);
        table.ForeignKeys[0].Columns.ShouldBe(["buyer", "id"]);
    }

    [AvaloniaFact]
    [Feature("DSGN-0011")]
    public void Primary_keys_are_made_extended_and_dropped_with_their_last_column()
    {
        var table = Table("a", "b");
        var designer = new TableDesignViewModel(table, MySqlModelSql.Instance, () => [], _ => { }, () => { });
        var (a, b) = (designer.Columns[0], designer.Columns[1]);
        a.PrimaryKey = true;
        table.PrimaryKey.ShouldNotBeNull().Columns.Select(c => c.Column).ShouldBe(["a"]);
        b.PrimaryKey = true;
        table.PrimaryKey!.Columns.Select(c => c.Column).ShouldBe(["a", "b"]);
        a.PrimaryKey = false;
        table.PrimaryKey.ShouldNotBeNull();
        b.PrimaryKey = false;
        table.PrimaryKey.ShouldBeNull("the last column out drops the key");

        // A unique column's key is named after the column; on SQL Server after the table too.
        a.Unique = true;
        table.Indexes.ShouldContain(i => i.Name == "a_UNIQUE");
        var ms = new TableDesignViewModel(Table("c"), SqlServerModelSql.Instance, () => [], _ => { }, () => { });
        ms.Columns[0].Unique = true;
        ms.Table.Indexes.ShouldContain(i => i.Name == "UQ_orders_c");
    }

    [AvaloniaFact]
    [Feature("DSGN-0069")]
    public void Partitioning_memory_optimized_and_system_versioned_tables()
    {
        var my = new TableDesignViewModel(Table("id"), MySqlModelSql.Instance, () => [], _ => { }, () => { });
        my.PartitionMethod = "HASH";
        my.Table.Partitioning.ShouldNotBeNull();
        my.PartitionMethod = string.Empty;
        my.Table.Partitioning.ShouldBeNull();
        my.HasIndexMethods.ShouldBeTrue();

        // SQL Server: index methods for memory-optimized tables only; system versioning adds its period columns once.
        var ms = new TableDesignViewModel(Table("id"), SqlServerModelSql.Instance, () => [], _ => { }, () => { });
        ms.HasIndexMethods.ShouldBeFalse();
        ms.MemoryOptimized = true;
        ms.HasIndexMethods.ShouldBeTrue();
        ms.SystemVersioned = true;
        ms.Table.Columns.Count(c => c.GeneratedAlways is not null).ShouldBe(2);
        ms.SystemVersioned = false;
        ms.SystemVersioned = true;
        ms.Table.Columns.Count(c => c.GeneratedAlways is not null).ShouldBe(2, "the period columns are there already");
    }
}

/// <summary>The table designer's tab: applied twice at once, a script the server refuses, applied with nobody listening, and its script saved or not.</summary>
[Collection(MySqlServerUiCollection.Name)]
public class TableDesignDocumentEdgeTests(MySqlServerUi my)
{
    [AvaloniaFact]
    [Feature("DSGN-0114")]
    public async Task A_new_table_on_an_unreachable_server_fails_once_and_its_script_is_saved_where_asked()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Gone", DriverId = "mysql", Host = "127.0.0.1", Port = 1, PasswordSource = Core.Connections.PasswordSource.None });
        var design = new TableDesignDocumentViewModel(h.Services, source, "shop", null);
        design.Script.ShouldNotBeEmpty();
        var first = design.ApplyCommand.ExecuteAsync(null);
        await design.Apply(); // the first one is still working
        await first;
        design.StatusIsError.ShouldBeTrue();

        // Saved: not when no file is chosen; the new table's name names the file.
        await design.SaveScriptCommand.ExecuteAsync(null);
        var file = Path.Combine(h.Root, "new.sql");
        design.AskPath = (_, suggested) =>
        {
            suggested.ShouldBe(design.Designer.Table.Name + ".sql");
            return Task.FromResult<string?>(file);
        };
        await design.SaveScriptCommand.ExecuteAsync(null);
        (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldBe(design.Script);

        // SQL Server alters without online options.
        var ms = h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, PasswordSource = Core.Connections.PasswordSource.None });
        new TableDesignDocumentViewModel(h.Services, ms, "dbo", null).HasOnlineAlter.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("DSGN-0011")]
    public async Task A_table_is_changed_with_nobody_listening_and_a_change_the_server_refuses_is_reported()
    {
        await my.StartAsync(MySqlServerUi.MySqlImage);
        await my.SqlAsync("DROP TABLE IF EXISTS design_edge; CREATE TABLE design_edge (id INT PRIMARY KEY);");
        using var h = new Harness();
        var design = new TableDesignDocumentViewModel(h.Services, my.Add(h), "shop", "design_edge");
        await design.Load();
        design.StatusIsError.ShouldBeFalse(design.Status);

        design.Designer.AddColumn();
        design.Designer.Columns[^1].Name = "note";
        design.Designer.Columns[^1].Type = "TEXT";
        await design.Apply();
        design.StatusIsError.ShouldBeFalse(design.Status);
        (await my.ScalarAsync("SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = 'shop' AND table_name = 'design_edge'")).ShouldBe(2L);

        // Someone listening hears that it was applied.
        var applied = 0;
        design.Applied += (_, _) => applied++;
        design.Designer.AddColumn();
        design.Designer.Columns[^1].Name = "extra";
        design.Designer.Columns[^1].Type = "INT";
        await design.Apply();
        design.StatusIsError.ShouldBeFalse(design.Status);
        applied.ShouldBe(1);

        // A type the server does not know: the error is shown.
        design.Designer.AddColumn();
        design.Designer.Columns[^1].Name = "odd";
        design.Designer.Columns[^1].Type = "NOT_A_TYPE";
        await design.Apply();
        design.StatusIsError.ShouldBeTrue();
        await design.SaveScriptCommand.ExecuteAsync(null); // the table's name is suggested; no file chosen
        await my.SqlAsync("DROP TABLE design_edge;");
    }
}
