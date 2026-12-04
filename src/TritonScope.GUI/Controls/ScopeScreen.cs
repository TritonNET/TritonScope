using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TritonScope.GUI.Rendering;
using TritonScope.GUI.ViewModels;

namespace TritonScope.GUI.Controls;

/// <summary>
/// The scope's 320 x 234 screen, drawn pixel for pixel and enlarged to fill the space it is given,
/// keeping its shape. When the enlargement comes to a whole number of device pixels per LCD pixel
/// the pixels are drawn as hard squares; otherwise the LCD is first enlarged by the next whole
/// number with hard edges and then reduced smoothly, so pixels stay crisp with only a hair of
/// softening. Tapping a menu cell presses its soft key; dragging on the graticule moves the
/// selected trace (up/down) or the trigger point (sideways).
/// </summary>
public sealed class ScopeScreen : Control
{
    public static readonly StyledProperty<VmScope?> ScopeProperty =
        AvaloniaProperty.Register<ScopeScreen, VmScope?>(nameof(Scope));

    /// <summary>Layout units per LCD pixel when nothing limits the size (inside a Viewbox, say).</summary>
    public static readonly StyledProperty<double> NaturalScaleProperty =
        AvaloniaProperty.Register<ScopeScreen, double>(nameof(NaturalScale), 2.0);

