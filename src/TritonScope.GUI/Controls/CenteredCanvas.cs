using Avalonia;
using Avalonia.Controls;

namespace TritonScope.GUI.Controls;

/// <summary>
/// A canvas that puts the centre of each child at its Canvas.Left / Canvas.Top. The desktop
/// panel is laid out with it from measurements of the real scope's panel, where it is the
/// centres of knobs and keys that line up.
/// </summary>
public sealed class CenteredCanvas : Canvas
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            double x = GetLeft(child), y = GetTop(child);
            if (double.IsNaN(x))
                x = finalSize.Width / 2;
            if (double.IsNaN(y))
                y = finalSize.Height / 2;
            var size = child.DesiredSize;
            child.Arrange(new Rect(new Point(x - size.Width / 2, y - size.Height / 2), size));
        }
        return finalSize;
    }
}
