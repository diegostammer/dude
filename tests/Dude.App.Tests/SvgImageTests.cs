using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Dude.App.Controls;
using Shouldly;

namespace Dude.App.Tests;

public sealed class SvgImageTests
{
    [AvaloniaFact]
    public void Svg_documents_are_recognised_by_their_start()
    {
        SvgImage.IsSvg("  <svg/>").ShouldBeTrue();
        SvgImage.IsSvg("<?xml version=\"1.0\"?>\n<svg/>").ShouldBeTrue();
        SvgImage.IsSvg("<?xml version=\"1.0\"?><r/>").ShouldBeFalse();
        SvgImage.IsSvg("<svg/>"u8.ToArray()).ShouldBeTrue();
        SvgImage.IsSvg("plain").ShouldBeFalse();
        SvgImage.IsSvg(42).ShouldBeFalse();
        SvgImage.IsSvg(null).ShouldBeFalse();
    }

    [AvaloniaFact]
    public void Shapes_groups_transforms_and_colours_are_drawn()
    {
        SvgImage.Load("<svg").ShouldBeNull();
        SvgImage.Load("<html/>").ShouldBeNull();
        var image = SvgImage.Load("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:x="urn:other" viewBox="0 0 100 50" fill="blue">
              <rect x="1" y="2" width="30" height="20" rx="3" />
              <rect width="5px" height="5" rx="1" ry="2" style="fill: none; stroke: red; stroke-width: 2; bad" />
              <circle cx="50" cy="25" r="10" stroke="green" stroke-width="3" />
              <ellipse cx="50" cy="25" rx="10" ry="5" fill="not a colour" />
              <line x1="0" y1="0" x2="100" y2="50" stroke="#000" />
              <polyline points="0,0 10,10 20,0" />
              <polygon points="0 0 10 10 20 0" />
              <path d="M 0 0 L 10 10 Z" transform="translate(5)" />
              <path d="not a path" />
              <text x="1" y="1">ignored</text>
              <x:rect width="9" height="9" />
              <g transform="translate(10, 20) scale(2) scale(1, 3) rotate(45) matrix(1 0 0 1 2 3) skewX(5) odd">
                <rect width="1" height="1" />
              </g>
              <g><circle r="1" /></g>
            </svg>
            """).ShouldNotBeNull();
        var group = (DrawingGroup)image.Drawing!;
        group.ClipGeometry!.Bounds.Width.ShouldBe(100);
        group.Children.Count.ShouldBe(10); // the shapes and the two groups; bad path, text and foreign elements left out
        var rect = (GeometryDrawing)group.Children[0];
        rect.Geometry!.Bounds.ShouldBe(new Avalonia.Rect(1, 2, 30, 20));
        ((ISolidColorBrush)rect.Brush!).Color.ShouldBe(Colors.Blue);
        var outlined = (GeometryDrawing)group.Children[1];
        outlined.Brush.ShouldBeNull();
        (((ISolidColorBrush)outlined.Pen!.Brush!).Color, outlined.Pen.Thickness).ShouldBe((Colors.Red, 2d));
        ((GeometryDrawing)group.Children[2]).Pen!.Thickness.ShouldBe(3);
        ((GeometryDrawing)group.Children[3]).Brush.ShouldBeNull();
        ((GeometryDrawing)group.Children[7]).Geometry!.Transform.ShouldNotBeNull();
        var moved = (DrawingGroup)group.Children[8];
        moved.Transform!.Value.M31.ShouldBe(8.5858, 0.001); // translate(10, 20) after the inner steps
        ((DrawingGroup)group.Children[9]).Transform.ShouldBeNull();
        SvgImage.Load("<svg><rect width=\"1\" height=\"1\"/></svg>")!.Drawing.ShouldBeOfType<DrawingGroup>().ClipGeometry.ShouldBeNull();
    }

    [AvaloniaFact]
    public void Shapes_without_their_data_and_transforms_without_numbers_draw_plainly()
    {
        var image = SvgImage.Load("""
            <svg xmlns="http://www.w3.org/2000/svg">
              <path />
              <polyline />
              <g transform="translate() scale() rotate() matrix(1 2 3) other(1)"><rect width="1" height="1" /></g>
            </svg>
            """).ShouldNotBeNull();
        var group = (DrawingGroup)image.Drawing!;
        ((DrawingGroup)group.Children[^1]).Transform!.Value.ShouldBe(Avalonia.Matrix.Identity);

        // A word among the numbers is skipped: the rectangle takes the numbers around it.
        var skipped = SvgImage.Load("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 wide 10 10"><rect width="4" height="4" /></svg>""").ShouldNotBeNull();
        ((RectangleGeometry)((DrawingGroup)skipped.Drawing!).ClipGeometry!).Rect.ShouldBe(new Avalonia.Rect(0, 0, 10, 10));
    }
}
