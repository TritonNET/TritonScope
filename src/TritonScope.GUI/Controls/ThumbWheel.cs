using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace TritonScope.GUI.Controls;

/// <summary>
/// A knob for fingers: a ridged wheel seen edge-on that you swipe left or right. It clicks in
/// steps like the scope's encoders (swipe right = clockwise), and a fling keeps it spinning
/// for a moment. Holding still and lifting the finger does nothing, so a stray touch doesn't
/// change a setting.
/// </summary>
public sealed class ThumbWheel : Control
{
    public static readonly StyledProperty<ICommand?> StepCommandProperty =
        AvaloniaProperty.Register<ThumbWheel, ICommand?>(nameof(StepCommand));

    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<ThumbWheel, IBrush?>(nameof(Accent), Brushes.Orange);

    public static readonly StyledProperty<bool> FlatProperty =
        AvaloniaProperty.Register<ThumbWheel, bool>(nameof(Flat));

    private const double DipPerStep = 14;      // finger travel per step
    private const double RidgeDegrees = 12;

    private double _offset;                     // wheel rotation in steps (fractional while moving)
    private double _acc;
    private bool _down;
    private Point _last;
    private ulong _lastTime;
    private double _velocity;                   // steps per second
    private readonly DispatcherTimer _fling;

    static ThumbWheel()
    {
        AffectsRender<ThumbWheel>(AccentProperty, FlatProperty);
    }

    public ThumbWheel()
    {
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        _fling = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => FlingTick());
    }

    public ICommand? StepCommand
    {
        get => GetValue(StepCommandProperty);
        set => SetValue(StepCommandProperty, value);
    }

    /// <summary>Colour of the centre marks (the channel or section colour).</summary>
    public IBrush? Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    /// <summary>
    /// Just the ridges, faint and with no body, for a wheel drawn behind a value on the dark panel.
    /// </summary>
    public bool Flat
    {
        get => GetValue(FlatProperty);
        set => SetValue(FlatProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 220 : availableSize.Width, Math.Min(46, availableSize.Height));

    private void Move(double steps)
    {
        _offset += steps;
        _acc += steps;
        int whole = (int)_acc;
        if (whole != 0)
        {
            _acc -= whole;
            if (StepCommand?.CanExecute(whole) == true)
                StepCommand.Execute(whole);
        }
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _fling.Stop();
        _down = true;
        _last = e.GetPosition(this);
        _lastTime = e.Timestamp;
        _velocity = 0;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_down)
            return;
        var p = e.GetPosition(this);
        double steps = (p.X - _last.X) / DipPerStep;
        double dt = Math.Max(1, e.Timestamp - _lastTime) / 1000.0;
        _velocity = _velocity * 0.5 + steps / dt * 0.5;
        _last = p;
        _lastTime = e.Timestamp;
        Move(steps);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _down = false;
        e.Pointer.Capture(null);
        if (Math.Abs(_velocity) > 6 && e.Timestamp - _lastTime < 80)
            _fling.Start();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Move(Math.Sign(e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X));
        e.Handled = true;
    }

    private void FlingTick()
    {
        _velocity *= 0.92;
        if (Math.Abs(_velocity) < 2)
        {
            _fling.Stop();
            return;
        }
        Move(_velocity * 0.016);
    }

    // ------------------------------------------------------------------ drawing

    private static readonly IBrush Body = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#9EA3A8"), 0),
            new GradientStop(Color.Parse("#E6E8EA"), 0.25),
            new GradientStop(Color.Parse("#FBFBFC"), 0.5),
            new GradientStop(Color.Parse("#E6E8EA"), 0.75),
            new GradientStop(Color.Parse("#9EA3A8"), 1),
        },
    };

    private static readonly IBrush Sheen = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(70, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.45),
            new GradientStop(Color.FromArgb(50, 0, 0, 0), 1),
        },
    };

    private static readonly IPen Outline = new Pen(new SolidColorBrush(Color.Parse("#7F858B")), 1);

    public override void Render(DrawingContext ctx)
    {
        if (Flat)
        {
            RenderFlat(ctx);
            return;
        }
        var rect = new Rect(Bounds.Size).Deflate(new Thickness(1, 3));
        double cx = rect.Center.X, radius = rect.Width / 2;
        var clip = new RoundedRect(rect, 8);

        using (ctx.PushClip(clip))
        {
            ctx.DrawRectangle(Body, null, rect);
            // Ridges: equally spaced round the wheel, squeezed together towards the edges.
            double phase = _offset * RidgeDegrees % RidgeDegrees;
            for (double a = -90 - RidgeDegrees + phase; a <= 90 + RidgeDegrees; a += RidgeDegrees)
            {
                if (a <= -88 || a >= 88)
                    continue;
                double rad = a * Math.PI / 180;
                double x = cx + Math.Sin(rad) * radius;
                double depth = Math.Cos(rad);
                var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(40 + 110 * depth), 70, 76, 84)), 1 + 2.2 * depth);
                ctx.DrawLine(pen, new Point(x, rect.Top + 5), new Point(x, rect.Bottom - 5));
                var hi = new Pen(new SolidColorBrush(Color.FromArgb((byte)(120 * depth), 255, 255, 255)), 1);
                ctx.DrawLine(hi, new Point(x + 1.6 * depth + 0.5, rect.Top + 5), new Point(x + 1.6 * depth + 0.5, rect.Bottom - 5));
            }
            ctx.DrawRectangle(Sheen, null, rect);
        }
        ctx.DrawRectangle(null, Outline, clip);

        // Centre marks above and below, in the accent colour.
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(new Point(cx - 5, rect.Top), true);
            s.LineTo(new Point(cx + 5, rect.Top));
            s.LineTo(new Point(cx, rect.Top + 6));
            s.EndFigure(true);
            s.BeginFigure(new Point(cx - 5, rect.Bottom), true);
            s.LineTo(new Point(cx + 5, rect.Bottom));
            s.LineTo(new Point(cx, rect.Bottom - 6));
            s.EndFigure(true);
        }
        ctx.DrawGeometry(Accent, null, g);
    }

    private void RenderFlat(DrawingContext ctx)
    {
        var rect = new Rect(Bounds.Size);
        ctx.DrawRectangle(Brushes.Transparent, null, rect);       // the whole area takes the swipe
        double cx = rect.Center.X, radius = rect.Width / 2;
        double phase = _offset * RidgeDegrees % RidgeDegrees;
        for (double a = -90 - RidgeDegrees + phase; a <= 90 + RidgeDegrees; a += RidgeDegrees)
        {
            if (a <= -84 || a >= 84)
                continue;
            double rad = a * Math.PI / 180;
            double x = cx + Math.Sin(rad) * radius;
            double depth = Math.Cos(rad);
            // Faint in the middle, where the value is written, and clearer towards the ends.
            double side = Math.Abs(Math.Sin(rad));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(6 + 70 * side * side), 200, 210, 222)), 1 + 1.2 * depth);
            ctx.DrawLine(pen, new Point(x, rect.Top + 8), new Point(x, rect.Bottom - 8));
        }
    }
}
