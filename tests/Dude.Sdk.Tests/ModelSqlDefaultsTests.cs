using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;

namespace Dude.Sdk.Tests;

/// <summary>What an engine's model SQL offers when it keeps the defaults of the contract.</summary>
public class ModelSqlDefaultsTests
{
    /// <summary>An engine that only says what it must.</summary>
    private sealed class Bare(params string[] versions) : IModelSql
    {
        public IReadOnlyList<string> TargetVersions { get; } = versions;

        public IReadOnlyList<string> DataTypes { get; } = ["INT"];

        public IReadOnlyList<string> StorageEngines { get; } = [];

        public string CreateScript(DataModel model, ForwardOptions options) => string.Empty;

        public string AlterScript(string schema, ModelTable? before, ModelTable after, AlterOptions options) => string.Empty;

        public string ViewScript(string schema, ModelView view) => string.Empty;

        public string RoutineScript(string schema, ModelRoutine routine) => string.Empty;

        public string DropScript(string schema, string kind, string name) => string.Empty;

        public string SchemaScript(ModelSchema schema) => string.Empty;

        public DataModel ImportScript(string script, string defaultSchema) => new();

        public string ShowCreateTable(string schema, string table) => string.Empty;
    }

    [Fact]
    [Feature("MODL-0092")]
    public void New_models_target_8_0_where_offered_else_the_newest_version_and_new_objects_start_from_MySQL_shapes()
    {
        IModelSql mysql = new Bare("5.7", "8.0", "8.4");
        IModelSql other = new Bare("1", "2");
        var options = new ModelOptions();
        mysql.ApplyDefaults(options);
        options.TargetVersion.ShouldBe("8.0");
        other.ApplyDefaults(options);
        options.TargetVersion.ShouldBe("2");
        Should.Throw<ArgumentNullException>(() => other.ApplyDefaults(null!));

        (other.EngineName, other.Features, other.NewTriggerBody).ShouldBe(("MySQL / MariaDB", ModelFeatures.None, "BEGIN\n    SET NEW.id = NEW.id;\nEND"));
        other.NewProcedure("p").ShouldBe("CREATE PROCEDURE p()\nBEGIN\nEND");
        other.Importable(new DbObject(ObjectKind.Table, "t")).ShouldBeTrue();
    }
}
