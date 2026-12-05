using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>
/// Models on a live server: a database read into a model and created again from its script; tables changed in place
/// and rebuilt with their rows kept.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed partial class ModelSqlTests(SqlServerFixture server)
{
    private const string Copy = "model_copy";
    private const string Work = "model_work";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModelSql Sql => SqlServerModelSql.Instance;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = true,
    };

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline)]
    private static partial Regex Go();

    [GeneratedRegex(@"\s*""id"": ""[0-9a-f]{12}"",?")]
    private static partial Regex Ids();

    /// <summary>A model as JSON without its ids (they are new on every read).</summary>
    private static string Text(DataModel model) => Ids().Replace(JsonSerializer.Serialize(model, Json), string.Empty);

    private async Task RunAsync(string script, string database)
    {
        foreach (var batch in Go().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await server.AdminAsync(batch, database);
        }
    }

    private async Task FreshAsync(string database, params string[] setup)
    {
        await server.AdminAsync(
            $"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE {database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {database}; END; CREATE DATABASE {database}");
        foreach (var statement in setup)
        {
            await server.AdminAsync(statement, database);
        }
    }

    /// <summary>The objects of schema inv a model keeps, read through their definitions.</summary>
    private async Task<DataModel> ReadAsync(string database)
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = database });
        var root = await session.InspectAsync(new InspectionScope { Schemas = ["inv"] }, Ct);
        var objects = root.Descendants()
            .Where(o => o.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Sequence or ObjectKind.Synonym or ObjectKind.Type
                && !o.IsSystem && o.Ancestor(ObjectKind.Schema)?.Name == "inv")
            .ToList();
        var model = (await Sql.ReadObjectsAsync(session, objects, Ct))!;
        model.Options.TargetVersion = SqlServerFixture.Major switch { 14 => "2017", 15 => "2019", 17 => "2025", _ => "2022" };
        return model;
    }

    [Fact]
    [Feature("MODL-0102", "MODL-0092", "MODL-0113")]
    public async Task A_database_read_into_a_model_is_created_again_by_the_models_script()
    {
        await InspectorTests.EnsureSchemaAsync(server);
        var model = await ReadAsync(InspectorTests.Database);
        var inv = model.Schemas.Single();
        inv.Name.ShouldBe("inv");
        inv.Tables.Select(t => t.Name).ShouldNotContain("prices_history");
        inv.Sequences.Select(s => s.Name).ShouldBe(["numbers", "plain"], ignoreOrder: true);
        inv.Synonyms.Single().Name.ShouldBe("buyers");
        model.DataTypes.Select(t => t.Name).ShouldBe(["inv.code", "inv.lines"], ignoreOrder: true);
        var customers = inv.Table("customers")!;
        customers.Comment.ShouldBe("People who buy");
        customers.Column("name")!.Comment.ShouldBe("Shown name");
        customers.Column("id")!.IdentitySeed.ShouldBe("10");
        customers.Column("notes")!.Sparse.ShouldBeTrue();
        customers.Column("doubled")!.Stored.ShouldBeTrue();
        customers.Indexes.Single(i => i.Name == "ix_customers_joined").Included.ShouldBe(["email"]);
        inv.Table("prices")!.SystemVersioned.ShouldBeTrue();
        inv.Table("sessions")!.MemoryOptimized.ShouldBeTrue();
        inv.Table("people")!.Graph.ShouldBe("node");
        inv.Table("parts")!.Partitioning!.Scheme.ShouldBe("inv_ps");
        inv.Table("heap")!.Filegroup.ShouldBe("inv_fg");

        // The copy has the filegroups and the partition scheme the tables are stored on.
        await FreshAsync(Copy,
            $"ALTER DATABASE {Copy} ADD FILEGROUP inv_mem CONTAINS MEMORY_OPTIMIZED_DATA",
            $"ALTER DATABASE {Copy} ADD FILE (NAME = 'copy_mem', FILENAME = '/var/opt/mssql/data/{Copy}_mem') TO FILEGROUP inv_mem",
            $"ALTER DATABASE {Copy} ADD FILEGROUP inv_fg",
            $"ALTER DATABASE {Copy} ADD FILE (NAME = 'copy_fg', FILENAME = '/var/opt/mssql/data/{Copy}_fg.ndf') TO FILEGROUP inv_fg",
            "CREATE PARTITION FUNCTION inv_pf (int) AS RANGE RIGHT FOR VALUES (100, 200)",
            "CREATE PARTITION SCHEME inv_ps AS PARTITION inv_pf TO ([PRIMARY], inv_fg, [PRIMARY])");
        var script = Sql.CreateScript(model, new ForwardOptions());
        await RunAsync(script, Copy);
        var again = await ReadAsync(Copy);
        Text(again).ShouldBe(Text(model));
    }
}
