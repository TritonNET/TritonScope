using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TritonScope.GUI.Controls;

/// <summary>A BNC input socket, drawn for the look of the panel (not interactive).</summary>
public sealed class BncConnector : Control
{
    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<BncConnector, double>(nameof(Size), 40);

    static BncConnector() => AffectsMeasure<BncConnector>(SizeProperty);

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize) => new(Size, Size);

    private static readonly IBrush Nut = new RadialGradientBrush
    {
        Center = new RelativePoint(0.4, 0.35, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(0.4, 0.35, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#F4F5F6"), 0), new GradientStop(Color.Parse("#B7BCC1"), 0.7), new GradientStop(Color.Parse("#80868C"), 1) },
    };

    private static readonly IBrush Barrel = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#DADDE0"), 0), new GradientStop(Color.Parse("#8C9298"), 1) },
    };

    private static readonly IBrush Insulator = new SolidColorBrush(Color.Parse("#E9E3D0"));
    private static readonly IBrush Pin = new SolidColorBrush(Color.Parse("#C9A24A"));
    private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.Parse("#6B7177")), 1);

    public override void Render(DrawingContext ctx)
    {
        var c = new Point(Size / 2, Size / 2);
        double r = Size / 2 - 1;
        ctx.DrawEllipse(Nut, Edge, c, r, r);
        ctx.DrawEllipse(Barrel, Edge, c, r * 0.68, r * 0.68);
        ctx.DrawEllipse(Insulator, Edge, c, r * 0.42, r * 0.42);
        ctx.DrawEllipse(Pin, null, c, r * 0.13, r * 0.13);
        // The two bayonet studs.
        ctx.DrawEllipse(Barrel, Edge, c + new Vector(-r * 0.74, 0), r * 0.1, r * 0.1);
        ctx.DrawEllipse(Barrel, Edge, c + new Vector(r * 0.74, 0), r * 0.1, r * 0.1);
    }
}
