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
        ["Large right"] = [new(.3, 0, .7, 1), new(0, 0, .3, .5), new(0, .5, .3, .5)],
        ["Large top"] = [new(0, 0, 1, .6), new(0, .6, .5, .4), new(.5, .6, .5, .4)],
        ["Large bottom"] = [new(0, 0, .5, .4), new(.5, 0, .5, .4), new(0, .4, 1, .6)],
        ["Three columns"] = [new(0, 0, .33, 1), new(.33, 0, .33, 1), new(.66, 0, .34, 1)],
        ["Four corners"] = [new(0, 0, .5, .5), new(.5, 0, .5, .5), new(0, .5, .5, .5), new(.5, .5, .5, .5)],
        ["Wide center"] = [new(0, 0, .119, .5), new(0, .5, .119, .5), new(.119, 0, .7619, 1),
            new(.8809, 0, .119, .5), new(.8809, .5, .119, .5)],
        ["Balanced center"] = [new(0, 0, .16665, .5), new(0, .5, .16665, .5), new(.16665, 0, .6667, 1),
            new(.83335, 0, .16665, .5), new(.83335, .5, .16665, .5)]
    };

    public static PixelRect Place(Rect zone, PixelRect area) => PixelRect.FromLTRB(
        area.Left + (int)(area.Width * zone.Left), area.Top + (int)(area.Height * zone.Top),
        area.Left + (int)(area.Width * zone.Right), area.Top + (int)(area.Height * zone.Bottom));

}

internal sealed class LayoutDiagram(IReadOnlyList<Rect> zones) : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren)
            child.Measure(availableSize);
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            var zone = zones[index];
            InternalChildren[index].Arrange(new Rect(zone.X * finalSize.Width, zone.Y * finalSize.Height,
                zone.Width * finalSize.Width, zone.Height * finalSize.Height));
        }
        return finalSize;
    }
}
