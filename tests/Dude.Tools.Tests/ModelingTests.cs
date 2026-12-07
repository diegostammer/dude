using System.Text;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.Tools.Tests;

/// <summary>The engine-neutral model: files, undo, editing, diagrams and their exports, validation, reports and reverse engineering.</summary>
public sealed class ModelingTests
{
    private static (DataModel Model, ModelSchema Schema, ModelTable Customers, ModelTable Orders) Shop()
    {
        var model = new DataModel { Name = "Shop" };
        var schema = new ModelSchema { Name = "shop" };
        model.Schemas.Add(schema);
        var customers = ModelEditing.AddTable(model, schema, "customers");
        ModelEditing.AddColumn(model, customers).Type = "VARCHAR(80)";
        var orders = ModelEditing.AddTable(model, schema, "orders");
        ModelEditing.Relate(model, RelationshipKind.OneToMany, schema, orders, schema, customers);
        return (model, schema, customers, orders);
    }

    [Fact]
    [Feature("MODL-0036")]
    public void Model_files_round_trip_and_reject_what_is_not_a_model()
    {
        var (model, _, _, _) = Shop();
        model.Diagrams.Add(new ModelDiagram
        {
            Figures = [new DiagramFigure { Kind = FigureKind.Note, Text = "hi" }],
            Markers = [new DiagramMarker { Number = 3, X = 10, Y = 20, Zoom = 1.5 }],
        });
        model.Users.Add(new ModelUser { Name = "app", Privileges = [new ModelPrivilege { Schema = "shop", Privileges = ["SELECT"] }] });
        model.Scripts.Add(new ModelScript { Name = "seed", Text = "SELECT 1;" });
        model.Notes.Add(new ModelNote { Name = "readme", Text = "notes" });
        var folder = Directory.CreateTempSubdirectory("dude-model-");
        try
        {
            var path = Path.Combine(folder.FullName, "shop" + ModelFile.Extension);
            ModelFile.Save(model, path);
            File.ReadAllText(path).ShouldContain("\"kind\": \"note\"");
            File.ReadAllText(path).ShouldNotContain("\"primaryKey\"", Case.Sensitive, "the primary key is stored once, as an index");
            var back = ModelFile.Load(path);
            back.Schemas[0].Tables.Select(t => t.Name).ShouldBe(["customers", "orders"]);
            back.Diagrams[0].Figures[0].Text.ShouldBe("hi");
            back.Scripts[0].Text.ShouldBe("SELECT 1;");
            back.Notes[0].Text.ShouldBe("notes");
            back.Diagrams[0].Markers[0].Zoom.ShouldBe(1.5);
            back.Users[0].Privileges[0].Privileges.ShouldBe(["SELECT"]);
        }
        finally
        {
            folder.Delete(true);
        }

        Should.Throw<InvalidDataException>(() => ModelFile.Deserialize("not json"));
        Should.Throw<InvalidDataException>(() => ModelFile.Deserialize("null"));
        Should.Throw<InvalidDataException>(() => ModelFile.Deserialize("{\"formatVersion\": 2}")).Message.ShouldContain("newer");
        ModelFile.Copy(model).ShouldNotBeSameAs(model);
    }

    [Fact]
    [Feature("MODL-0051")]
    public void Undo_history_keeps_at_most_its_capacity()
    {
        var model = new DataModel { Name = "a" };
        var history = new ModelHistory(0);
        history.Capacity.ShouldBe(1);
        history.Capacity = 2;
        history.Undo(model).ShouldBeNull();
        history.Redo(model).ShouldBeNull();
        foreach (var name in new[] { "b", "c", "d" })
        {
            history.Record("rename " + name, model);
            model = ModelFile.Copy(model);
            model.Name = name;
        }

        history.Count.ShouldBe(2);
        history.UndoLabel.ShouldBe("rename d");
        history.RedoLabel.ShouldBeNull();
        model = history.Undo(model)!;
        model.Name.ShouldBe("c");
        history.RedoLabel.ShouldBe("rename d");
        model = history.Undo(model)!;
        model.Name.ShouldBe("b");
        history.CanUndo.ShouldBeFalse();
        model = history.Redo(model)!;
        model.Name.ShouldBe("c");
        history.CanRedo.ShouldBeTrue();
        history.Record("x", model);
        history.CanRedo.ShouldBeFalse();
        history.Clear();
        history.CanUndo.ShouldBeFalse();
    }

    [Fact]
    [Feature("MODL-0053", "MODL-0040")]
    public void New_objects_and_relationships_follow_the_naming_templates()
    {
        var (model, schema, customers, orders) = Shop();
        customers.Columns.Select(c => (c.Name, c.Type)).ShouldBe([("id", "INT"), ("column", "VARCHAR(80)")]);
        ModelEditing.AddColumn(model, customers).Name.ShouldBe("column2");
        orders.Columns.Last().ShouldSatisfyAllConditions(c => c.Name.ShouldBe("customers_id"), c => c.NotNull.ShouldBeTrue());
        orders.ForeignKeys.Single().ShouldSatisfyAllConditions(k => k.Name.ShouldBe("fk_orders_customers"), k => k.OnDelete.ShouldBe("NO ACTION"), k => k.Identifying.ShouldBeFalse());
        orders.Indexes.Last().ShouldSatisfyAllConditions(i => i.Name.ShouldBe("fk_orders_customers_idx"), i => i.Kind.ShouldBe(IndexKind.Index));
        ModelEditing.AddTable(model, schema).Name.ShouldBe("table1");
        ModelEditing.AddTable(model, schema).Name.ShouldBe("table2");
        ModelEditing.AddView(schema).Name.ShouldBe("view1");
        ModelEditing.AddRoutineGroup(schema).Name.ShouldBe("routines1");
        ModelEditing.AddRoutineGroup(schema).Name.ShouldBe("routines2");

        // Identifying 1:1 to a table without a primary key: the parent gets one; the key joins the child's primary key.
        var parent = new ModelTable { Name = "parent", Columns = [new() { Name = "id" }] };
        schema.Tables.Add(parent);
        var child = new ModelTable { Name = "child" };
        schema.Tables.Add(child);
        ModelEditing.Relate(model, RelationshipKind.OneToOneIdentifying, schema, child, schema, parent);
        parent.PrimaryKey!.Columns.Single().Column.ShouldBe("id");
        child.PrimaryKey!.Columns.Single().Column.ShouldBe("parent_id");
        child.Indexes.Last().Kind.ShouldBe(IndexKind.Unique);
        ModelEditing.Relate(model, RelationshipKind.OneToManyIdentifying, schema, child, schema, parent);
        child.ForeignKeys.Select(k => k.Name).ShouldBe(["fk_child_parent", "fk_child_parent2"]);
        child.Columns.Select(c => c.Name).ShouldBe(["parent_id", "parent_id_2"]);
        var bare = new ModelTable { Name = "bare" };
        schema.Tables.Add(bare);
        ModelEditing.Relate(model, RelationshipKind.OneToOne, schema, bare, schema, new ModelTable { Name = "lonely" });

        // A primary key without columns is replaced; the parent's other indexes stay.
        var keyless = new ModelTable { Name = "keyless" };
        keyless.Indexes.AddRange([new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary }, new ModelIndex { Name = "ix" }]);
        ModelEditing.Relate(model, RelationshipKind.OneToMany, schema, bare, schema, keyless);
        keyless.Indexes.Select(i => (i.Name, i.Columns.Count)).ShouldBe([("PRIMARY", 1), ("ix", 0)]);

