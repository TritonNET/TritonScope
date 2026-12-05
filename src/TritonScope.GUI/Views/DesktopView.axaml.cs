using Avalonia;
using Avalonia.Controls;

namespace TritonScope.GUI.Views;

public partial class DesktopView : UserControl
{
    /// <summary>The panel's own size, before the Viewbox scales it to the window. Measured from the layout: change it
    /// with the layout.</summary>
    public static readonly Size DesignSize = new(1324, 936);

    /// <summary>Below this scale the panel's text gets too small, and the phone layouts take over.</summary>
    public const double MinScale = 0.6;

    /// <summary>How much the panel is scaled to fit a window of the given size.</summary>
    public static double ScaleFor(Size window) =>
        System.Math.Min(window.Width / DesignSize.Width, window.Height / DesignSize.Height);

    public DesktopView()
    {
        InitializeComponent();
    }
}
