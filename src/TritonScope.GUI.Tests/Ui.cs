using System;
using System.Threading;
using Avalonia;
using Avalonia.Headless;

namespace TritonScope.GUI.Tests;

/// <summary>Runs test code on the UI thread of a headless Avalonia app, which the view models need.</summary>
internal static class Ui
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(Ui));

    public static void Run(Action test) => Session.Dispatch(test, CancellationToken.None).GetAwaiter().GetResult();

    // Found by HeadlessUnitTestSession.StartNew.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