        // Many-to-many: an associative table with identifying keys to both sides, in another schema too.
        var other = new ModelSchema { Name = "other" };
        model.Schemas.Add(other);
        var tags = ModelEditing.AddTable(model, other, "tags");
        var link = ModelEditing.Relate(model, RelationshipKind.ManyToMany, schema, orders, other, tags);
        link.Name.ShouldBe("orders_tags");
        link.PrimaryKey!.Columns.Select(c => c.Column).ShouldBe(["orders_id", "tags_id"]);
        link.ForeignKeys[1].ReferencedSchema.ShouldBe("other");
        ModelEditing.Referenced(model, schema, link.ForeignKeys[1])!.Value.Table.ShouldBe(tags);
        ModelEditing.Referenced(model, schema, new ModelForeignKey { ReferencedTable = "nope" }).ShouldBeNull();
        ModelEditing.Referenced(model, schema, new ModelForeignKey { ReferencedSchema = "nope", ReferencedTable = "x" }).ShouldBeNull();
        ModelEditing.Relate(model, RelationshipKind.ManyToMany, schema, orders, other, tags).Name.ShouldBe("orders_tags_2");

        model.Options.ColumnName = "c";
        var t = new ModelTable { Name = "t", Columns = [new() { Name = "c" }] };
        ModelEditing.AddColumn(model, t).Name.ShouldBe("c_2");
        ModelEditing.Expand("{a}-{b}", new Dictionary<string, string> { ["a"] = "x" }).ShouldBe("x-{b}");
    }

    [Fact]
    [Feature("MODL-0040")]
    public void Relationships_over_existing_columns_reference_the_primary_key()
    {
        var (model, schema, customers, _) = Shop();
        var invoices = new ModelTable { Name = "invoices", Columns = [new() { Name = "id", NotNull = true }, new() { Name = "customer", NotNull = true }, new() { Name = "maybe" }] };
        invoices.Indexes.Add(new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "id" }] });
        schema.Tables.Add(invoices);
        var key = ModelEditing.RelateExisting(model, schema, invoices, ["customer"], schema, customers)!;
        key.ShouldSatisfyAllConditions(k => k.ReferencedColumns.ShouldBe(["id"]), k => k.Mandatory.ShouldBeTrue(), k => k.Identifying.ShouldBeFalse(), k => k.ReferencedSchema.ShouldBeNull());
        var other = new ModelSchema { Name = "x" };
        model.Schemas.Add(other);
        ModelEditing.RelateExisting(model, other, invoices, ["maybe"], schema, customers)!.ShouldSatisfyAllConditions(k => k.Mandatory.ShouldBeFalse(), k => k.ReferencedSchema.ShouldBe("shop"));
        ModelEditing.RelateExisting(model, schema, invoices, ["id"], schema, invoices)!.Identifying.ShouldBeTrue();
        ModelEditing.RelateExisting(model, schema, invoices, ["missing"], schema, customers).ShouldBeNull();
        ModelEditing.RelateExisting(model, schema, invoices, ["id", "customer"], schema, customers).ShouldBeNull();
        ModelEditing.RelateExisting(model, schema, invoices, ["id"], schema, new ModelTable()).ShouldBeNull();
    }

    [Fact]
    [Feature("MODL-0039", "MODL-0038")]
    public void Deleting_takes_objects_off_every_diagram_and_drops_references()
    {
        var (model, schema, customers, orders) = Shop();
        var view = ModelEditing.AddView(schema);
        var group = ModelEditing.AddRoutineGroup(schema);
        var routine = new ModelRoutine { Name = "r", Definition = "CREATE PROCEDURE r() SELECT 1" };
        schema.Routines.Add(routine);
        group.Routines.Add("r");
        var type = new ModelDataType { Name = "money" };
        model.DataTypes.Add(type);
        var first = new ModelDiagram { Figures = [new() { ObjectId = customers.Id }, new() { ObjectId = orders.Id }, new() { ObjectId = customers.Id, ModelFile = "other.dudemodel" }] };
        var second = new ModelDiagram { Figures = [new() { ObjectId = customers.Id }, new() { Kind = FigureKind.Note }] };
        model.Diagrams.AddRange([first, second]);
        ModelEditing.RenameTable(model, schema, customers, "clients");
        orders.ForeignKeys.Single().ReferencedTable.ShouldBe("clients");
        ModelEditing.Delete(model, customers.Id).ShouldBeTrue();
        orders.ForeignKeys.ShouldBeEmpty();
        first.Figures.Count.ShouldBe(2); // the other model's figure stays
        second.Figures.Single().Kind.ShouldBe(FigureKind.Note);
        ModelEditing.Delete(model, routine.Id).ShouldBeTrue();
        group.Routines.ShouldBeEmpty();
        ModelEditing.Delete(model, view.Id).ShouldBeTrue();
        ModelEditing.Delete(model, type.Id).ShouldBeTrue();
        var sequence = new ModelSequence { Name = "order_no" };
        var synonym = new ModelSynonym { Name = "purchases" };
        schema.Sequences.Add(sequence);
        schema.Synonyms.Add(synonym);
        ModelEditing.Delete(model, sequence.Id).ShouldBeTrue();
        ModelEditing.Delete(model, synonym.Id).ShouldBeTrue();
        (schema.Sequences.Count, schema.Synonyms.Count).ShouldBe((0, 0));
        ModelEditing.Delete(model, "nothing").ShouldBeFalse();
        ModelEditing.Delete(model, schema.Id).ShouldBeTrue();
        model.Schemas.ShouldBeEmpty();
        first.Figures.ShouldHaveSingleItem();

        var layer = new DiagramFigure { Kind = FigureKind.Layer };
        var onLayer = new DiagramFigure { Kind = FigureKind.Note, Layer = layer.Id };
        var diagram = new ModelDiagram { Figures = [layer, onLayer] };
        ModelEditing.RemoveFigure(diagram, layer);
        onLayer.Layer.ShouldBeNull();
    }

    [Fact]
    [Feature("DSGN-0074", "DSGN-0075")]
    public void Table_templates_become_tables()
    {
        var table = ModelEditing.FromTemplate("audit", "id BIGINT PK AI UN\ncode char(3) NN UQ ZF B\nnote\ncreated TIMESTAMP NN DEFAULT CURRENT_TIMESTAMP\nextra INT PK");
        table.Columns.Select(c => (c.Name, c.Type)).ShouldBe([("id", "BIGINT"), ("code", "CHAR(3)"), ("note", "INT"), ("created", "TIMESTAMP"), ("extra", "INT")]);
        table.Columns[0].ShouldSatisfyAllConditions(c => c.AutoIncrement.ShouldBeTrue(), c => c.Unsigned.ShouldBeTrue(), c => c.NotNull.ShouldBeTrue());
        table.Columns[1].ShouldSatisfyAllConditions(c => c.NotNull.ShouldBeTrue(), c => c.ZeroFill.ShouldBeTrue(), c => c.Binary.ShouldBeTrue());
        table.Columns[3].Default.ShouldBe("CURRENT_TIMESTAMP");
        table.PrimaryKey!.Columns.Select(c => c.Column).ShouldBe(["id", "extra"]);
        table.IsUnique("code").ShouldBeTrue();
    }

    [Fact]
    [Feature("MODL-0055", "MODL-0056", "MODL-0041", "MODL-0062")]
    public void The_scene_shows_display_options_relationship_ends_highlights_and_crossings()
    {
        var (model, schema, customers, orders) = Shop();
        customers.Columns.Add(new ModelColumn { Name = "kind", Type = "ENUM('private','business','government')", Unsigned = true, AutoIncrement = true, Generated = "1" });
        customers.Indexes.Add(new ModelIndex { Name = "kind_UNIQUE", Kind = IndexKind.Unique, Columns = [new() { Column = "kind" }] });
        model.Options.ShowColumnFlags = true;
        model.Options.ShowSchemaNames = true;
        model.Options.ShowCaptions = true;
        model.Options.MaxColumns = 2;
        var view = ModelEditing.AddView(schema);
        view.Definition = "SELECT id, name, very_long_column_name_one, another_one FROM customers";
        var group = ModelEditing.AddRoutineGroup(schema);
        group.Routines.Add("touch");
        var type = new ModelDataType { Name = "address", Kind = DataTypeKind.Structured, Fields = [new() { Name = "street", Type = "TEXT" }] };
        var list = new ModelDataType { Name = "tags", Kind = DataTypeKind.Collection, BaseType = "TEXT" };
        var flag = new ModelDataType { Name = "flag", Kind = DataTypeKind.Logical, BaseType = "TINYINT(1)" };
        model.DataTypes.AddRange([type, list, flag]);
        var c = new DiagramFigure { Kind = FigureKind.Table, ObjectId = customers.Id, X = 40, Y = 40 };
        var o = new DiagramFigure { Kind = FigureKind.Table, ObjectId = orders.Id, X = 400, Y = 300, Color = "#112233" };
        var diagram = new ModelDiagram
        {
            Width = 900,
            Height = 700,
            Figures =
            [
                new() { Kind = FigureKind.Layer, X = 0, Y = 0, Width = 800, Height = 600, Text = "Sales" },
                c, o,
                new() { Kind = FigureKind.View, ObjectId = view.Id, X = 40, Y = 400 },
                new() { Kind = FigureKind.RoutineGroup, ObjectId = group.Id, X = 600, Y = 40 },
                new() { Kind = FigureKind.DataType, ObjectId = type.Id, X = 600, Y = 200 },
                new() { Kind = FigureKind.DataType, ObjectId = list.Id, X = 600, Y = 260 },
                new() { Kind = FigureKind.DataType, ObjectId = flag.Id, X = 600, Y = 320 },
                new() { Kind = FigureKind.Table, ObjectId = "gone", X = 600, Y = 400 },
                new() { Kind = FigureKind.Table, ObjectId = customers.Id, ModelFile = "other.dudemodel", X = 700, Y = 400 },
                new() { Kind = FigureKind.Note, Text = "line 1\nline 2", X = 300, Y = 40 },
                new() { Kind = FigureKind.Label, Text = "Label", X = 300, Y = 120, FontSize = 18, FontFamily = "Serif" },
                new() { Kind = FigureKind.Shape, Shape = "ellipse", X = 300, Y = 160 },
                new() { Kind = FigureKind.Shape, Shape = "rounded", Text = "Box", X = 300, Y = 220 },
                new() { Kind = FigureKind.Shape, X = 300, Y = 280 },
                new() { Kind = FigureKind.Image, ImageData = "iVBOR", X = 300, Y = 340 },
                new() { Kind = FigureKind.Image, X = 300, Y = 380 },
            ],
        };
        model.Diagrams.Add(diagram);
        DiagramScene.Fit(model, diagram, file => file == "other.dudemodel" ? model : null);
        c.Height.ShouldBe(24 + (3 * 16) + 6); // two columns and "… +n"
        var rows = DiagramScene.Rows(model, customers);
        rows[0].ShouldBe(('k', "id INT PK NN AI", "id"));
        rows[^1].Text.ShouldBe("… +1");
        model.Options.MaxColumns = 0;
        DiagramScene.Rows(model, customers)[^1].Text.ShouldBe("kind ENUM('private','business'…) UQ UN AI G");
        DiagramScene.Rows(model, orders)[^1].Marker.ShouldBe('f');
        model.Options.ShowColumnTypes = false;
        DiagramScene.Rows(model, customers)[1].ShouldBe(('o', "column", "column"));
        DiagramScene.CutEnum("SET('a')", 20).ShouldBe("SET('a')");
        DiagramScene.CutEnum("ENUM('a','b')", 0).ShouldBe("ENUM('a','b')");
        DiagramScene.CutEnum("INT", 3).ShouldBe("INT");
        DiagramScene.Content(model, diagram.Figures[8]).Missing.ShouldBeTrue();
        DiagramScene.Content(model, diagram.Figures[9], _ => model).Title.ShouldBe("shop.customers");
        DiagramScene.Content(model, diagram.Figures[9], _ => null).Missing.ShouldBeTrue();
        DiagramScene.Content(model, diagram.Figures[5]).Rows.Single().Text.ShouldBe("street TEXT");
        DiagramScene.Content(model, diagram.Figures[6]).Rows.Single().Text.ShouldBe("[] TEXT");
        DiagramScene.Content(model, diagram.Figures[7]).Rows.Single().Text.ShouldBe("→ TINYINT(1)");
        DiagramScene.Content(model, diagram.Figures[3]).Rows.Single().Text.ShouldEndWith("…");

        var lines = DiagramScene.Lines(model, diagram);
        var line = lines.ShouldHaveSingleItem();
        (line.From, line.To).ShouldBe((o, c));
        var plain = DiagramScene.Build(model, diagram, new SceneState { Models = _ => model });
        plain.OfType<SceneLine>().ShouldContain(l => l.Dashed && l.Stroke == "#6E7781");
        plain.OfType<SceneText>().ShouldContain(t => t.Text == "fk_orders_customers");
        plain.OfType<SceneText>().ShouldContain(t => t.Text == "shop.customers ↗");
        plain.OfType<SceneEllipse>().ShouldHaveSingleItem();
        plain.OfType<SceneImage>().ShouldHaveSingleItem();
        var hover = DiagramScene.Build(model, diagram, new SceneState { HoverFigure = o.Id, Selected = new HashSet<string> { c.Id }, Grid = true });
        hover.OfType<SceneLine>().ShouldContain(l => l.Stroke == DiagramScene.Outgoing && l.Width == 2);
        hover.OfType<SceneRect>().ShouldContain(r => r.Fill == "#FBE3D6");
        hover.OfType<SceneRect>().ShouldContain(r => r.Dashed && r.Stroke == DiagramScene.Accent);
        DiagramScene.Build(model, diagram, new SceneState { HoverFigure = c.Id }).OfType<SceneLine>().ShouldContain(l => l.Stroke == DiagramScene.Incoming);
        DiagramScene.Build(model, diagram, new SceneState { HoverLine = (orders.Id, "fk_orders_customers") }).OfType<SceneRect>().ShouldContain(r => r.Fill == "#FBE3D6");
        DiagramScene.Build(model, diagram, new SceneState { HoverFigure = "elsewhere", Grid = true }).Count.ShouldBeGreaterThan(plain.Count);
        orders.ForeignKeys[0].OneToOne = true;
        orders.ForeignKeys[0].Mandatory = false;
        orders.ForeignKeys[0].Identifying = true;
        DiagramScene.Build(model, diagram).OfType<SceneEllipse>().Count().ShouldBe(2); // the optional end
        DiagramScene.LineAt(lines, line.Points[1].X, (line.Points[1].Y + line.Points[2].Y) / 2).ShouldBe(line);
        DiagramScene.LineAt(lines, 5, 5).ShouldBeNull();
    }

    [Fact]
    [Feature("MODL-0056")]
    public void Lines_route_between_sides_and_hop_where_they_cross()
    {
        var a = new DiagramFigure { X = 0, Y = 0, Width = 100, Height = 100 };
        var right = new DiagramFigure { X = 300, Y = 200, Width = 100, Height = 100 };
        var below = new DiagramFigure { X = 20, Y = 300, Width = 100, Height = 100 };
        DiagramScene.Route(a, right).ShouldBe([new(100, 50), new(200, 50), new(200, 250), new(300, 250)]);
        DiagramScene.Route(right, a).ShouldBe([new(300, 250), new(200, 250), new(200, 50), new(100, 50)]);
        DiagramScene.Route(a, below).ShouldBe([new(50, 100), new(50, 200), new(70, 200), new(70, 300)]);
        DiagramScene.Route(below, a).ShouldBe([new(70, 300), new(70, 200), new(50, 200), new(50, 100)]);
        DiagramScene.Route(a, a).Count.ShouldBe(4);

        var model = new DataModel();
        var schema = new ModelSchema { Name = "s" };
        model.Schemas.Add(schema);
        var t1 = ModelEditing.AddTable(model, schema, "t1");
        var t2 = ModelEditing.AddTable(model, schema, "t2");
        var t3 = ModelEditing.AddTable(model, schema, "t3");
        var t4 = ModelEditing.AddTable(model, schema, "t4");
        ModelEditing.Relate(model, RelationshipKind.OneToMany, schema, t2, schema, t1); // vertical middle segment at x = 300
        ModelEditing.Relate(model, RelationshipKind.OneToMany, schema, t4, schema, t3); // horizontal segment at y = 150
        ModelEditing.Relate(model, RelationshipKind.OneToMany, schema, t1, schema, t1); // a loop
        var diagram = new ModelDiagram
        {
            Figures =
            [
                new() { Kind = FigureKind.Table, ObjectId = t1.Id, X = 100, Y = 0, Width = 100, Height = 100 },
                new() { Kind = FigureKind.Table, ObjectId = t2.Id, X = 400, Y = 300, Width = 100, Height = 100 },
                new() { Kind = FigureKind.Table, ObjectId = t3.Id, X = 200, Y = 100, Width = 50, Height = 100 },
                new() { Kind = FigureKind.Table, ObjectId = t4.Id, X = 450, Y = 100, Width = 50, Height = 100 },
                new() { Kind = FigureKind.Table, ObjectId = "missing" },
                new() { Kind = FigureKind.Table, ObjectId = "x", ModelFile = "f" },
            ],
        };
        model.Diagrams.Add(diagram);
        var lines = DiagramScene.Lines(model, diagram);
        lines.Count.ShouldBe(3);
        var crossings = DiagramScene.Crossings(lines);
        crossings.ShouldContain(x => x.At.Y == 150);
        DiagramScene.Build(model, diagram).OfType<SceneLine>().ShouldContain(l => l.Points.Count > 4 && l.Points.Any(p => p.Y == 145));
        model.Options.ShowLineCrossings = false;
        DiagramScene.Build(model, diagram).OfType<SceneLine>().ShouldNotContain(l => l.Points.Any(p => p.Y == 145));
        new DataModel().Find("none").ShouldBeNull();
    }

    [Fact]
    [Feature("MODL-0023", "MODL-0043", "MODL-0044")]
    public void Layout_tools_move_snap_layer_group_order_and_arrange()
    {
        DiagramScene.Snap(14, 10).ShouldBe(10);
        DiagramScene.Snap(14, 0).ShouldBe(14);
        var layer = new DiagramFigure { Kind = FigureKind.Layer, X = 0, Y = 0, Width = 400, Height = 400 };
        var on = new DiagramFigure { Kind = FigureKind.Note, X = 50, Y = 50, Width = 40, Height = 40, Layer = layer.Id };
        var grouped = new DiagramFigure { Kind = FigureKind.Shape, X = 500, Y = 500, Group = "g" };
        var partner = new DiagramFigure { Kind = FigureKind.Shape, X = 600, Y = 500, Group = "g" };
        var locked = new DiagramFigure { Kind = FigureKind.Label, X = 10, Y = 10, Width = 20, Height = 20, Locked = true, Layer = layer.Id };
        var diagram = new ModelDiagram { Figures = [layer, on, grouped, partner, locked] };
        DiagramScene.Move(diagram, layer, 23, 17, 10);
        (layer.X, layer.Y, on.X, on.Y).ShouldBe((20, 20, 70, 70));
        (locked.X, locked.Y).ShouldBe((10, 10));
        DiagramScene.Move(diagram, locked, 100, 100);
        locked.X.ShouldBe(10);
        DiagramScene.Move(diagram, grouped, -30, 0);
        partner.X.ShouldBe(570);
        DiagramScene.Move(diagram, on, 1000, 1000);
        on.Layer.ShouldBeNull();
        DiagramScene.Move(diagram, on, -1000, -1000);
        (on.X, on.Y).ShouldBe((70, 70));
        on.Layer.ShouldBe(layer.Id);
        DiagramScene.Move(diagram, partner, -2000, -2000);
        (partner.X, partner.Y, grouped.X).ShouldBe((0, 0, 0));
        DiagramScene.Move(diagram, partner, 1000, 1000);
        DiagramScene.FigureAt(diagram, 80, 80).ShouldBe(on);
        DiagramScene.FigureAt(diagram, 200, 200).ShouldBe(layer);
        DiagramScene.FigureAt(diagram, 2000, 2000).ShouldBeNull();
        DiagramScene.BringToFront(diagram, layer);
        diagram.Figures[^1].ShouldBe(layer);
        DiagramScene.SendToBack(diagram, layer);
        diagram.Figures[0].ShouldBe(layer);
        DiagramScene.BringToFront(diagram, new DiagramFigure());
        DiagramScene.SendToBack(diagram, new DiagramFigure());
        DiagramScene.Bounds(diagram, 0).ShouldBe((10, 10, 1170, 1110));
        DiagramScene.Bounds(new ModelDiagram { Width = 10, Height = 20 }).ShouldBe((0, 0, 10, 20));

        var (model, schema, customers, orders) = Shop();
        var items = ModelEditing.AddTable(model, schema, "items");
        ModelEditing.Relate(model, RelationshipKind.OneToMany, schema, items, schema, orders);
        var arranged = new ModelDiagram
        {
            Figures =
            [
                new() { Kind = FigureKind.Table, ObjectId = items.Id }, new() { Kind = FigureKind.Table, ObjectId = orders.Id },
                new() { Kind = FigureKind.Table, ObjectId = customers.Id }, new() { Kind = FigureKind.Note, X = 7 },
            ],
        };
        model.Diagrams.Add(arranged);
        DiagramScene.AutoArrange(model, arranged);
        var xs = arranged.Figures.Take(3).Select(f => f.X).ToList();
        xs[2].ShouldBeLessThan(xs[1]);
        xs[1].ShouldBeLessThan(xs[0]);
        arranged.Figures[3].X.ShouldBe(7);
    }

    [Fact]
    [Feature("MODL-0010", "MODL-0058")]
    public void Diagrams_export_as_svg_pdf_and_postscript()
    {
        IReadOnlyList<ScenePrimitive> scene =
        [
            new SceneRect(0, 0, 50, 20, "#FFFFFF", "#000000", 4, Dashed: true),
            new SceneRect(0, 0, 50, 20, null, null),
            new SceneEllipse(10, 10, 20, 10, "#FF0000", "#00FF00"),
            new SceneLine([new(0, 0), new(10, 10)], "#0000FF", 2, true),
            new SceneText(1, 2, "a < (b) \\ ü", 11, "#112233", true, "Inter & co"),
            new SceneText(1, 2, "plain", 11, "#FF112233"),
            new SceneImage(0, 0, 5, 5, "AAAA"),
        ];
        var svg = DiagramExport.Svg(scene, (0, 0, 100, 50));
        svg.ShouldStartWith("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"50\"");
        svg.ShouldContain("stroke-dasharray=\"4 3\"");
        svg.ShouldContain("<ellipse cx=\"20\" cy=\"15\"");
        svg.ShouldContain("font-family=\"Inter &amp; co\"");
        svg.ShouldContain(">a &lt; (b) \\ ü</text>");
        svg.ShouldContain("href=\"data:image/png;base64,AAAA\"");
        var ps = DiagramExport.PostScript(scene, (0, 0, 100, 50), "Shop (1)");
        ps.ShouldStartWith("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 100 50\n%%Title: Shop \\(1\\)");
        ps.ShouldContain("(a < \\(b\\) \\\\ ?) show");
        ps.ShouldContain("[4 3] 0 setdash");
        ps.ShouldContain("ellipsepath");
        ps.ShouldEndWith("showpage\n%%EOF\n");
        var pdf = Encoding.ASCII.GetString(DiagramExport.Pdf(scene, (0, 0, 100, 50), "Shop"));
        pdf.ShouldStartWith("%PDF-1.4");
        pdf.ShouldContain("/MediaBox [0 0 100 50]");
        pdf.ShouldContain("/F2 11 Tf");
        pdf.ShouldContain(" c h");
        pdf.ShouldContain("xref\n0 8\n");
        pdf.ShouldEndWith("%%EOF\n");
    }

    [Fact]
    [Feature("MODL-0066")]
    public void Validation_finds_problems_in_every_category()
    {
        var (model, schema, customers, orders) = Shop();
        ModelValidation.Validate(model, ["INT", "VARCHAR(45)"]).ShouldBeEmpty();
        model.Schemas.Add(new ModelSchema { Name = "SHOP" });
        schema.Tables.Add(new ModelTable { Name = " empty" });
        schema.Views.Add(new ModelView { Name = "Orders", Definition = "DELETE FROM x" });
        schema.Views.Add(new ModelView { Name = "blank", Definition = " " });
        schema.Routines.AddRange([new ModelRoutine { Name = "r", Definition = "SELECT 1" }, new ModelRoutine { Name = "R", Definition = "CREATE PROCEDURE R() SELECT 1" }]);
        schema.RoutineGroups.AddRange([new ModelRoutineGroup { Name = "g" }, new ModelRoutineGroup { Name = "h", Routines = ["missing"] }]);
        customers.Indexes.Clear();
        customers.Columns.Add(new ModelColumn { Name = "COLUMN", Type = "WHATEVER", AutoIncrement = true, Default = "1", NotNull = true });
        customers.Columns.Add(new ModelColumn { Name = "n", Type = "INT", NotNull = true, Default = "NULL" });
        orders.Indexes.Add(new ModelIndex { Name = "dup" });
        orders.Indexes.Add(new ModelIndex { Name = "DUP", Columns = [new() { Column = "ghost" }, new() { Column = "(expr)" }] });
        orders.Indexes.Add(new ModelIndex { Name = "short", Columns = [new() { Column = "id" }] });
        orders.Indexes.Add(new ModelIndex { Name = "same", Columns = [new() { Column = "customers_id" }] });
        orders.Columns.Single(c => c.Name == "customers_id").Unsigned = true;
        orders.ForeignKeys.Add(new ModelForeignKey { Name = "nowhere", Columns = ["x"], ReferencedTable = "nothing" });
        orders.ForeignKeys.Add(new ModelForeignKey { Name = "count", Columns = ["id"], ReferencedTable = "customers", ReferencedColumns = [] });
        orders.ForeignKeys.Add(new ModelForeignKey { Name = "col", Columns = ["id"], ReferencedTable = "customers", ReferencedColumns = ["gone"], OnDelete = "SET NULL" });
        model.Users.AddRange([new ModelUser { Name = "u", Roles = ["nope", "real"] }, new ModelUser { Name = "u" }, new ModelUser { Name = "real", IsRole = true }]);
        var codes = ModelValidation.Validate(model, ["INT", "VARCHAR"]).Select(i => (i.Category, i.Code)).ToList();
        codes.ShouldBe(
        [
            (IssueCategory.Duplicates, "DuplicateSchema"),
            (IssueCategory.Duplicates, "DuplicateTable"),
            (IssueCategory.Duplicates, "DuplicateRoutine"),
            (IssueCategory.Integrity, "NoPrimaryKey"),
            (IssueCategory.Duplicates, "DuplicateColumn"),
            (IssueCategory.Syntax, "UnknownType"),
            (IssueCategory.Logic, "AutoIncrementNotKey"),
            (IssueCategory.Logic, "AutoIncrementDefault"),
            (IssueCategory.Logic, "AutoIncrementNotKey"),
            (IssueCategory.Logic, "NotNullDefaultNull"),
            (IssueCategory.Duplicates, "DuplicateIndex"),
            (IssueCategory.EmptyContent, "EmptyIndex"),
            (IssueCategory.Consistency, "IndexColumnMissing"),
            (IssueCategory.Efficiency, "RedundantIndex"),
            (IssueCategory.Efficiency, "RedundantIndex"),
            (IssueCategory.Consistency, "ForeignKeyTypeMismatch"),
            (IssueCategory.Consistency, "ForeignKeyColumnMissing"),
            (IssueCategory.Integrity, "MissingReference"),
            (IssueCategory.Consistency, "ForeignKeyColumnCount"),
            (IssueCategory.Integrity, "MissingReference"),
            (IssueCategory.Logic, "SetNullOnNotNull"),
            (IssueCategory.Syntax, "InvalidName"),
            (IssueCategory.EmptyContent, "EmptyTable"),
            (IssueCategory.Syntax, "ViewNotQuery"),
            (IssueCategory.EmptyContent, "EmptyView"),
            (IssueCategory.Syntax, "RoutineNotCreate"),
            (IssueCategory.EmptyContent, "EmptyRoutineGroup"),
            (IssueCategory.Consistency, "MissingRoutine"),
            (IssueCategory.EmptyContent, "EmptySchema"),
            (IssueCategory.Duplicates, "DuplicateUser"),
            (IssueCategory.Consistency, "MissingRole"),
        ],
        ignoreOrder: true);
        var foreignKey = new ModelTable { Name = "f", Columns = [new() { Name = "a", Type = "INT" }], ForeignKeys = [new() { Name = "k", Columns = ["a"], ReferencedTable = "f", ReferencedColumns = ["a"] }] };
        var lone = new DataModel { Schemas = [new() { Name = "x", Tables = [foreignKey] }] };
        ModelValidation.Validate(lone, ["INT"]).Select(i => i.Code).ShouldBe(["NoPrimaryKey", "ForeignKeyNotIndexed"]);

        // A full-text index does not make an index on its columns redundant; an index shorter than a key does not cover it.
        var wide = new ModelTable
        {
            Name = "w",
            Columns = [new() { Name = "a", Type = "INT" }, new() { Name = "b", Type = "INT" }, new() { Name = "c", Type = "INT" }],
            Indexes =
            [
                new() { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "c" }] },
                new() { Name = "ix", Columns = [new() { Column = "a" }] },
                new() { Name = "ft", Kind = IndexKind.FullText, Columns = [new() { Column = "a" }] },
            ],
            ForeignKeys = [new() { Name = "k", Columns = ["a", "b"], ReferencedTable = "w", ReferencedColumns = ["c", "c"] }],
        };
        ModelValidation.Validate(new DataModel { Schemas = [new() { Name = "x", Tables = [wide] }] }, ["INT"]).Select(i => i.Code).ShouldBe(["ForeignKeyNotIndexed"]);
    }

    [Fact]
    [Feature("MODL-0067", "MODL-0068")]
    public void Reports_fill_templates_with_the_model()
    {
        var (model, schema, customers, _) = Shop();
        customers.Comment = "People & firms";
        customers.Columns[1].Comment = "<name>";
        customers.Columns.Add(new ModelColumn { Name = "code", Type = "INT", Unsigned = true });
        customers.Indexes.Add(new ModelIndex { Name = "uq_code", Kind = IndexKind.Unique, Columns = [new ModelIndexColumn { Column = "code", Descending = true }] });
        customers.Columns.Add(new ModelColumn { Name = "parent", Type = "INT" });
        customers.ForeignKeys.Add(new ModelForeignKey { Name = "fk_self", Columns = ["parent"], ReferencedSchema = "shop", ReferencedTable = "customers", ReferencedColumns = ["id"] });
        customers.Triggers.Add(new ModelTrigger { Name = "t", Body = "SET NEW.x = 1" });
        schema.Views.Add(new ModelView { Name = "v", Definition = "SELECT 1" });
        schema.Routines.Add(new ModelRoutine { Name = "r", Definition = "CREATE PROCEDURE r() SELECT 1" });
        var labels = new Dictionary<string, string> { ["L_COLUMN"] = "Column", ["L_INDEX"] = "Index", ["L_VIEW"] = "View" };
        var html = ModelReport.Render(model, ModelReport.Html, new ReportOptions { Labels = labels });
        html.ShouldContain("<h1>Shop</h1>");
        html.ShouldContain("<p>People &amp; firms</p>");
        html.ShouldContain("<th>Column</th>");
        html.ShouldContain("<td>&lt;name&gt;</td>");
        html.ShouldContain("<td>PK AI</td>");
        html.ShouldContain("fk_orders_customers: (customers_id) → customers (id)");
        html.ShouldContain("fk_self: (parent) → shop.customers (id)");
        html.ShouldContain("<td>INT UNSIGNED</td><td>YES</td><td></td><td>UQ </td>");
        html.ShouldContain("code DESC");
        html.ShouldContain("<h3>View v</h3>");
        html.ShouldContain("procedure r");
        var text = ModelReport.Render(model, ModelReport.Text, new ReportOptions { Columns = false, Indexes = false, ForeignKeys = false, Triggers = false, Views = false, Routines = false });
        text.ShouldContain("== shop ==");
        text.ShouldNotContain("customers_id");
        text.ShouldNotContain("procedure");
        ModelReport.Render(model, "{{! hidden }}{{#SCHEMAS}}{{^VIEWS}}no views{{/VIEWS}}{{#TABLES}}[{{TABLE_NAME:j}}]{{/TABLES}}{{/SCHEMAS}}{{MISSING}}{{#MODEL_NAME}}!{{/MODEL_NAME}}",
            new ReportOptions { Views = false }).ShouldBe("no views[\"customers\"][\"orders\"]!");
        ModelReport.Expand("{{#A}}{{#A}}x{{/A}}{{/A}}", [new() { ["A"] = "1" }]).ShouldBe("x");
        ModelReport.Expand("a {{unclosed", [new()]).ShouldBe("a {{unclosed");
        ModelReport.Expand("{{#A}}never closed", [new() { ["A"] = "1" }]).ShouldBe("never closed");
        ModelReport.Expand("{{#A}}{{x", [new() { ["A"] = "1" }]).ShouldBe("{{x");
        ModelReport.Expand("{{#E}}x{{/E}}{{^E}}empty{{/E}}", [new() { ["E"] = new List<Dictionary<string, object?>>() }]).ShouldBe("empty");
        ModelReport.Data(model, new ReportOptions())["TABLE_COUNT"].ShouldBe("2");
    }

    [Fact]
    [Feature("MODL-0060", "MODL-0069")]
    public void Reverse_engineering_imports_metadata_with_conflict_rules()
    {
        var catalog = new DbObject(ObjectKind.Database, "def");
        var shop = catalog.Add(new DbObject(ObjectKind.Schema, "shop"));
        shop.Properties["collation"] = "utf8mb4_bin";
        catalog.Add(new DbObject(ObjectKind.Schema, "mysql") { IsSystem = true }).Add(new DbObject(ObjectKind.Table, "user"));
        var table = shop.Add(new DbObject(ObjectKind.Table, "orders") { Comment = "Orders" });
        table.Properties["engine"] = "InnoDB";
        table.Properties["row_format"] = "dynamic";
        table.Properties["collation"] = "utf8mb4_bin";
        table.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int unsigned", false, 1) { IsIdentity = true } });
        var amount = table.Add(new DbObject(ObjectKind.Column, "amount") { Column = new ColumnDetails("decimal(10,2) zerofill", true, 2) { Default = "0", Collation = "utf8mb4_bin" }, Comment = "money" });
        amount.Properties["on_update"] = "current_timestamp";
        var doubled = table.Add(new DbObject(ObjectKind.Column, "doubled") { Column = new ColumnDetails("int", true, 3) { GeneratedExpression = "amount * 2", Default = "x", Collation = "latin1_bin" } });
        doubled.Properties["generated"] = "stored";
        doubled.Properties["unsigned"] = "true";
        table.Add(new DbObject(ObjectKind.Column, "customer_id") { Column = new ColumnDetails("int", false, 4) });
        table.Add(new DbObject(ObjectKind.Column, "bare") { Column = new ColumnDetails("text", true, 5) });
        table.Add(new DbObject(ObjectKind.PrimaryKey, "PRIMARY") { Key = new KeyDetails(["id"]) });
        table.Add(new DbObject(ObjectKind.UniqueKey, "uq") { Key = new KeyDetails(["customer_id"]) });
        table.Add(new DbObject(ObjectKind.Index, "uq") { Index = new IndexDetails(["`customer_id`"], true) });
        table.Add(new DbObject(ObjectKind.Index, "PRIMARY") { Index = new IndexDetails(["`id`"], true) { IsPrimary = true } });
        var hidden = table.Add(new DbObject(ObjectKind.Index, "parts") { Index = new IndexDetails(["`bare`(10) DESC", "amount ASC", "(lower(bare)) DESC", "x(y)"], false) { Method = "hash" }, Comment = "c" });
        hidden.Properties["visible"] = "false";
        table.Add(new DbObject(ObjectKind.Index, "ft") { Index = new IndexDetails(["bare"], false) { Method = "fulltext" } });
        table.Add(new DbObject(ObjectKind.Index, "sp") { Index = new IndexDetails(["bare"], false) { Method = "spatial" } });
        table.Add(new DbObject(ObjectKind.UniqueKey, "only_key") { Key = new KeyDetails(["bare"]) });
        table.Add(new DbObject(ObjectKind.ForeignKey, "fk") { Key = new KeyDetails(["customer_id"]) { ReferencedSchema = "shop", ReferencedTable = "customers", ReferencedColumns = ["id"], OnDelete = "CASCADE" } });
        table.Add(new DbObject(ObjectKind.ForeignKey, "fk2") { Key = new KeyDetails(["id"]) { ReferencedSchema = "other", ReferencedTable = "x", ReferencedColumns = ["id"] } });
        var check = table.Add(new DbObject(ObjectKind.CheckConstraint, "chk") { Key = new KeyDetails([]) { Expression = "(amount > 0)" } });
        check.Properties["enforced"] = "false";
        var trigger = table.Add(new DbObject(ObjectKind.Trigger, "t") { Source = "CREATE TRIGGER t AFTER DELETE ON orders FOR EACH ROW DELETE FROM x" });
        trigger.Properties["timing"] = "AFTER";
        trigger.Properties["event"] = "DELETE";
        table.Add(new DbObject(ObjectKind.Trigger, "u") { Source = "odd" });
        table.Add(new DbObject(ObjectKind.Trigger, "w"));
        var view = shop.Add(new DbObject(ObjectKind.View, "v") { Source = "select 1" });
        view.Properties["check_option"] = "LOCAL";
        shop.Add(new DbObject(ObjectKind.View, "empty"));
        shop.Add(new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails("a int", "int") { Volatility = "deterministic" }, Source = "RETURN a" });
        shop.Add(new DbObject(ObjectKind.Procedure, "p") { Source = "CREATE PROCEDURE p() SELECT 1" });
        shop.Add(new DbObject(ObjectKind.Procedure, "q") { Routine = new RoutineDetails("", null) });
        shop.Add(new DbObject(ObjectKind.Table, "plain"));
        shop.Add(new DbObject(ObjectKind.Table, "internal") { IsSystem = true });
        catalog.Add(new DbObject(ObjectKind.Table, "outside")); // not in a schema
        var importable = CatalogImport.Importable(catalog).ToList();
        importable.Select(o => o.Name).ShouldBe(["orders", "plain", "v", "empty", "f", "p", "q"], ignoreOrder: true);

        var model = new DataModel();
        CatalogImport.Import(model, importable, ConflictRule.Skip).ShouldBe(new ImportSummary(7, 0, 0));
        var orders = model.Schemas.Single().Table("orders")!;
        model.Schemas[0].Collation.ShouldBe("utf8mb4_bin");
        orders.ShouldSatisfyAllConditions(t => t.Engine.ShouldBe("InnoDB"), t => t.RowFormat.ShouldBe("DYNAMIC"), t => t.Charset.ShouldBe("utf8mb4"), t => t.Comment.ShouldBe("Orders"));
        orders.Columns[0].ShouldSatisfyAllConditions(c => c.Type.ShouldBe("INT"), c => c.Unsigned.ShouldBeTrue(), c => c.AutoIncrement.ShouldBeTrue(), c => c.NotNull.ShouldBeTrue());
        orders.Columns[1].ShouldSatisfyAllConditions(c => c.Type.ShouldBe("DECIMAL(10,2)"), c => c.ZeroFill.ShouldBeTrue(), c => c.OnUpdate.ShouldBe("CURRENT_TIMESTAMP"), c => c.Collation.ShouldBeNull());
        orders.Columns[2].ShouldSatisfyAllConditions(c => c.Generated.ShouldBe("amount * 2"), c => c.Stored.ShouldBeTrue(), c => c.Default.ShouldBeNull(), c => c.Collation.ShouldBe("latin1_bin"), c => c.Unsigned.ShouldBeTrue());
        orders.Indexes.Select(i => (i.Name, i.Kind)).ShouldBe([("PRIMARY", IndexKind.Primary), ("uq", IndexKind.Unique), ("parts", IndexKind.Index), ("ft", IndexKind.FullText), ("sp", IndexKind.Spatial), ("only_key", IndexKind.Unique)]);
        var parts = orders.Indexes[2];
        parts.ShouldSatisfyAllConditions(i => i.Using.ShouldBe("HASH"), i => i.Visible.ShouldBeFalse(), i => i.Comment.ShouldBe("c"));
        parts.Columns.Select(c => (c.Column, c.Length, c.Descending)).ShouldBe([("bare", 10, true), ("amount", null, false), ("(lower(bare))", null, true), ("x", null, false)]);
        orders.ForeignKeys.Select(k => (k.Name, k.ReferencedSchema, k.Mandatory, k.Identifying, k.OneToOne)).ShouldBe([("fk", null, true, false, true), ("fk2", "other", true, true, true)]);
        orders.Checks.Single().Enforced.ShouldBeFalse();
        orders.Triggers.Select(t => (t.Timing, t.Event, t.Body)).ShouldBe([("AFTER", "DELETE", "DELETE FROM x"), ("BEFORE", "INSERT", "odd"), ("BEFORE", "INSERT", string.Empty)]);
        model.Schemas[0].Views.First().CheckOption.ShouldBe("LOCAL");
        model.Schemas[0].Views.Last().Definition.ShouldBeEmpty();
        model.Schemas[0].Routines.Select(r => r.Definition).ShouldBe(
            ["CREATE FUNCTION f(a int)\nRETURNS int\nDETERMINISTIC\nRETURN a", "CREATE PROCEDURE p() SELECT 1", "CREATE PROCEDURE q()\n"]);

        var id = orders.Id;
        CatalogImport.Import(model, importable, ConflictRule.Skip).ShouldBe(new ImportSummary(0, 0, 7));
        CatalogImport.Import(model, importable, ConflictRule.Overwrite).ShouldBe(new ImportSummary(0, 7, 0));
        model.Schemas[0].Table("orders")!.Id.ShouldBe(id);
        CatalogImport.Import(model, importable.Take(1), ConflictRule.Duplicate);
        CatalogImport.Import(model, importable.Take(1), ConflictRule.Duplicate);
        model.Schemas[0].Tables.Select(t => t.Name).ShouldBe(["orders", "plain", "orders_2", "orders_3"]);
        CatalogImport.Import(model, [new DbObject(ObjectKind.Table, "loose")], ConflictRule.Skip);
        model.Schemas.Last().Name.ShouldBe("schema");
        var lone = new DbObject(ObjectKind.Database, "db").Add(new DbObject(ObjectKind.Function, "g") { Source = "RETURN 1" });
        CatalogImport.Import(model, [lone], ConflictRule.Skip);
        model.Schemas.Last().ShouldSatisfyAllConditions(s => s.Name.ShouldBe("db"), s => s.Routines.Single().Definition.ShouldBe("CREATE FUNCTION g()\nRETURN 1"));
    }

    private sealed record Unknown : ScenePrimitive;

    [Fact]
    [Feature("MODL-0055", "MODL-0066", "MODL-0060")]
    public void Edge_cases_of_scenes_validation_reports_and_imports()
    {
        // Scenes: drawings without text, missing objects of every kind, keys to tables off the diagram.
        var (model, schema, customers, orders) = Shop();
        customers.Columns.Add(new ModelColumn { Name = "must", Type = "INT", NotNull = true });
        var view = ModelEditing.AddView(schema);
        view.Definition = "short";
        var noId = new DiagramFigure { Kind = FigureKind.Table, ObjectId = orders.Id };
        var diagram = new ModelDiagram
        {
            Figures =
            [
                new() { Kind = FigureKind.Table, ObjectId = customers.Id },
                new() { Kind = FigureKind.View, ObjectId = view.Id },
                new() { Kind = FigureKind.View, ObjectId = "x" }, new() { Kind = FigureKind.RoutineGroup, ObjectId = "x" }, new() { Kind = FigureKind.DataType },
                new() { Kind = FigureKind.Note }, new() { Kind = FigureKind.Label }, new() { Kind = FigureKind.Shape }, new() { Kind = FigureKind.Shape, Shape = "rounded" }, new() { Kind = FigureKind.Layer },
            ],
        };
        model.Diagrams.Add(diagram);
        DiagramScene.Rows(model, customers).ShouldContain(('n', "must INT", "must"));
        DiagramScene.Content(model, diagram.Figures[1]).Rows.Single().Text.ShouldBe("short");
        foreach (var missing in diagram.Figures.Skip(2).Take(3))
        {
            DiagramScene.Content(model, missing).ShouldBe(("?", [], true));
        }

        DiagramScene.Content(model, diagram.Figures[5]).Title.ShouldBeEmpty();
        DiagramScene.Lines(model, diagram).ShouldBeEmpty(); // orders is not on the diagram
        ModelEditing.Relate(model, RelationshipKind.OneToMany, schema, customers, schema, new ModelTable { Name = "outside" });
        DiagramScene.Lines(model, diagram).ShouldBeEmpty(); // nor is a table of no schema
        diagram.Figures.Add(noId);
        DiagramScene.Build(model, diagram, new SceneState { HoverFigure = noId.Id }).OfType<SceneText>().Count(t => t.Text.Length == 0).ShouldBe(3);
        DiagramExport.Svg([new Unknown()], (0, 0, 1, 1)).ShouldNotContain("<text");
        DiagramExport.PostScript([new Unknown()], (0, 0, 1, 1), "t").ShouldNotContain(") show");
        Encoding.ASCII.GetString(DiagramExport.Pdf([new Unknown()], (0, 0, 1, 1), "t")).ShouldNotContain("Tj");
        new ModelHistory(3).UndoLabel.ShouldBeNull();
        new DiagramMarker().Zoom.ShouldBe(1);
        customers.Columns[0].Clone().ShouldNotBeSameAs(customers.Columns[0]);
        new ModelTable().IsPrimary("id").ShouldBeFalse();

        // Validation: long names, odd types, integer synonyms and keys of other column types.
        var types = new[] { "INT", "INTEGER", "VARCHAR", "BIGINT" };
        var parent = new ModelTable
        {
            Name = new string('p', 65),
            Columns = [new() { Name = "id", Type = "INTEGER" }, new() { Name = "code", Type = "VARCHAR(10)" }],
            Indexes = [new() { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "id" }] }],
        };
        var child = new ModelTable
        {
            Name = "child",
            Columns = [new() { Name = "id", Type = "INT(11)" }, new() { Name = "p", Type = "INT" }, new() { Name = "c", Type = "VARCHAR(20)" }, new() { Name = "odd", Type = "(1)" }],
            Indexes = [new() { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "p" }, new() { Column = "c" }, new() { Column = "missing" }] }],
            ForeignKeys =
            [
                new() { Name = "ok", Columns = ["p"], ReferencedTable = parent.Name, ReferencedColumns = ["id"] },
                new() { Name = "text", Columns = ["c"], ReferencedTable = parent.Name, ReferencedColumns = ["code"] },
                new() { Name = "nolocal", Columns = ["missing"], ReferencedTable = parent.Name, ReferencedColumns = ["id"] },
            ],
        };
        var checkedModel = new DataModel { Schemas = [new() { Name = "s", Tables = [parent, child] }] };
        ModelValidation.Validate(checkedModel, types).Select(i => i.Code).ShouldBe(
            ["InvalidName", "UnknownType", "IndexColumnMissing", "ForeignKeyTypeMismatch", "ForeignKeyNotIndexed", "ForeignKeyColumnMissing", "ForeignKeyNotIndexed"], ignoreOrder: true);

        // Reports: an inverted section over a filled value.
        ModelReport.Expand("{{^A}}hidden{{/A}}shown", [new() { ["A"] = "1" }]).ShouldBe("shown");

        // Imports: children without details, a zero-filled flag and keys with no schema around them.
        var table = new DbObject(ObjectKind.Table, "loose");
        var flag = table.Add(new DbObject(ObjectKind.Column, "n") { Column = new ColumnDetails("int", true, 1) });
        flag.Properties["zerofill"] = "true";
        table.Add(new DbObject(ObjectKind.Column, "bare"));
        foreach (var kind in new[] { ObjectKind.PrimaryKey, ObjectKind.UniqueKey, ObjectKind.Index, ObjectKind.ForeignKey, ObjectKind.CheckConstraint, ObjectKind.Sequence })
        {
            table.Add(new DbObject(kind, "empty"));
        }

        table.Add(new DbObject(ObjectKind.CheckConstraint, "noexpr") { Key = new KeyDetails([]) });
        table.Add(new DbObject(ObjectKind.ForeignKey, "fk") { Key = new KeyDetails(["n"]) });
        var imported = CatalogImport.Table(table);
        imported.Columns.Single().ZeroFill.ShouldBeTrue();
        imported.Indexes.ShouldBeEmpty();
        imported.Checks.ShouldBeEmpty();
        imported.ForeignKeys.Single().ShouldSatisfyAllConditions(k => k.ReferencedTable.ShouldBeEmpty(), k => k.ReferencedSchema.ShouldBeNull(), k => k.Mandatory.ShouldBeFalse());

        // A key is one-to-one when a unique index, not a plain one, covers its columns.
        var keyed = new DbObject(ObjectKind.Table, "keyed");
        keyed.Add(new DbObject(ObjectKind.Column, "n") { Column = new ColumnDetails("int", true, 1) });
        keyed.Add(new DbObject(ObjectKind.Index, "ix") { Index = new IndexDetails(["n"], false) });
        keyed.Add(new DbObject(ObjectKind.UniqueKey, "uq") { Key = new KeyDetails(["n"]) });
        keyed.Add(new DbObject(ObjectKind.ForeignKey, "f1") { Key = new KeyDetails(["n"]) });
        keyed.Add(new DbObject(ObjectKind.ForeignKey, "f2") { Key = new KeyDetails(["n"]) });
        CatalogImport.Table(keyed).ForeignKeys.Select(k => k.OneToOne).ShouldBe([true, true]);
        var plain = new DbObject(ObjectKind.Table, "plain");
        plain.Add(new DbObject(ObjectKind.Column, "n") { Column = new ColumnDetails("int", true, 1) });
        plain.Add(new DbObject(ObjectKind.Index, "ix") { Index = new IndexDetails(["n"], false) });
        plain.Add(new DbObject(ObjectKind.ForeignKey, "f") { Key = new KeyDetails(["n"]) });
        CatalogImport.Table(plain).ForeignKeys.Single().OneToOne.ShouldBeFalse();
    }

    [Fact]
    [Feature("MODL-0047")]
    public void Scripts_merge_into_a_model_by_the_conflict_rule()
    {
        var (model, schema, _, orders) = Shop();
        model.Users.Add(new ModelUser { Name = "app", Host = "%" });
        static DataModel Imported() => new()
        {
            Schemas =
            [
                new() { Name = "SHOP", Tables = [new() { Name = "orders" }, new() { Name = "items" }], Views = [new() { Name = "v" }], Routines = [new() { Name = "r" }], Sequences = [new() { Name = "s" }], Synonyms = [new() { Name = "y" }] },
                new() { Name = "archive", Charset = "latin1", Tables = [new() { Name = "old" }] },
            ],
            Users = [new() { Name = "app", Host = "%", Comment = "new" }, new() { Name = "report", Host = "localhost" }],
            DataTypes = [new() { Name = "money" }],
        };
        CatalogImport.Merge(model, Imported(), ConflictRule.Skip).ShouldBe(new ImportSummary(8, 0, 2));
        (schema.Sequences.Single().Name, schema.Synonyms.Single().Name, model.DataTypes.Single().Name).ShouldBe(("s", "y", "money"));
        schema.Tables.Select(t => t.Name).ShouldBe(["customers", "orders", "items"]);
        model.Schemas.Last().ShouldSatisfyAllConditions(s => s.Name.ShouldBe("archive"), s => s.Charset.ShouldBe("latin1"));
        CatalogImport.Merge(model, Imported(), ConflictRule.Overwrite).ShouldBe(new ImportSummary(0, 10, 0));
        schema.Table("orders")!.ShouldSatisfyAllConditions(t => t.Id.ShouldBe(orders.Id), t => t.Columns.ShouldBeEmpty());
        model.Users[0].Comment.ShouldBe("new");
        CatalogImport.Merge(model, Imported(), ConflictRule.Duplicate).ShouldBe(new ImportSummary(8, 0, 2));
        schema.Tables.Select(t => t.Name).ShouldBe(["customers", "orders", "items", "orders_2", "items_2"]);
    }
}
