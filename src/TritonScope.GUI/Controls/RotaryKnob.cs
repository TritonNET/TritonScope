using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace TritonScope.GUI.Controls;

/// <summary>
/// One of the scope's white knobs, for the mouse. The real knobs are endless encoders that click
/// in steps, so this one does too:
/// <list type="bullet">
/// <item>scroll wheel over the knob: one step per notch (up = clockwise);</item>
/// <item>click and drag up or right: turns clockwise, a step every few pixels;</item>
/// <item>click without dragging: pushes the knob;</item>
/// <item>the ◀ ▶ arrows that appear on hover: one step per click, repeating while held.</item>
/// </list>
/// </summary>
public sealed class RotaryKnob : Control
{
    public static readonly StyledProperty<double> DiameterProperty =
        AvaloniaProperty.Register<RotaryKnob, double>(nameof(Diameter), 48);

    public static readonly StyledProperty<ICommand?> StepCommandProperty =
        AvaloniaProperty.Register<RotaryKnob, ICommand?>(nameof(StepCommand));

    public static readonly StyledProperty<ICommand?> PushCommandProperty =
        AvaloniaProperty.Register<RotaryKnob, ICommand?>(nameof(PushCommand));

    private const double ArrowZone = 15;      // room either side for the hover arrows
    private const double PixelsPerStep = 7;   // drag distance per step
    private const double DegreesPerStep = 15; // 24 clicks per turn

    private double _angle;
    private bool _hover, _pressed, _dragged;
    private Point _pressPoint, _lastPoint;
    private double _dragAcc;
    private int _arrowHeld;                   // -1 left, +1 right, 0 none
    private int _arrowHover;
    private readonly DispatcherTimer _repeat;

    static RotaryKnob()
    {
        AffectsMeasure<RotaryKnob>(DiameterProperty);
        AffectsRender<RotaryKnob>(DiameterProperty);
        FocusableProperty.OverrideDefaultValue<RotaryKnob>(true);
    }

