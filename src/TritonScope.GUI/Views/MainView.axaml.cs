using Avalonia;
using Avalonia.Controls;

namespace TritonScope.GUI.Views;

/// <summary>
/// Chooses the layout by the space available, not by the platform: the full front panel when
/// there is room for it (desktop windows, big tablets), otherwise the phone layout for the
/// orientation. Resizing a desktop window small shows the phone layouts too.
/// </summary>
public partial class MainView : UserControl
{
    /// <summary>Below this size (in layout units) the full panel no longer fits.</summary>
    public const double PanelMinWidth = 1100, PanelMinHeight = 600;

    private DesktopView? _desktop;
    private DesktopPanelView? _classic;
    private PhoneLandscapeView? _landscape;
    private PhonePortraitView? _portrait;

    public MainView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Forces one layout (used by the screenshot tool): "panel", "classic" (the photo-real panel),
    /// "landscape" or "portrait"; null picks by size.
    /// </summary>
    public string? ForcedLayout { get; set; }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Choose(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Choose(availableSize);
        return base.MeasureOverride(availableSize);
    }

    private void Choose(Size size)
    {
        if (double.IsInfinity(size.Width) || double.IsInfinity(size.Height) || size.Width == 0)
            return;
        string layout = ForcedLayout ?? (size.Width >= PanelMinWidth && size.Height >= PanelMinHeight
            ? "panel"
            : size.Width > size.Height ? "landscape" : "portrait");

        Control view = layout switch
        {
            "panel" => _desktop ??= new DesktopView(),
            "classic" => _classic ??= new DesktopPanelView(),
            "landscape" => _landscape ??= new PhoneLandscapeView(),
            _ => _portrait ??= new PhonePortraitView(),
        };
        if (!ReferenceEquals(Host.Content, view))
            Host.Content = view;
    }
}
