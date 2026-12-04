using Android.App;
using Android.Content.PM;
using Avalonia.Android;

namespace TritonScope.GUI.Android;

[Activity(
    Label = "TritonScope",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
}