    public RotaryKnob()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        _repeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _repeat.Tick += (_, _) =>
        {
            _repeat.Interval = TimeSpan.FromMilliseconds(70);
            if (_arrowHeld != 0)
                Step(_arrowHeld);
        };
    }

    public double Diameter
    {
        get => GetValue(DiameterProperty);
        set => SetValue(DiameterProperty, value);
    }

    public ICommand? StepCommand
    {
        get => GetValue(StepCommandProperty);
        set => SetValue(StepCommandProperty, value);
    }

    public ICommand? PushCommand
    {
        get => GetValue(PushCommandProperty);
        set => SetValue(PushCommandProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(Diameter + 2 * ArrowZone, Diameter + 4);

    private Point Center => new(Bounds.Width / 2, Diameter / 2);

    private void Step(int steps)
    {
        _angle = (_angle + steps * DegreesPerStep) % 360;
        if (StepCommand?.CanExecute(steps) == true)
            StepCommand.Execute(steps);
        ToolTip.SetIsOpen(this, ToolTip.GetTip(this) is not null);
        InvalidateVisual();
    }

    private int ArrowAt(Point p)
    {
        if (p.X < ArrowZone) return -1;
        if (p.X > Bounds.Width - ArrowZone) return 1;
        return 0;
    }

    // ------------------------------------------------------------------ input

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _hover = true;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = false;
        _arrowHover = 0;
        if (!_pressed)
            ToolTip.SetIsOpen(this, false);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        int steps = Math.Sign(e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X);
        if (steps != 0)
            Step(steps);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
        int arrow = ArrowAt(p);
        if (arrow != 0)
        {
            _arrowHeld = arrow;
            Step(arrow);
            _repeat.Interval = TimeSpan.FromMilliseconds(400);
            _repeat.Start();
            return;
        }
        _pressed = true;
        _dragged = false;
        _pressPoint = _lastPoint = p;
        _dragAcc = 0;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (!_pressed)
        {
            int a = ArrowAt(p);
            if (a != _arrowHover)
            {
                _arrowHover = a;
                InvalidateVisual();
            }
            return;
        }
        if (!_dragged && Point.Distance(p, _pressPoint) < 4)
            return;
        _dragged = true;
        // Up or right turns clockwise.
        _dragAcc += (p.X - _lastPoint.X) - (p.Y - _lastPoint.Y);
        _lastPoint = p;
        int steps = (int)(_dragAcc / PixelsPerStep);
        if (steps != 0)
        {
            _dragAcc -= steps * PixelsPerStep;
            Step(steps);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (_arrowHeld != 0)
        {
            _arrowHeld = 0;
            _repeat.Stop();
            return;
        }
        if (_pressed && !_dragged && PushCommand?.CanExecute(null) == true)
            PushCommand.Execute(null);
        _pressed = false;
        if (!_hover)
            ToolTip.SetIsOpen(this, false);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Right or Key.Up: Step(1); e.Handled = true; break;
            case Key.Left or Key.Down: Step(-1); e.Handled = true; break;
            case Key.Enter or Key.Space: PushCommand?.Execute(null); e.Handled = true; break;
        }
    }

    // ------------------------------------------------------------------ drawing

    private static readonly IBrush Shadow = new RadialGradientBrush
    {
        GradientStops = { new GradientStop(Color.FromArgb(90, 0, 0, 0), 0.55), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) },
    };

    private static readonly IBrush Skirt = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.3, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.7, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#FFFFFF"), 0), new GradientStop(Color.Parse("#E4E6E7"), 0.5), new GradientStop(Color.Parse("#B9BDC0"), 1) },
    };

    private static readonly IBrush Cap = new RadialGradientBrush
    {
        Center = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(0.38, 0.32, RelativeUnit.Relative),
        RadiusX = new RelativeScalar(0.75, RelativeUnit.Relative),
        RadiusY = new RelativeScalar(0.75, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#FFFFFF"), 0), new GradientStop(Color.Parse("#F1F2F3"), 0.45), new GradientStop(Color.Parse("#D2D5D8"), 1) },
    };

    private static readonly IBrush Dimple = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.2, 0.1, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.8, 0.9, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#C3C7CA"), 0), new GradientStop(Color.Parse("#E9EBEC"), 0.6), new GradientStop(Color.Parse("#FBFBFB"), 1) },
    };

    private static readonly IPen Rim = new Pen(new SolidColorBrush(Color.Parse("#8E9397")), 1);
    private static readonly IPen CapRim = new Pen(new SolidColorBrush(Color.Parse("#C4C8CB")), 0.8);
    private static readonly IPen Knurl = new Pen(new SolidColorBrush(Color.FromArgb(110, 120, 126, 132)), 1.1);
    private static readonly IPen DimpleRim = new Pen(new SolidColorBrush(Color.FromArgb(120, 150, 155, 160)), 0.8);
    private static readonly IBrush ArrowIdle = new SolidColorBrush(Color.FromArgb(110, 40, 64, 120));
    private static readonly IBrush ArrowHot = new SolidColorBrush(Color.FromArgb(235, 24, 52, 128));
    private static readonly IPen FocusPen = new Pen(new SolidColorBrush(Color.FromArgb(120, 40, 90, 200)), 1.5, new DashStyle([2, 2], 0));

    public override void Render(DrawingContext ctx)
    {
        var c = Center;
        double r = Diameter / 2 * (_pressed && !_dragged ? 0.96 : 1);

        ctx.DrawEllipse(Shadow, null, c + new Vector(0, 2.5), r + 3, r + 3);
        ctx.DrawEllipse(Skirt, Rim, c, r, r);

        // Knurling round the skirt turns with the knob.
        for (int i = 0; i < 30; i++)
        {
            double a = (_angle + i * 12) * Math.PI / 180;
            var dir = new Vector(Math.Sin(a), -Math.Cos(a));
            ctx.DrawLine(Knurl, c + dir * (r * 0.84), c + dir * (r * 0.97));
        }

        double rc = r * 0.8;
        ctx.DrawEllipse(Cap, CapRim, c, rc, rc);

        // The finger dimple, off centre, shows the knob turning.
        double da = (_angle - 35) * Math.PI / 180;
        var dc = c + new Vector(Math.Sin(da), -Math.Cos(da)) * (rc * 0.45);
        ctx.DrawEllipse(Dimple, DimpleRim, dc, rc * 0.3, rc * 0.3);

        if (IsFocused && IsKeyboardFocusWithin)
            ctx.DrawEllipse(null, FocusPen, c, r + 3, r + 3);

        if (_hover || _arrowHeld != 0)
        {
            DrawArrow(ctx, new Point(ArrowZone / 2 + 1, c.Y), -1, _arrowHover == -1 || _arrowHeld == -1);
            DrawArrow(ctx, new Point(Bounds.Width - ArrowZone / 2 - 1, c.Y), 1, _arrowHover == 1 || _arrowHeld == 1);
        }
    }

    private static void DrawArrow(DrawingContext ctx, Point at, int dir, bool hot)
    {
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(at + new Vector(dir * 5, 0), true);
            s.LineTo(at + new Vector(-dir * 4, -6));
            s.LineTo(at + new Vector(-dir * 4, 6));
            s.EndFigure(true);
        }
        ctx.DrawGeometry(hot ? ArrowHot : ArrowIdle, null, g);
    }
}
