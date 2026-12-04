using System;
using Avalonia;

namespace TritonScope.GUI.Desktop;

internal sealed class Program
{
    // Don't use Avalonia, third-party APIs or anything that needs a SynchronizationContext
    // before AppMain is called: nothing is initialised yet.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Avalonia configuration; also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
