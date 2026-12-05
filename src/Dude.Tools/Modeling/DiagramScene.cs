using System.Globalization;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

public readonly record struct ScenePoint(double X, double Y);

/// <summary>Something drawn on a diagram; the canvas and the exporters (SVG, PDF, PostScript) draw the same list.</summary>
public abstract record ScenePrimitive;

/// <summary>A rectangle (or rounded one); colours are #RRGGBB, null for none.</summary>
public sealed record SceneRect(double X, double Y, double Width, double Height, string? Fill, string? Stroke, double Radius = 0, bool Dashed = false) : ScenePrimitive;

public sealed record SceneEllipse(double X, double Y, double Width, double Height, string? Fill, string? Stroke) : ScenePrimitive;

public sealed record SceneLine(IReadOnlyList<ScenePoint> Points, string Stroke, double Width = 1, bool Dashed = false) : ScenePrimitive;

/// <summary>Text whose top-left corner is at (X, Y).</summary>
public sealed record SceneText(double X, double Y, string Text, double Size, string Color, bool Bold = false, string Font = "Inter") : ScenePrimitive;

public sealed record SceneImage(double X, double Y, double Width, double Height, string Base64) : ScenePrimitive;

/// <summary>A relationship line between two figures of a diagram.</summary>
public sealed record DiagramLine(ModelSchema Schema, ModelTable Child, ModelForeignKey Key, DiagramFigure From, DiagramFigure To, IReadOnlyList<ScenePoint> Points);

/// <summary>What the scene shows besides the model: hover highlights, the selection and the grid.</summary>
public sealed record SceneState
{
    /// <summary>The figure under the mouse: its foreign keys show in colour.</summary>
    public string? HoverFigure { get; init; }

    /// <summary>The relationship under the mouse (child table id and key name): its columns show in colour.</summary>
    public (string Table, string Key)? HoverLine { get; init; }

    public IReadOnlySet<string> Selected { get; init; } = new HashSet<string>();

    public bool Grid { get; init; }

    /// <summary>Models of other files, for figures that show their objects.</summary>
    public Func<string, DataModel?>? Models { get; init; }
}

/// <summary>
/// Lays out and draws diagrams: the size of each box from what it shows (display options), relationship lines with
/// their ends (crow's feet for many, bars for one, circles for optional), hops where lines cross, highlights, the
/// selection, automatic arrangement and z-order.
/// </summary>
public static class DiagramScene
{
    public const string Outgoing = "#E8743B";
    public const string Incoming = "#2F81F7";
    public const string Accent = "#E8743B";
    private const string Ink = "#1F2328";
    private const string Muted = "#6E7781";
    private const double Header = 24;
    private const double Row = 16;

    /// <summary>Text width estimate for layout (the canvas and the exports use the same).</summary>
    public static double TextWidth(string text, double size) => (text ?? string.Empty).Length * size * 0.6;

    public static double Snap(double value, double grid) => grid <= 0 ? value : Math.Round(value / grid) * grid;

    /// <summary>A marker kind for a column row: k (primary key), f (foreign key), n (not null) or o (nullable).</summary>
    public static IReadOnlyList<(char Marker, string Text, string Column)> Rows(DataModel model, ModelTable table)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(table);
        var options = model.Options;
        var rows = new List<(char, string, string)>();
        var columns = options.MaxColumns > 0 ? table.Columns.Take(options.MaxColumns) : table.Columns;
        foreach (var column in columns)
        {
            var text = column.Name;
            if (options.ShowColumnTypes)
            {
                text += " " + CutEnum(column.Type, options.MaxEnumLength);
            }

            if (options.ShowColumnFlags)
            {
                var flags = new List<string>();
                if (table.IsPrimary(column.Name))
                {
                    flags.Add("PK");
                }

                if (column.NotNull)
                {
                    flags.Add("NN");
                }

                if (table.IsUnique(column.Name))
                {
                    flags.Add("UQ");
                }

                if (column.Unsigned)
                {
                    flags.Add("UN");
                }

                if (column.AutoIncrement)
                {
                    flags.Add("AI");
                }

                if (column.Generated is { Length: > 0 })
                {
                    flags.Add("G");
                }

                text += flags.Count > 0 ? " " + string.Join(' ', flags) : string.Empty;
            }

            var marker = table.IsPrimary(column.Name) ? 'k' : table.IsForeignKey(column.Name) ? 'f' : column.NotNull ? 'n' : 'o';
            rows.Add((marker, text, column.Name));
        }

