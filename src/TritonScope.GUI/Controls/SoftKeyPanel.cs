using System;
using Avalonia;
using Avalonia.Controls;
using TritonScope.GUI.Rendering;

namespace TritonScope.GUI.Controls;

/// <summary>
/// Lines up the five soft keys with the five menu cells on the screen next to it. The panel is
/// expected to be exactly as tall as the screen; each child gets the height of a menu cell.
/// </summary>
public sealed class SoftKeyPanel : Panel
{
    public static readonly StyledProperty<double> KeyHeightFractionProperty =
        AvaloniaProperty.Register<SoftKeyPanel, double>(nameof(KeyHeightFraction), 0.8);

    /// <summary>How much of a menu cell's height each key fills.</summary>
    public double KeyHeightFraction
    {
        get => GetValue(KeyHeightFractionProperty);
        set => SetValue(KeyHeightFractionProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            w = Math.Max(w, child.DesiredSize.Width);
        }
        return new Size(w, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double scale = finalSize.Height / ScreenRenderer.Height;
        for (int i = 0; i < Children.Count && i < 5; i++)
        {
            double top = (ScreenRenderer.MenuCellTop + i * ScreenRenderer.MenuCellPitch) * scale;
            double cell = ScreenRenderer.MenuCellHeight * scale;
            double h = cell * KeyHeightFraction;
            Children[i].Arrange(new Rect(0, top + (cell - h) / 2, finalSize.Width, h));
        }
        return finalSize;
    }
}