    private readonly PixelCanvas _canvas = new(ScreenRenderer.Width, ScreenRenderer.Height);
    private readonly ScreenRenderer _renderer = new(ScopeAssets.Shared);
    private WriteableBitmap? _bitmap;
    private RenderTargetBitmap? _upscaled;
    private VmScope? _subscribed;
    private Point? _dragStart;
    private Point _dragLast;
    private double _dragAccX, _dragAccY;
    private bool _dragging;
    private int _hoverCell = -1;              // menu cell under the mouse, outlined so it reads as a button

    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly IPen HoverPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 1.5);

    static ScopeScreen()
    {
        AffectsMeasure<ScopeScreen>(NaturalScaleProperty);
        ClipToBoundsProperty.OverrideDefaultValue<ScopeScreen>(true);
    }

    public ScopeScreen()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        Cursor = ArrowCursor;
    }

    public VmScope? Scope
    {
        get => GetValue(ScopeProperty);
        set => SetValue(ScopeProperty, value);
    }

    public double NaturalScale
    {
        get => GetValue(NaturalScaleProperty);
        set => SetValue(NaturalScaleProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ScopeProperty)
        {
            if (_subscribed is not null)
                _subscribed.DisplayChanged -= OnDisplayChanged;
            _subscribed = Scope;
            if (_subscribed is not null)
                _subscribed.DisplayChanged += OnDisplayChanged;
            InvalidateVisual();
        }
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override Size MeasureOverride(Size availableSize)
    {
        double kw = availableSize.Width / ScreenRenderer.Width;
        double kh = availableSize.Height / ScreenRenderer.Height;
        double k = Math.Min(kw, kh);
        if (double.IsInfinity(k))
            k = NaturalScale;
        return new Size(ScreenRenderer.Width * k, ScreenRenderer.Height * k);
    }

    /// <summary>Where the LCD sits in the control: as large as fits, centred.</summary>
    private Rect LcdRect()
    {
        double k = Math.Min(Bounds.Width / ScreenRenderer.Width, Bounds.Height / ScreenRenderer.Height);
        var size = new Size(ScreenRenderer.Width * k, ScreenRenderer.Height * k);
        return new Rect(new Point((Bounds.Width - size.Width) / 2, (Bounds.Height - size.Height) / 2), size);
    }

    /// <summary>Device pixels per layout unit here, counting the window's scaling and any scaling ancestors.</summary>
    private double DeviceScale()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null)
            return 1;
        double s = top.RenderScaling;
        if (this.TransformToVisual(top) is Matrix m)
            s *= Math.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        return s;
    }

    public override void Render(DrawingContext context)
    {
        if (Scope is null)
            return;
        _renderer.Render(Scope, _canvas);
        _bitmap ??= new WriteableBitmap(new PixelSize(ScreenRenderer.Width, ScreenRenderer.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = _bitmap.Lock())
            _canvas.CopyTo(fb.Address, fb.RowBytes);

        var dest = LcdRect();
        var lcd = new Rect(0, 0, ScreenRenderer.Width, ScreenRenderer.Height);
        double scale = dest.Width / ScreenRenderer.Width * DeviceScale();   // device pixels per LCD pixel

        if (Math.Abs(scale - Math.Round(scale)) < 0.01)
        {
            context.DrawImage(_bitmap, lcd, dest);
            DrawHover(context, dest);
            return;
        }

        // Fractional: hard-edged enlargement to the next whole multiple, then a smooth reduction.
        int k = Math.Max(1, (int)Math.Ceiling(scale));
        var big = new PixelSize(ScreenRenderer.Width * k, ScreenRenderer.Height * k);
        if (_upscaled is null || _upscaled.PixelSize != big)
        {
            _upscaled?.Dispose();
            _upscaled = new RenderTargetBitmap(big);
        }
        using (var dc = _upscaled.CreateDrawingContext())
        using (dc.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            dc.DrawImage(_bitmap, lcd, new Rect(0, 0, big.Width, big.Height));
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            context.DrawImage(_upscaled, new Rect(0, 0, big.Width, big.Height), dest);
        DrawHover(context, dest);
    }

    /// <summary>Outlines the menu cell under the mouse: clicking a cell presses its soft key.</summary>
    private void DrawHover(DrawingContext context, Rect dest)
    {
        if (_hoverCell < 0 || Scope is not { MenuVisible: true })
            return;
        double k = dest.Width / ScreenRenderer.Width;
        int top = ScreenRenderer.MenuCellTop + _hoverCell * ScreenRenderer.MenuCellPitch;
        var cell = new Rect(dest.X + (ScreenRenderer.MenuLeft - 1) * k, dest.Y + (top - 1) * k,
            (ScreenRenderer.MenuRight - ScreenRenderer.MenuLeft + 3) * k, (ScreenRenderer.MenuCellHeight + 2) * k);
        context.DrawRectangle(null, HoverPen, cell.Deflate(0.75), 3 * k, 3 * k);
    }

    private void SetHover(int cell)
    {
        if (cell == _hoverCell)
            return;
        _hoverCell = cell;
        Cursor = cell >= 0 ? HandCursor : ArrowCursor;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(-1);
    }

    /// <summary>Converts a point on the control to an LCD pixel.</summary>
    private (int X, int Y) ToScreen(Point p)
    {
        var r = LcdRect();
        double k = r.Width / ScreenRenderer.Width;
        return ((int)Math.Floor((p.X - r.X) / k), (int)Math.Floor((p.Y - r.Y) / k));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragStart = _dragLast = e.GetPosition(this);
        _dragAccX = _dragAccY = 0;
        _dragging = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragStart is null && Scope is not null)
        {
            var (hx, hy) = ToScreen(e.GetPosition(this));
            SetHover(Scope.MenuVisible ? ScreenRenderer.MenuCellAt(hx, hy) : -1);
        }
        if (_dragStart is not Point start || Scope is null)
            return;
        var p = e.GetPosition(this);
        if (!_dragging && Point.Distance(p, start) < 6)
            return;
        _dragging = true;

        // One LCD pixel of movement = one knob step, as the position knobs move traces a pixel per click.
        double px = LcdRect().Width / ScreenRenderer.Width;
        _dragAccX += (p.X - _dragLast.X) / px;
        _dragAccY += (p.Y - _dragLast.Y) / px;
        _dragLast = p;
        int sy = (int)_dragAccY, sx = (int)_dragAccX;
        if (Math.Abs(p.Y - start.Y) >= Math.Abs(p.X - start.X))
        {
            if (sy != 0) { Scope.VerticalPositionCommand.Execute(-sy); _dragAccY -= sy; }
            _dragAccX = 0;
        }
        else
        {
            if (sx != 0) { Scope.HorizontalPositionCommand.Execute(sx); _dragAccX -= sx; }
            _dragAccY = 0;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is Point start && !_dragging && Scope is not null)
        {
            var (x, y) = ToScreen(start);
            int cell = Scope.MenuVisible ? ScreenRenderer.MenuCellAt(x, y) : -1;
            if (cell >= 0)
                Scope.SoftKey(cell);
        }
        _dragStart = null;
        _dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Scope is null)
            return;
        int steps = Math.Sign(e.Delta.Y);
        if (steps == 0)
            return;
        // Ctrl+wheel: volts/div of the selected trace. Shift+wheel: time/div.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            Scope.VerticalScaleCommand.Execute(steps);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            Scope.HorizontalScaleCommand.Execute(steps);
        else
            return;
        e.Handled = true;
    }
}
