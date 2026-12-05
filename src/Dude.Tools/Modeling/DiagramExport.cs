using System.Globalization;
using System.Security;
using System.Text;

namespace Dude.Tools.Modeling;

/// <summary>Writes a diagram's scene as SVG, PDF or PostScript (vector), cropped to <c>bounds</c>.</summary>
public static class DiagramExport
{
    private static string N(double value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);

    private static (double R, double G, double B) Rgb(string colour)
    {
        var hex = colour.TrimStart('#');
        hex = hex.Length == 8 ? hex[2..] : hex.PadRight(6, '0');
        return (Convert.ToInt32(hex[..2], 16) / 255.0, Convert.ToInt32(hex[2..4], 16) / 255.0, Convert.ToInt32(hex[4..6], 16) / 255.0);
    }

    // ---- SVG ------------------------------------------------------------------------------------

    public static string Svg(IReadOnlyList<ScenePrimitive> scene, (double X, double Y, double Width, double Height) bounds)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{N(bounds.Width)}\" height=\"{N(bounds.Height)}\" ")
            .Append(CultureInfo.InvariantCulture, $"viewBox=\"{N(bounds.X)} {N(bounds.Y)} {N(bounds.Width)} {N(bounds.Height)}\">\n")
            .Append(CultureInfo.InvariantCulture, $"<rect x=\"{N(bounds.X)}\" y=\"{N(bounds.Y)}\" width=\"{N(bounds.Width)}\" height=\"{N(bounds.Height)}\" fill=\"#FFFFFF\"/>\n");
        static string Paint(string? fill, string? stroke, bool dashed = false) =>
            $"fill=\"{fill ?? "none"}\" stroke=\"{stroke ?? "none"}\"{(dashed ? " stroke-dasharray=\"4 3\"" : string.Empty)}";
        foreach (var p in scene)
        {
            switch (p)
            {
                case SceneRect r:
                    svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{N(r.X)}\" y=\"{N(r.Y)}\" width=\"{N(r.Width)}\" height=\"{N(r.Height)}\" rx=\"{N(r.Radius)}\" {Paint(r.Fill, r.Stroke, r.Dashed)}/>\n");
                    break;
                case SceneEllipse e:
                    svg.Append(CultureInfo.InvariantCulture, $"<ellipse cx=\"{N(e.X + (e.Width / 2))}\" cy=\"{N(e.Y + (e.Height / 2))}\" rx=\"{N(e.Width / 2)}\" ry=\"{N(e.Height / 2)}\" {Paint(e.Fill, e.Stroke)}/>\n");
                    break;
                case SceneLine l:
                    svg.Append("<polyline points=\"").AppendJoin(' ', l.Points.Select(pt => N(pt.X) + "," + N(pt.Y)))
                        .Append(CultureInfo.InvariantCulture, $"\" stroke-width=\"{N(l.Width)}\" {Paint(null, l.Stroke, l.Dashed)}/>\n");
                    break;
                case SceneText t:
                    svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{N(t.X)}\" y=\"{N(t.Y + (t.Size * 0.85))}\" font-family=\"{SecurityElement.Escape(t.Font)}\" font-size=\"{N(t.Size)}\" ")
                        .Append(t.Bold ? "font-weight=\"bold\" " : string.Empty).Append(CultureInfo.InvariantCulture, $"fill=\"{t.Color}\">{SecurityElement.Escape(t.Text)}</text>\n");
                    break;
                case SceneImage i:
                    svg.Append(CultureInfo.InvariantCulture, $"<image x=\"{N(i.X)}\" y=\"{N(i.Y)}\" width=\"{N(i.Width)}\" height=\"{N(i.Height)}\" href=\"data:image/png;base64,{i.Base64}\"/>\n");
                    break;
            }
        }

        return svg.Append("</svg>\n").ToString();
    }

    // ---- PostScript ---------------------------------------------------------------------------

    private static string PsText(string text)
    {
        var escaped = new StringBuilder();
        foreach (var c in text)
        {
            escaped.Append(c switch
            {
                '(' or ')' or '\\' => "\\" + c,
                < ' ' or > '~' => "?",
                _ => c.ToString(),
            });
        }

        return escaped.ToString();
    }

    /// <summary>Encapsulated PostScript of the scene (images are drawn as their frames).</summary>
    public static string PostScript(IReadOnlyList<ScenePrimitive> scene, (double X, double Y, double Width, double Height) bounds, string title)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var ps = new StringBuilder();
        ps.Append("%!PS-Adobe-3.0 EPSF-3.0\n")
            .Append(CultureInfo.InvariantCulture, $"%%BoundingBox: 0 0 {Math.Ceiling(bounds.Width)} {Math.Ceiling(bounds.Height)}\n")
            .Append("%%Title: ").Append(PsText(title)).Append("\n%%Creator: DUDE\n%%EndComments\n")
            .Append(CultureInfo.InvariantCulture, $"0 {N(bounds.Height)} translate 1 -1 scale {N(-bounds.X)} {N(-bounds.Y)} translate\n")
            .Append("/rectpath { /h exch def /w exch def /y exch def /x exch def x y moveto w 0 rlineto 0 h rlineto w neg 0 rlineto closepath } def\n")
            .Append("/ellipsepath { /h exch def /w exch def /y exch def /x exch def matrix currentmatrix x w 2 div add y h 2 div add translate w 2 div h 2 div scale newpath 0 0 1 0 360 arc closepath setmatrix } def\n");
        void Colour(string colour)
        {
            var (r, g, b) = Rgb(colour);
            ps.Append(CultureInfo.InvariantCulture, $"{N(r)} {N(g)} {N(b)} setrgbcolor\n");
        }

        void Paint(string? fill, string? stroke, string path, bool dashed = false)
        {
            if (fill is not null)
            {
                Colour(fill);
                ps.Append(path).Append(" fill\n");
            }

            if (stroke is not null)
            {
                Colour(stroke);
                ps.Append(dashed ? "[4 3] 0 setdash " : string.Empty).Append(path).Append(" stroke").Append(dashed ? " [] 0 setdash" : string.Empty).Append('\n');
            }
        }

        foreach (var p in scene)
        {
            switch (p)
            {
                case SceneRect r:
                    Paint(r.Fill, r.Stroke, $"newpath {N(r.X)} {N(r.Y)} {N(r.Width)} {N(r.Height)} rectpath", r.Dashed);
                    break;
                case SceneEllipse e:
                    Paint(e.Fill, e.Stroke, $"{N(e.X)} {N(e.Y)} {N(e.Width)} {N(e.Height)} ellipsepath");
                    break;
                case SceneLine l:
                    ps.Append(CultureInfo.InvariantCulture, $"{N(l.Width)} setlinewidth\n");
                    Paint(null, l.Stroke, "newpath " + string.Join(' ', l.Points.Select((pt, i) => $"{N(pt.X)} {N(pt.Y)} {(i == 0 ? "moveto" : "lineto")}")), l.Dashed);
                    ps.Append("1 setlinewidth\n");
                    break;
                case SceneText t:
                    Colour(t.Color);
                    ps.Append(t.Bold ? "/Helvetica-Bold" : "/Helvetica").Append(CultureInfo.InvariantCulture, $" findfont {N(t.Size)} scalefont setfont\n")
                        .Append(CultureInfo.InvariantCulture, $"gsave {N(t.X)} {N(t.Y + (t.Size * 0.85))} moveto 1 -1 scale ({PsText(t.Text)}) show grestore\n");
                    break;
            }
        }

        return ps.Append("showpage\n%%EOF\n").ToString();
    }

    // ---- PDF ------------------------------------------------------------------------------------

    /// <summary>A one-page PDF of the scene with the standard Helvetica fonts (images are drawn as their frames).</summary>
    public static byte[] Pdf(IReadOnlyList<ScenePrimitive> scene, (double X, double Y, double Width, double Height) bounds, string title)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var content = new StringBuilder();
        content.Append(CultureInfo.InvariantCulture, $"1 0 0 -1 {N(-bounds.X)} {N(bounds.Height + bounds.Y)} cm\n");
        void Colour(string colour, bool stroke)
        {
            var (r, g, b) = Rgb(colour);
            content.Append(CultureInfo.InvariantCulture, $"{N(r)} {N(g)} {N(b)} {(stroke ? "RG" : "rg")}\n");
        }

        void Paint(string? fill, string? stroke, string path, bool dashed = false)
        {
            if (fill is not null)
            {
                Colour(fill, false);
                content.Append(path).Append(" f\n");
            }

            if (stroke is not null)
            {
                Colour(stroke, true);
                content.Append(dashed ? "[4 3] 0 d " : string.Empty).Append(path).Append(" S").Append(dashed ? " [] 0 d" : string.Empty).Append('\n');
            }
        }

        static string Ellipse(SceneEllipse e)
        {
            const double k = 0.5523;
            var (cx, cy, rx, ry) = (e.X + (e.Width / 2), e.Y + (e.Height / 2), e.Width / 2, e.Height / 2);
            return $"{N(cx + rx)} {N(cy)} m {N(cx + rx)} {N(cy + (k * ry))} {N(cx + (k * rx))} {N(cy + ry)} {N(cx)} {N(cy + ry)} c "
                + $"{N(cx - (k * rx))} {N(cy + ry)} {N(cx - rx)} {N(cy + (k * ry))} {N(cx - rx)} {N(cy)} c "
                + $"{N(cx - rx)} {N(cy - (k * ry))} {N(cx - (k * rx))} {N(cy - ry)} {N(cx)} {N(cy - ry)} c "
                + $"{N(cx + (k * rx))} {N(cy - ry)} {N(cx + rx)} {N(cy - (k * ry))} {N(cx + rx)} {N(cy)} c h";
        }

        foreach (var p in scene)
        {
            switch (p)
            {
                case SceneRect r:
                    Paint(r.Fill, r.Stroke, $"{N(r.X)} {N(r.Y)} {N(r.Width)} {N(r.Height)} re", r.Dashed);
                    break;
                case SceneEllipse e:
                    Paint(e.Fill, e.Stroke, Ellipse(e));
                    break;
                case SceneLine l:
                    content.Append(CultureInfo.InvariantCulture, $"{N(l.Width)} w\n");
                    Paint(null, l.Stroke, string.Join(' ', l.Points.Select((pt, i) => $"{N(pt.X)} {N(pt.Y)} {(i == 0 ? "m" : "l")}")), l.Dashed);
                    content.Append("1 w\n");
                    break;
                case SceneText t:
                    Colour(t.Color, false);
                    content.Append(CultureInfo.InvariantCulture, $"BT /{(t.Bold ? "F2" : "F1")} {N(t.Size)} Tf 1 0 0 -1 {N(t.X)} {N(t.Y + (t.Size * 0.85))} Tm ({PsText(t.Text)}) Tj ET\n");
                    break;
            }
        }

        var stream = content.ToString();
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(bounds.Width)} {N(bounds.Height)}] /Contents 4 0 R /Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
            $"<< /Title ({PsText(title)}) /Producer (DUDE) >>",
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R /Info {objects.Length} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
