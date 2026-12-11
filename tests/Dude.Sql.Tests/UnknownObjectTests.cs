using Dude.Sdk.Metadata;
using Dude.Sql.Analysis;

namespace Dude.Sql.Tests;

public class UnknownObjectTests
{
    private static DbObject Shop()
    {
        var database = new DbObject(ObjectKind.Database, "shop");
        var dbo = database.Add(new DbObject(ObjectKind.Schema, "dbo"));
        dbo.Add(new DbObject(ObjectKind.Table, "orders"));
        dbo.Add(new DbObject(ObjectKind.View, "recent"));
        database.Add(new DbObject(ObjectKind.Schema, "sales")).Add(new DbObject(ObjectKind.Table, "regions"));
        return database;
    }

    private static List<string> Unknown(string script, DbObject? database = null) =>
        [.. SqlInspections.Inspect(script, TSqlDialects.Any, database ?? Shop()).Where(i => i.Id == SqlInspections.UnknownObject).Select(i => $"{i.Subject}@{i.Start}+{i.Length}")];

    [Fact]
    [Feature("CODE-0184")]
    public void Tables_and_views_the_database_lacks_are_unknown()
    {
        Unknown("SELECT * FROM dbo.orders o JOIN [recent] r ON 1 = 1 JOIN sales.regions g ON 1 = 1").ShouldBeEmpty();
        Unknown("SELECT * FROM dbo.missing").ShouldBe(["dbo.missing@14+11"]);
        Unknown("SELECT * FROM sales.orders").ShouldBe(["sales.orders@14+12"]);
        Unknown("SELECT * FROM nowhere.orders").ShouldBe(["nowhere.orders@14+14"]);
        Unknown("INSERT INTO lost (a) VALUES (1)").ShouldBe(["lost@12+4"]);
        Unknown("SELECT 1;\nSELECT * FROM x JOIN y ON 1 = 1").ShouldBe(["x@24+1", "y@31+1"]);
    }

    [Fact]
    [Feature("CODE-0184")]
    public void What_the_script_makes_and_names_that_are_not_tables_stay_known()
    {
        Unknown("CREATE TABLE dbo.made (id int);\nSELECT * FROM dbo.made").ShouldBeEmpty();
        Unknown("CREATE OR ALTER VIEW v AS SELECT 1 AS a;\nSELECT * FROM v").ShouldBeEmpty();
        Unknown("CREATE SCHEMA hr;\nSELECT * FROM hr.people").ShouldBeEmpty();
        Unknown("SELECT * INTO copy FROM dbo.orders; SELECT * FROM copy").ShouldBeEmpty();
        Unknown("WITH c AS (SELECT 1 AS a) SELECT * FROM c").ShouldBeEmpty();
        Unknown("MERGE INTO dbo.orders AS t USING dbo.orders AS s ON 1 = 1 WHEN MATCHED THEN DELETE;").ShouldBeEmpty();
        Unknown("SELECT * FROM #temp JOIN @t ON 1 = 1").ShouldBeEmpty();
        Unknown("SELECT * FROM sys.objects JOIN INFORMATION_SCHEMA.TABLES ON 1 = 1").ShouldBeEmpty();
        Unknown("SELECT * FROM OPENJSON(@j) JOIN dbo.fn(1) f ON 1 = 1").ShouldBeEmpty();
        Unknown("SELECT * FROM other.dbo.orders").ShouldBeEmpty();
        Unknown("SELECT TRIM(' ' FROM name) FROM dbo.orders").ShouldBeEmpty();
        Unknown("SELECT * FROM (SELECT * FROM gone) AS d").ShouldBe(["gone@29+4"]);
        Unknown("SELECT * FROM (VALUES (1)) AS v (a)").ShouldBeEmpty();
        Unknown("SELECT 1 FROM").ShouldBeEmpty();
        Unknown("SELECT * FROM dbo.").ShouldBeEmpty();
        Unknown("SELECT * FROM dbo.*").ShouldBeEmpty();
        Unknown("CREATE TABLE dbo.").ShouldBeEmpty();
        Unknown("SELECT * FROM x", new DbObject(ObjectKind.Database, "empty")).ShouldBeEmpty();
        Unknown(":setvar a b\nSELECT * FROM dbo.orders").ShouldBeEmpty();
        SqlInspections.Inspect("SELECT * FROM x", TSqlDialects.Any, null).ShouldBeEmpty();
    }
}
