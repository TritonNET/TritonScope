using System;
using Avalonia;
using Avalonia.Controls;
using TritonScope.GUI.ViewModels;

namespace TritonScope.GUI.Views;

public partial class MainWindow : Window
{
    /// <summary>Room left around the window on the screen, and for its title bar.</summary>
    private const double ScreenShare = 0.94, TitleBar = 32;

    public MainWindow()
    {
        InitializeComponent();
        FitToScreen();
    }

    /// <summary>
    /// Opens the window in the panel's shape, at its full size if the screen has room and smaller if not. A window
    /// bigger than the screen opens with its title bar and edges off screen, where it can't be moved or resized.
    /// </summary>
    private void FitToScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        Size room = screen is null
            ? DesktopView.DesignSize
            : new Size(screen.WorkingArea.Width / screen.Scaling * ScreenShare,
                       screen.WorkingArea.Height / screen.Scaling * ScreenShare - TitleBar);
        Size size = Fit(DesktopView.DesignSize, room);
        Width = size.Width;
        Height = size.Height;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Give the scope its keys back: in remote mode it ignores its own front panel.
        if (DataContext is VmScope { IsLive: true } scope)
            scope.DisconnectAsync().Wait(TimeSpan.FromSeconds(3));
        base.OnClosing(e);
    }

    /// <summary>The design size scaled down, keeping its shape, until it fits the room; never scaled up.</summary>
    internal static Size Fit(Size design, Size room)
    {
        double scale = Math.Min(1, Math.Min(room.Width / design.Width, room.Height / design.Height));
        return new Size(Math.Floor(design.Width * scale), Math.Floor(design.Height * scale));
    }
}
