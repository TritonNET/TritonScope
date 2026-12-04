using System;
using System.IO;
using Avalonia.Platform;

namespace TritonScope.GUI.Rendering;

/// <summary>The scope's bitmap fonts and small icons, loaded once from the app's assets.</summary>
public sealed class ScopeAssets
{
    private const string Base = "avares://TritonScope.GUI/Assets/Fonts/";

    private static readonly Lazy<ScopeAssets> _shared = new(() => new ScopeAssets());

    public static ScopeAssets Shared => _shared.Value;

    private ScopeAssets()
    {
        StatusFont = BitmapFont.Parse(Open("ds1000e-status.font"));
        MenuFont = BitmapFont.Parse(Open("ds1000e-menu.font"));
        Icons = IconSet.Parse(Open("ds1000e-icons.icons"));
    }

    public BitmapFont StatusFont { get; }
    public BitmapFont MenuFont { get; }
    public IconSet Icons { get; }

    public PixelIcon? Icon(string name) => Icons.Get(name);

    private static StreamReader Open(string file) => new(AssetLoader.Open(new Uri(Base + file)));
}