        if (columns.Count() < table.Columns.Count)
        {
            rows.Add((' ', "… +" + (table.Columns.Count - columns.Count()).ToString(CultureInfo.InvariantCulture), string.Empty));
        }

        return rows;
    }

    /// <summary>ENUM('a','b',…) and SET(…) value lists cut to <paramref name="length"/> characters.</summary>
    public static string CutEnum(string type, int length)
    {
        ArgumentNullException.ThrowIfNull(type);
        var open = type.IndexOf('(', StringComparison.Ordinal);
        if (length <= 0 || open < 0 || !(type.StartsWith("ENUM", StringComparison.OrdinalIgnoreCase) || type.StartsWith("SET", StringComparison.OrdinalIgnoreCase)))
        {
            return type;
        }

        var values = type[(open + 1)..type.LastIndexOf(')')];
        return values.Length <= length ? type : type[..(open + 1)] + values[..length] + "…)";
    }

    /// <summary>What a figure shows: its title and rows (empty for drawings), from this model or another file's.</summary>
    public static (string Title, IReadOnlyList<(char Marker, string Text, string Column)> Rows, bool Missing) Content(DataModel model, DiagramFigure figure, Func<string, DataModel?>? models = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(figure);
        var source = figure.ModelFile is { } file ? models?.Invoke(file) : model;
        var found = figure.ObjectId is { } id && source is not null ? source.Find(id) : null;
        var schema = figure.ObjectId is { } objectId && source is not null ? source.SchemaOf(objectId) : null;
        string Title(string name) => source!.Options.ShowSchemaNames && schema is not null ? $"{schema.Name}.{name}" : name;
        return found switch
        {
            ModelTable table => (Title(table.Name), Rows(source!, table), false),
            ModelView view => (Title(view.Name), [(' ', FirstLine(view.Definition, 40), string.Empty)], false),
            ModelRoutineGroup group => (Title(group.Name), [.. group.Routines.Select(r => (' ', r + "()", string.Empty))], false),
            ModelDataType type => ($"{type.Name} «{type.Kind.ToString().ToLowerInvariant()}»", type.Kind == DataTypeKind.Structured
                ? [.. type.Fields.Select(f => (' ', $"{f.Name} {f.Type}", string.Empty))]
                : [(' ', (type.Kind == DataTypeKind.Collection ? "[] " : "→ ") + type.BaseType, string.Empty)], false),
            _ when figure.Kind is FigureKind.Table or FigureKind.View or FigureKind.RoutineGroup or FigureKind.DataType => ("?", [], true),
            _ => (figure.Text ?? string.Empty, [], false),
        };
    }

    private static string FirstLine(string text, int length)
    {
        var line = text.Split('\n')[0].Trim();
        return line.Length <= length ? line : line[..length] + "…";
    }

    /// <summary>Sizes the boxes of model objects to what they show; drawings keep their size.</summary>
    public static void Fit(DataModel model, ModelDiagram diagram, Func<string, DataModel?>? models = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(diagram);
        var size = model.Options.FontSize;
        foreach (var figure in diagram.Figures.Where(f => f.Kind is FigureKind.Table or FigureKind.View or FigureKind.RoutineGroup or FigureKind.DataType))
        {
            var (title, rows, _) = Content(model, figure, models);
            var widest = rows.Select(r => TextWidth(r.Text, size) + 26).Append(TextWidth(title, size + 1) + 20).Max();
            figure.Width = Math.Max(120, Math.Ceiling(widest));
            figure.Height = Header + (rows.Count * Row) + 6;
        }
    }

    private static (double X, double Y) Centre(DiagramFigure f) => (f.X + (f.Width / 2), f.Y + (f.Height / 2));

    /// <summary>The relationship lines between table figures of the diagram, routed between their sides.</summary>
    public static IReadOnlyList<DiagramLine> Lines(DataModel model, ModelDiagram diagram)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(diagram);
        var lines = new List<DiagramLine>();
        var tables = diagram.Figures.Where(f => f.Kind == FigureKind.Table && f.ModelFile is null && f.ObjectId is not null).ToList();
        foreach (var from in tables)
        {
            if (model.Find(from.ObjectId!) is not ModelTable child || model.SchemaOf(child.Id) is not { } schema)
            {
                continue;
            }

            foreach (var key in child.ForeignKeys)
            {
                if (ModelEditing.Referenced(model, schema, key) is not { } parent || tables.FirstOrDefault(f => f.ObjectId == parent.Table.Id) is not { } to)
                {
                    continue;
                }

                lines.Add(new DiagramLine(schema, child, key, from, to, Route(from, to)));
            }
        }

        return lines;
    }

    /// <summary>An orthogonal route from one figure's side to the other's (a loop on the right for a table that references itself).</summary>
    public static IReadOnlyList<ScenePoint> Route(DiagramFigure from, DiagramFigure to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var (cx, cy) = Centre(from);
        var (px, py) = Centre(to);
        if (from == to)
        {
            var right = from.X + from.Width;
            return [new(right, cy - 10), new(right + 24, cy - 10), new(right + 24, cy + 10), new(right, cy + 10)];
        }

        if (from.X + from.Width < to.X || to.X + to.Width < from.X)
        {
            var leftToRight = from.X + from.Width < to.X;
            var start = leftToRight ? from.X + from.Width : from.X;
            var end = leftToRight ? to.X : to.X + to.Width;
            var middle = Math.Round((start + end) / 2);
            return [new(start, cy), new(middle, cy), new(middle, py), new(end, py)];
        }

        var down = from.Y + from.Height < to.Y;
        var top = down ? from.Y + from.Height : from.Y;
        var bottom = down ? to.Y : to.Y + to.Height;
        var mid = Math.Round((top + bottom) / 2);
        return [new(cx, top), new(cx, mid), new(px, mid), new(px, bottom)];
    }

    /// <summary>Points where a horizontal segment of a line crosses a vertical segment of an earlier line.</summary>
    public static IReadOnlyList<(int Line, ScenePoint At)> Crossings(IReadOnlyList<DiagramLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var crossings = new List<(int, ScenePoint)>();
        for (var a = 0; a < lines.Count; a++)
        {
            for (var b = 0; b < a; b++)
            {
                foreach (var (h1, h2) in Segments(lines[a].Points).Where(s => s.A.Y == s.B.Y))
                {
                    foreach (var (v1, v2) in Segments(lines[b].Points).Where(s => s.A.X == s.B.X))
                    {
                        var x = v1.X;
                        var y = h1.Y;
                        if (x > Math.Min(h1.X, h2.X) + 4 && x < Math.Max(h1.X, h2.X) - 4 && y > Math.Min(v1.Y, v2.Y) + 4 && y < Math.Max(v1.Y, v2.Y) - 4)
                        {
                            crossings.Add((a, new ScenePoint(x, y)));
                        }
                    }
                }
            }
        }

        return crossings;
    }

    private static IEnumerable<(ScenePoint A, ScenePoint B)> Segments(IReadOnlyList<ScenePoint> points) =>
        points.Zip(points.Skip(1), (a, b) => (a, b));

    /// <summary>The line with hops (small arcs) where it crosses earlier lines.</summary>
    private static List<ScenePoint> WithHops(IReadOnlyList<ScenePoint> points, IEnumerable<ScenePoint> hops)
    {
        var result = new List<ScenePoint> { points[0] };
        foreach (var (a, b) in Segments(points))
        {
            if (a.Y == b.Y)
            {
                var direction = Math.Sign(b.X - a.X);
                foreach (var hop in hops.Where(h => h.Y == a.Y && h.X > Math.Min(a.X, b.X) && h.X < Math.Max(a.X, b.X)).OrderBy(h => h.X * direction))
                {
                    result.Add(new(hop.X - (5 * direction), hop.Y));
                    result.Add(new(hop.X - (3 * direction), hop.Y - 4));
                    result.Add(new(hop.X, hop.Y - 5));
                    result.Add(new(hop.X + (3 * direction), hop.Y - 4));
                    result.Add(new(hop.X + (5 * direction), hop.Y));
                }
            }

            result.Add(b);
        }

        return result;
    }

    /// <summary>The figure at a point (topmost first), or null.</summary>
    public static DiagramFigure? FigureAt(ModelDiagram diagram, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        return diagram.Figures.LastOrDefault(f => f.Kind != FigureKind.Layer && f.Contains(x, y)) ?? diagram.Figures.LastOrDefault(f => f.Contains(x, y));
    }

    /// <summary>The relationship line within <paramref name="tolerance"/> of a point, or null.</summary>
    public static DiagramLine? LineAt(IReadOnlyList<DiagramLine> lines, double x, double y, double tolerance = 4)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.LastOrDefault(l => Segments(l.Points).Any(s =>
            x >= Math.Min(s.A.X, s.B.X) - tolerance && x <= Math.Max(s.A.X, s.B.X) + tolerance &&
            y >= Math.Min(s.A.Y, s.B.Y) - tolerance && y <= Math.Max(s.A.Y, s.B.Y) + tolerance));
    }

    /// <summary>
    /// Moves a figure (and the figures of its group; a layer also carries the figures on it); locked figures stay. A moved
    /// figure that is not a layer joins the topmost layer under its centre (or leaves its layer).
    /// </summary>
    public static void Move(ModelDiagram diagram, DiagramFigure figure, double dx, double dy, double grid = 0)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        ArgumentNullException.ThrowIfNull(figure);
        if (figure.Locked)
        {
            return;
        }

        var snappedX = Snap(figure.X + dx, grid) - figure.X;
        var snappedY = Snap(figure.Y + dy, grid) - figure.Y;
        var moving = new HashSet<DiagramFigure> { figure };
        if (figure.Group is { } group)
        {
            moving.UnionWith(diagram.Figures.Where(f => f.Group == group));
        }

        foreach (var layer in moving.Where(f => f.Kind == FigureKind.Layer).ToList())
        {
            moving.UnionWith(diagram.Figures.Where(f => f.Layer == layer.Id));
        }

        foreach (var f in moving.Where(f => !f.Locked))
        {
            f.X = Math.Max(0, f.X + snappedX);
            f.Y = Math.Max(0, f.Y + snappedY);
        }

        if (figure.Kind != FigureKind.Layer)
        {
            var (cx, cy) = Centre(figure);
            figure.Layer = diagram.Figures.LastOrDefault(f => f.Kind == FigureKind.Layer && f != figure && f.Contains(cx, cy))?.Id;
        }
    }

    public static void BringToFront(ModelDiagram diagram, DiagramFigure figure)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        if (diagram.Figures.Remove(figure))
        {
            diagram.Figures.Add(figure);
        }
    }

    /// <summary>Puts the figure behind the others (layers stay behind what is on them).</summary>
    public static void SendToBack(ModelDiagram diagram, DiagramFigure figure)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        if (diagram.Figures.Remove(figure))
        {
            diagram.Figures.Insert(0, figure);
        }
    }

    /// <summary>
    /// Arranges the diagram's tables in columns by how deep they sit in the foreign key chains (referenced tables to the
    /// left), on the grid; other figures stay where they are.
    /// </summary>
    public static void AutoArrange(DataModel model, ModelDiagram diagram)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(diagram);
        Fit(model, diagram);
        var figures = diagram.Figures.Where(f => f.Kind is FigureKind.Table or FigureKind.View && !f.Locked).ToList();
        var lines = Lines(model, diagram);
        var rank = figures.ToDictionary(f => f, _ => 0);
        for (var pass = 0; pass < figures.Count; pass++)
        {
            foreach (var line in lines.Where(l => l.From != l.To && rank.ContainsKey(l.From) && rank.ContainsKey(l.To)))
            {
                rank[line.From] = Math.Max(rank[line.From], Math.Min(rank[line.To] + 1, figures.Count));
            }
        }

        var x = 40.0;
        foreach (var column in rank.GroupBy(r => r.Value).OrderBy(g => g.Key))
        {
            var y = 40.0;
            var width = 0.0;
            foreach (var figure in column.Select(c => c.Key))
            {
                figure.X = Snap(x, model.Options.GridSize);
                figure.Y = Snap(y, model.Options.GridSize);
                y += figure.Height + 40;
                width = Math.Max(width, figure.Width);
            }

            x += width + 80;
        }
    }

    /// <summary>The smallest rectangle around every figure (with a margin), or the diagram's size when it is empty.</summary>
    public static (double X, double Y, double Width, double Height) Bounds(ModelDiagram diagram, double margin = 20)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        if (diagram.Figures.Count == 0)
        {
            return (0, 0, diagram.Width, diagram.Height);
        }

        var left = Math.Max(0, diagram.Figures.Min(f => f.X) - margin);
        var top = Math.Max(0, diagram.Figures.Min(f => f.Y) - margin);
        return (left, top, diagram.Figures.Max(f => f.X + f.Width) + margin - left, diagram.Figures.Max(f => f.Y + f.Height) + margin - top);
    }

    /// <summary>Everything the diagram shows, back to front.</summary>
    public static IReadOnlyList<ScenePrimitive> Build(DataModel model, ModelDiagram diagram, SceneState? state = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(diagram);
        state ??= new SceneState();
        var options = model.Options;
        var scene = new List<ScenePrimitive>();
        if (state.Grid && options.GridSize >= 4)
        {
            for (var x = options.GridSize * 5; x < diagram.Width; x += options.GridSize * 5)
            {
                scene.Add(new SceneLine([new(x, 0), new(x, diagram.Height)], "#EEF0F3"));
            }

            for (var y = options.GridSize * 5; y < diagram.Height; y += options.GridSize * 5)
            {
                scene.Add(new SceneLine([new(0, y), new(diagram.Width, y)], "#EEF0F3"));
            }
        }

        var lines = Lines(model, diagram);
        var hovered = state.HoverFigure is { } hoverId ? diagram.Figures.FirstOrDefault(f => f.Id == hoverId) : null;
        var highlighted = new Dictionary<(string Table, string Column), string>();
        foreach (var line in lines)
        {
            var colour = hovered == line.From ? Outgoing : hovered == line.To ? Incoming
                : state.HoverLine is { } hl && hl.Table == line.Child.Id && hl.Key == line.Key.Name ? Outgoing : null;
            if (colour is null)
            {
                continue;
            }

            foreach (var column in line.Key.Columns)
            {
                highlighted[(line.Child.Id, column)] = colour;
            }

            foreach (var column in line.Key.ReferencedColumns)
            {
                highlighted[(line.To.ObjectId!, column)] = colour;
            }
        }

        foreach (var figure in diagram.Figures.Where(f => f.Kind == FigureKind.Layer))
        {
            Draw(scene, model, figure, state, highlighted);
        }

        var crossings = options.ShowLineCrossings ? Crossings(lines) : [];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var colour = hovered == line.From || (state.HoverLine is { } hl && hl.Table == line.Child.Id && hl.Key == line.Key.Name) ? Outgoing
                : hovered == line.To ? Incoming : Muted;
            var points = WithHops(line.Points, crossings.Where(c => c.Line == i).Select(c => c.At));
            scene.Add(new SceneLine(points, colour, colour == Muted ? 1 : 2, Dashed: !line.Key.Identifying));
            Ends(scene, line, colour);
            if (options.ShowCaptions)
            {
                var a = line.Points[1];
                var b = line.Points[2];
                var caption = line.Key.Caption ?? line.Key.Name;
                scene.Add(new SceneText(((a.X + b.X) / 2) + 3, ((a.Y + b.Y) / 2) - options.FontSize - 2, caption, options.FontSize - 1, colour == Muted ? Muted : colour, Font: options.FontFamily));
            }
        }

        foreach (var figure in diagram.Figures.Where(f => f.Kind != FigureKind.Layer))
        {
            Draw(scene, model, figure, state, highlighted);
        }

        foreach (var figure in diagram.Figures.Where(f => state.Selected.Contains(f.Id)))
        {
            scene.Add(new SceneRect(figure.X - 3, figure.Y - 3, figure.Width + 6, figure.Height + 6, null, Accent, 3, Dashed: true));
        }

        return scene;
    }

    private static void Ends(List<ScenePrimitive> scene, DiagramLine line, string colour)
    {
        var p = line.Points;
        End(scene, p[0], p[1], many: !line.Key.OneToOne, optional: false, colour);
        End(scene, p[^1], p[^2], many: false, optional: !line.Key.Mandatory, colour);
    }

    /// <summary>A line end at <paramref name="at"/> pointing into the box: a crow's foot (many) or a bar (one), and a bar or circle (mandatory or optional).</summary>
    private static void End(List<ScenePrimitive> scene, ScenePoint at, ScenePoint toward, bool many, bool optional, string colour)
    {
        var length = Math.Max(1, Math.Sqrt(Math.Pow(toward.X - at.X, 2) + Math.Pow(toward.Y - at.Y, 2)));
        var (dx, dy) = ((toward.X - at.X) / length, (toward.Y - at.Y) / length);
        var (nx, ny) = (-dy, dx);
        ScenePoint P(double along, double across) => new(at.X + (dx * along) + (nx * across), at.Y + (dy * along) + (ny * across));
        if (many)
        {
            scene.Add(new SceneLine([P(0, -6), P(10, 0), P(0, 6)], colour));
        }
        else
        {
            scene.Add(new SceneLine([P(6, -6), P(6, 6)], colour));
        }

        if (optional)
        {
            var c = P(16, 0);
            scene.Add(new SceneEllipse(c.X - 4, c.Y - 4, 8, 8, "#FFFFFF", colour));
        }
        else
        {
            scene.Add(new SceneLine([P(13, -6), P(13, 6)], colour));
        }
    }

    private static void Draw(List<ScenePrimitive> scene, DataModel model, DiagramFigure f, SceneState state, Dictionary<(string Table, string Column), string> highlighted)
    {
        var options = model.Options;
        var size = f.FontSize ?? options.FontSize;
        var font = f.FontFamily ?? options.FontFamily;
        switch (f.Kind)
        {
            case FigureKind.Layer:
                scene.Add(new SceneRect(f.X, f.Y, f.Width, f.Height, f.Color ?? options.LayerColor, "#9AA4B2", 2));
                scene.Add(new SceneText(f.X + 6, f.Y + 4, f.Text ?? string.Empty, size, Ink, true, font));
                break;
            case FigureKind.Note:
                scene.Add(new SceneRect(f.X, f.Y, f.Width, f.Height, f.Color ?? options.NoteColor, "#C9B458"));
                var lineNo = 0;
                foreach (var line in (f.Text ?? string.Empty).Split('\n'))
                {
                    scene.Add(new SceneText(f.X + 6, f.Y + 6 + (lineNo++ * (size + 4)), line, size, Ink, Font: font));
                }

                break;
            case FigureKind.Label:
                scene.Add(new SceneText(f.X, f.Y, f.Text ?? string.Empty, size, f.Color ?? Ink, Font: font));
                break;
            case FigureKind.Shape:
                var fill = f.Color ?? "#D0D7DE";
                if (f.Shape == "ellipse")
                {
                    scene.Add(new SceneEllipse(f.X, f.Y, f.Width, f.Height, fill, "#57606A"));
                }
                else
                {
                    scene.Add(new SceneRect(f.X, f.Y, f.Width, f.Height, fill, "#57606A", f.Shape == "rounded" ? 10 : 0));
                }

                if (f.Text is { Length: > 0 } caption)
                {
                    scene.Add(new SceneText(f.X + ((f.Width - TextWidth(caption, size)) / 2), f.Y + ((f.Height - size) / 2), caption, size, Ink, Font: font));
                }

                break;
            case FigureKind.Image:
                if (f.ImageData is { Length: > 0 } data)
                {
                    scene.Add(new SceneImage(f.X, f.Y, f.Width, f.Height, data));
                }

                scene.Add(new SceneRect(f.X, f.Y, f.Width, f.Height, null, "#9AA4B2"));
                break;
            default:
                var (title, rows, missing) = Content(model, f, state.Models);
                var colour = f.Color ?? (missing ? "#9AA4B2" : f.Kind switch
                {
                    FigureKind.View => options.ViewColor,
                    FigureKind.RoutineGroup => options.RoutineGroupColor,
                    FigureKind.DataType => options.LayerColor,
                    _ => options.TableColor,
                });
                var border = state.HoverFigure == f.Id ? Accent : colour;
                scene.Add(new SceneRect(f.X, f.Y, f.Width, f.Height, "#FFFFFF", border, 4));
                scene.Add(new SceneRect(f.X, f.Y, f.Width, Header, colour, border, 4));
                scene.Add(new SceneText(f.X + 8, f.Y + ((Header - size - 1) / 2), title + (f.ModelFile is null ? string.Empty : " ↗"), size + 1, f.Kind == FigureKind.DataType ? Ink : "#FFFFFF", true, font));
                var y = f.Y + Header + 3;
                foreach (var (marker, text, column) in rows)
                {
                    if (highlighted.TryGetValue((f.ObjectId ?? string.Empty, column), out var tint))
                    {
                        scene.Add(new SceneRect(f.X + 1, y - 1, f.Width - 2, Row, tint == Outgoing ? "#FBE3D6" : "#DCE9FB", null));
                    }

                    if (marker != ' ')
                    {
                        var markerColour = marker switch { 'k' => "#E0A526", 'f' => "#D9534F", _ => "#4F8FC0" };
                        scene.Add(new SceneRect(f.X + 8, y + 4, 7, 7, marker == 'o' ? null : markerColour, markerColour, marker == 'k' ? 0 : 3.5));
                    }

                    scene.Add(new SceneText(f.X + 20, y, text, size, marker == ' ' ? Muted : Ink, Font: font));
                    y += Row;
                }

                break;
        }
    }
}
