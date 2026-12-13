using System.Windows;
using System.Windows.Controls;
using PixelRect = System.Drawing.Rectangle;

namespace MonitorControl;

internal static class WindowLayouts
{
    public static readonly Dictionary<string, Rect[]> Presets = new()
    {
        ["Full screen"] = [new(0, 0, 1, 1)],
        ["Two columns"] = [new(0, 0, .5, 1), new(.5, 0, .5, 1)],
        ["Wide left"] = [new(0, 0, .762, 1), new(.762, 0, .238, 1)],
        ["Two rows"] = [new(0, 0, 1, .5), new(0, .5, 1, .5)],
        ["Large left"] = [new(0, 0, .7, 1), new(.7, 0, .3, .5), new(.7, .5, .3, .5)],
        ["Large right"] = [new(0, 0, .3, .5), new(0, .5, .3, .5), new(.3, 0, .7, 1)],
        ["Large top"] = [new(0, 0, 1, .6), new(0, .6, .5, .4), new(.5, .6, .5, .4)],
        ["Large bottom"] = [new(0, 0, .5, .4), new(.5, 0, .5, .4), new(0, .4, 1, .6)],
        ["Three columns"] = [new(0, 0, .33, 1), new(.33, 0, .33, 1), new(.66, 0, .34, 1)],
        ["Four corners"] = [new(0, 0, .5, .5), new(.5, 0, .5, .5), new(0, .5, .5, .5), new(.5, .5, .5, .5)],
        ["Wide center"] = [new(0, 0, .119, .5), new(0, .5, .119, .5), new(.119, 0, .7619, 1),
            new(.8809, 0, .1191, .5), new(.8809, .5, .1191, .5)],
        ["Balanced center"] = [new(0, 0, .16665, .5), new(0, .5, .16665, .5), new(.16665, 0, .6667, 1),
            new(.83335, 0, .16665, .5), new(.83335, .5, .16665, .5)]
    };

    public static readonly Dictionary<string, Rect[]> LegacyPresets = new()
    {
        ["Wide right"] = [new(0, 0, 1d/3, 1), new(1d/3, 0, 2d/3, 1)],
        ["Focus center"] = [new(0, 0, .25, 1), new(.25, 0, .5, 1), new(.75, 0, .25, 1)],
        ["Four columns"] = [new(0, 0, .25, 1), new(.25, 0, .25, 1), new(.5, 0, .25, 1), new(.75, 0, .25, 1)],
        ["Studio"] = [new(0, 0, .25, 1), new(.25, 0, .5, 1), new(.75, 0, .25, .5), new(.75, .5, .25, .5)],
    };

    public static bool TryGet(string name, out Rect[] zones) =>
        Presets.TryGetValue(name, out zones!) || LegacyPresets.TryGetValue(name, out zones!);

    public static PixelRect Place(Rect zone, PixelRect area) => PixelRect.FromLTRB(
        area.Left + (int)Math.Round(area.Width * zone.Left), area.Top + (int)Math.Round(area.Height * zone.Top),
        area.Left + (int)Math.Round(area.Width * zone.Right), area.Top + (int)Math.Round(area.Height * zone.Bottom));

}

internal sealed class LayoutDiagram(IReadOnlyList<Rect> zones) : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var zone = zones[i];
            InternalChildren[i].Measure(new Size(availableSize.Width * zone.Width, availableSize.Height * zone.Height));
        }
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        double X(double edge) => Math.Clamp(Math.Round(edge * finalSize.Width * dpi.DpiScaleX) / dpi.DpiScaleX, 0, finalSize.Width);
        double Y(double edge) => Math.Clamp(Math.Round(edge * finalSize.Height * dpi.DpiScaleY) / dpi.DpiScaleY, 0, finalSize.Height);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var zone = zones[i];
            InternalChildren[i].Arrange(new Rect(new Point(X(zone.Left), Y(zone.Top)), new Point(X(zone.Right), Y(zone.Bottom))));
        }
        return finalSize;
    }
}
