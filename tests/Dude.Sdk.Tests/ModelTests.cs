using System.Reflection;
using Dude.Sdk.Modeling;

namespace Dude.Sdk.Tests;

/// <summary>The engine-neutral data model: plain data that keeps what it is given, and finds its objects by id and name.</summary>
public class ModelTests
{
    /// <summary>A value of a property's type that differs from what a new object holds.</summary>
    private static object? Sample(Type type, object? current) => type switch
    {
        _ when type == typeof(string) => current is "x" ? "y" : "x",
        _ when type == typeof(bool) => !(bool)current!,
        _ when type == typeof(int) || type == typeof(int?) => (int?)current == 7 ? 8 : 7,
        _ when type == typeof(long) || type == typeof(long?) => (long?)current == 7 ? 8L : 7L,
        _ when type == typeof(double) || type == typeof(double?) => (double?)current == 7 ? 8d : 7d,
        _ when type.IsEnum => Enum.GetValues(type).Cast<object>().First(v => !v.Equals(current)),
        _ when Nullable.GetUnderlyingType(type) is { IsEnum: true } e => Enum.GetValues(e).Cast<object>().First(v => !v.Equals(current)),
        _ => Activator.CreateInstance(type),
    };

    public static TheoryData<Type> ModelTypes() =>
    [
        .. typeof(DataModel).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(DataModel).Namespace && t is { IsClass: true, IsAbstract: false, IsPublic: true } && t.GetConstructor(Type.EmptyTypes) is not null),
    ];

    [Theory]
    [MemberData(nameof(ModelTypes))]
    [Feature("MODL-0036")]
    public void Every_property_of_the_model_keeps_what_it_is_given(Type type)
    {
        var item = Activator.CreateInstance(type)!;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetIndexParameters().Length == 0))
        {
            var value = Sample(property.PropertyType, property.GetValue(item));
            property.SetValue(item, value);
            property.GetValue(item).ShouldBe(value, $"{type.Name}.{property.Name}");
        }
    }

    [Fact]
    [Feature("MODL-0036")]
    public void Objects_are_found_by_id_with_their_schema_and_tables_and_columns_by_name_in_any_case()
    {
        var table = new ModelTable { Name = "Orders" };
        var view = new ModelView();
        var routine = new ModelRoutine();
        var group = new ModelRoutineGroup();
        var sequence = new ModelSequence();
        var synonym = new ModelSynonym();
        var schema = new ModelSchema { Name = "shop", Tables = [table], Views = [view], Routines = [routine], RoutineGroups = [group], Sequences = [sequence], Synonyms = [synonym] };
        var other = new ModelSchema { Name = "empty" };
        var type = new ModelDataType();
        var model = new DataModel { Schemas = [other, schema], DataTypes = [type] };

        model.AllTables().ShouldBe([(schema, table)]);
        foreach (var found in new object[] { schema, table, view, routine, group, sequence, synonym, type })
        {
            model.Find((string)found.GetType().GetProperty("Id")!.GetValue(found)!).ShouldBeSameAs(found);
        }

        model.Find("nothing").ShouldBeNull();
        foreach (var id in new[] { table.Id, view.Id, routine.Id, group.Id, sequence.Id, synonym.Id })
        {
            model.SchemaOf(id).ShouldBeSameAs(schema);
        }

        model.SchemaOf(type.Id).ShouldBeNull("data types belong to no schema");
        schema.Table("ORDERS").ShouldBeSameAs(table);
        schema.Table("customers").ShouldBeNull();
        DataModel.NewId().Length.ShouldBe(12);
        DataModel.NewId().ShouldNotBe(DataModel.NewId());
    }

    [Fact]
    [Feature("MODL-0036")]
    public void A_table_knows_its_primary_unique_and_foreign_key_columns()
    {
        var table = new ModelTable
        {
            Columns = [new ModelColumn { Name = "id" }, new ModelColumn { Name = "code" }, new ModelColumn { Name = "customer" }],
            Indexes =
            [
                new ModelIndex { Kind = IndexKind.Index, Columns = [new ModelIndexColumn { Column = "customer" }] },
                new ModelIndex { Kind = IndexKind.Unique, Columns = [new ModelIndexColumn { Column = "code" }, new ModelIndexColumn { Column = "id" }] },
            ],
            ForeignKeys = [new ModelForeignKey { Columns = ["Customer"] }],
        };
        table.Column("CODE").ShouldBeSameAs(table.Columns[1]);
        table.Column("total").ShouldBeNull();
        table.PrimaryKey.ShouldBeNull();
        table.IsPrimary("id").ShouldBeFalse("there is no primary key yet");
        table.IsUnique("code").ShouldBeFalse("only together with id");

        table.Indexes.Add(new ModelIndex { Kind = IndexKind.Primary, Columns = [new ModelIndexColumn { Column = "ID" }] });
        table.Indexes.Add(new ModelIndex { Kind = IndexKind.Unique, Columns = [new ModelIndexColumn { Column = "Code" }] });
        table.PrimaryKey.ShouldBeSameAs(table.Indexes[2]);
        (table.IsPrimary("id"), table.IsPrimary("code")).ShouldBe((true, false));
        (table.IsUnique("code"), table.IsUnique("id"), table.IsUnique("customer")).ShouldBe((true, false, false));
        (table.IsForeignKey("customer"), table.IsForeignKey("id")).ShouldBe((true, false));
    }

    [Fact]
    [Feature("MODL-0036")]
    public void Columns_and_indexes_copy_themselves_and_figures_contain_the_points_inside_them()
    {
        var column = new ModelColumn { Name = "id", OldName = "key" };
        var copy = column.Clone();
        copy.ShouldNotBeSameAs(column);
        (copy.Name, copy.OldName).ShouldBe(("id", "key"));
        var index = new ModelIndex { Name = "ix" };
        index.Clone().ShouldNotBeSameAs(index);
        index.Clone().Name.ShouldBe("ix");

        var figure = new DiagramFigure { X = 10, Y = 20, Width = 100, Height = 50 };
        figure.Contains(10, 20).ShouldBeTrue();
        figure.Contains(110, 70).ShouldBeTrue();
        figure.Contains(9, 30).ShouldBeFalse();
        figure.Contains(111, 30).ShouldBeFalse();
        figure.Contains(50, 19).ShouldBeFalse();
        figure.Contains(50, 71).ShouldBeFalse();
    }
}
