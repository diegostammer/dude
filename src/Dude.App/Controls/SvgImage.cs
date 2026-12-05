using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;

namespace Dude.App.Controls;

/// <summary>
/// A preview of SVG pictures stored in cells: shapes (path, rect, circle, ellipse, line, polyline, polygon) in groups
/// with transforms, filled and stroked with plain colours. Text, gradients, filters and scripts are left out.
/// </summary>
public static class SvgImage
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    /// <summary>True when the text or bytes are an SVG document.</summary>
    public static bool IsSvg(object? value)
    {
        var text = value switch
        {
            string s => s,
            byte[] bytes => Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512)),
            _ => null,
        };
        return text?.TrimStart() is { } start && (start.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            || (start.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && start.Contains("<svg", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The picture of an SVG document, or null when it cannot be read.</summary>
    public static DrawingImage? Load(string text)
    {
        XElement root;
        try
        {
            root = XElement.Parse(text);
        }
        catch (XmlException)
        {
            return null;
        }

        if (root.Name.LocalName != "svg")
        {
            return null;
        }

        var group = new DrawingGroup();
        if (Numbers(root.Attribute("viewBox")?.Value) is [var x, var y, var width, var height])
        {
            group.ClipGeometry = new RectangleGeometry(new Rect(x, y, width, height));
        }

        Draw(root, group, StyleOf(root, new Style(Brushes.Black, null, 1)));
        return new DrawingImage(group);
    }

    /// <summary>Fill, stroke and stroke width, inherited by child elements.</summary>
    private sealed record Style(IBrush? Fill, IBrush? Stroke, double StrokeWidth);

    private static void Draw(XElement element, DrawingGroup group, Style inherited)
    {
        foreach (var child in element.Elements().Where(e => e.Name.Namespace == Svg || e.Name.Namespace == XNamespace.None))
        {
            var style = StyleOf(child, inherited);
            if (child.Name.LocalName == "g")
            {
                var inner = new DrawingGroup { Transform = TransformOf(child.Attribute("transform")?.Value) };
                Draw(child, inner, style);
                group.Children.Add(inner);
            }
            else if (GeometryOf(child) is { } geometry)
            {
                geometry.Transform = TransformOf(child.Attribute("transform")?.Value);
                group.Children.Add(new GeometryDrawing
                {
                    Geometry = geometry,
                    Brush = style.Fill,
                    Pen = style.Stroke is null ? null : new Pen(style.Stroke, style.StrokeWidth),
                });
            }
        }
    }

    private static Style StyleOf(XElement element, Style inherited)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in (string[])["fill", "stroke", "stroke-width"])
        {
            if (element.Attribute(name)?.Value is { } value)
            {
                properties[name] = value;
            }
        }

        foreach (var declaration in (element.Attribute("style")?.Value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = declaration.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                properties[parts[0]] = parts[1];
            }
        }

        return new Style(
            properties.TryGetValue("fill", out var fill) ? BrushOf(fill) : inherited.Fill,
            properties.TryGetValue("stroke", out var stroke) ? BrushOf(stroke) : inherited.Stroke,
            properties.TryGetValue("stroke-width", out var width) && Numbers(width) is [var w] ? w : inherited.StrokeWidth);
    }

    private static IBrush? BrushOf(string value) => Color.TryParse(value.Trim(), out var color) ? new SolidColorBrush(color) : null;

    private static double Number(XElement element, string name) => Numbers(element.Attribute(name)?.Value) is [var n, ..] ? n : 0;

    /// <summary>Numbers separated by spaces or commas ("px" units ignored); null for no text.</summary>
    private static double[]? Numbers(string? text) =>
        text is null ? null
            : [.. text.Replace("px", " ", StringComparison.Ordinal).Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Select(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN).Where(n => !double.IsNaN(n))];

    private static Geometry? GeometryOf(XElement e)
    {
        switch (e.Name.LocalName)
        {
            case "path":
                try
                {
                    return Geometry.Parse(e.Attribute("d")?.Value ?? string.Empty);
                }
                catch (Exception ex) when (ex is FormatException or InvalidDataException)
                {
                    return null;
                }

            case "rect":
                var rx = Number(e, "rx");
                return new RectangleGeometry(new Rect(Number(e, "x"), Number(e, "y"), Number(e, "width"), Number(e, "height")), rx, Number(e, "ry") is var ry and > 0 ? ry : rx);
            case "circle":
                return new EllipseGeometry(new Rect(Number(e, "cx") - Number(e, "r"), Number(e, "cy") - Number(e, "r"), 2 * Number(e, "r"), 2 * Number(e, "r")));
            case "ellipse":
                return new EllipseGeometry(new Rect(Number(e, "cx") - Number(e, "rx"), Number(e, "cy") - Number(e, "ry"), 2 * Number(e, "rx"), 2 * Number(e, "ry")));
            case "line":
                return new LineGeometry(new Point(Number(e, "x1"), Number(e, "y1")), new Point(Number(e, "x2"), Number(e, "y2")));
            case "polyline" or "polygon":
                var n = Numbers(e.Attribute("points")?.Value) ?? [];
                var points = Enumerable.Range(0, n.Length / 2).Select(i => new Point(n[2 * i], n[(2 * i) + 1])).ToList();
                return new PolylineGeometry(points, e.Name.LocalName == "polygon");
            default:
                return null;
        }
    }

    /// <summary>An SVG transform list (translate, scale, rotate, matrix), or null for none.</summary>
    private static Transform? TransformOf(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var matrix = Matrix.Identity;
        foreach (var part in text.Split(')', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var open = part.IndexOf('(', StringComparison.Ordinal);
            var name = open < 0 ? part : part[..open].Trim(' ', ',');
            var a = open < 0 ? [] : Numbers(part[(open + 1)..])!;
            var step = (name, a) switch
            {
                ("translate", [var x, var y, ..]) => Matrix.CreateTranslation(x, y),
                ("translate", [var x]) => Matrix.CreateTranslation(x, 0),
                ("scale", [var x, var y, ..]) => Matrix.CreateScale(x, y),
                ("scale", [var s]) => Matrix.CreateScale(s, s),
                ("rotate", [var degrees, ..]) => Matrix.CreateRotation(degrees * Math.PI / 180),
                ("matrix", [var m11, var m12, var m21, var m22, var dx, var dy]) => new Matrix(m11, m12, m21, m22, dx, dy),
                _ => Matrix.Identity,
            };
            matrix = step * matrix;
        }

        return new MatrixTransform(matrix);
    }
}
