namespace TritonScope.GUI.Rendering;

/// <summary>
/// The scope's screen colours, measured from the 320 x 234 captures in Rigol's DS1000E User's Guide.
/// </summary>
public static class ScopePalette
{
    public const uint Background = 0xFF004242;   // teal outside the graticule
    public const uint Black = 0xFF000000;
    public const uint White = 0xFFFFFFFF;

    public const uint GridBright = 0xFF9C9C9C;   // grid and frame at the default brightness
    public const uint GridDim = 0xFF424242;
    public const uint FrameHighlight = 0xFF0084FE; // blue line under and right of the graticule

    public const uint Ch1 = 0xFFFFFF00;
    public const uint Ch1Label = 0xFFC6C600;
    public const uint Ch2 = 0xFF00FFFF;
    public const uint Ch2Label = 0xFF42C6C6;
    public const uint MathColor = 0xFFFE52FE;
    public const uint Ref = 0xFFFFFFFF;

    public const uint Orange = 0xFFFE8400;       // trigger markers and the trigger offset readout
    public const uint StatusGreen = 0xFF00FE00;  // T'D / STOP / WAIT / AUTO
    public const uint TimeText = 0xFFFEFEFE;     // "Time 200.0us" (one step off white on the scope)
    public const uint RigolText = 0xFF42C6C6;

    public const uint MemoryBar = 0xFF8C8C8C;    // the ~~~ pattern in the memory bar
    public const uint MemoryFrame = 0xFF7BB5B5;  // brackets and the visible-window frame
    public const uint MemoryWave = 0xFFDEF708;   // the pattern inside the visible window

    public const uint MenuTitle = 0xFF0852AD;
    public const uint MenuCellFill = 0xFF428484;
    public const uint MenuText = 0xFFDEFFFF;
    public const uint MenuValueText = 0xFF63B5B5;
    public const uint MenuNotch = 0xFF426B6B;
    public const uint BoxTop = 0xFFC6C6C6;       // bevel of the white value boxes

    public const uint CursorBlue = 0xFF4284FF;
}
