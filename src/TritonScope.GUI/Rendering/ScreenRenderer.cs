using System;
using TritonScope.GUI.ViewModels;
using static TritonScope.GUI.Rendering.ScopePalette;

namespace TritonScope.GUI.Rendering;

/// <summary>
/// Draws the DS1000E's 320 x 234 screen. Every position below was measured from the screen
/// captures in Rigol's DS1000E User's Guide.
/// </summary>
public sealed class ScreenRenderer
{
    public const int Width = 320;
    public const int Height = 234;

    // Graticule: 12 x 8 divisions of 25 px. The frame lines are on these rows/columns.
    public const int Left = 12, Top = 15, Right = 312, Bottom = 215;
    public const int CenterX = 162, CenterY = 115, Div = 25;

    // Menu panel.
    public const int MenuLeft = 262, MenuRight = 316;
    // Most of the manual's captures put the title bar on rows 1-14 and the cells at 16 + 41n
    // (a few, such as o00142, sit one row lower).
    public const int MenuTitleTop = 1, MenuTitleBottom = 14;
    public const int MenuCellTop = 16, MenuCellHeight = 40, MenuCellPitch = 41;
    /// <summary>The menu panel covers the graticule from this column to the right edge.</summary>
    public const int MenuPanelLeft = 260;

    // Text baselines (the first row below capitals and digits).
    private const int TopBarBaseline = 11;
    private const int BottomBarBaseline = 229;

    private readonly ScopeAssets _assets;

    public ScreenRenderer(ScopeAssets assets) => _assets = assets;

    private BitmapFont Status => _assets.StatusFont;
    private BitmapFont MenuFont => _assets.MenuFont;

    public void Render(VmScope scope, PixelCanvas c)
    {
        c.ResetClip();
        c.Clear(Background);
        DrawGraticule(scope, c);
        DrawTraces(scope, c);
        DrawMarkers(scope, c);
        DrawOverlay(scope, c);
        DrawTopBar(scope, c);
        DrawBottomBar(scope, c);
        if (scope.MenuVisible && scope.CurrentMenu is { } menu)
            DrawMenu(menu, c);
    }

    /// <summary>Which soft key (0..4) a screen pixel falls on, or -1.</summary>
    public static int MenuCellAt(int x, int y)
    {
        if (x < MenuLeft - 2 || x > Width - 1)
            return -1;
        int i = (y - MenuCellTop) / MenuCellPitch;
        return y >= MenuCellTop && i is >= 0 and < 5 ? i : -1;
    }

    // ------------------------------------------------------------------ graticule

    private static void DrawGraticule(VmScope scope, PixelCanvas c)
    {
        uint g = scope.GridBrightness >= 30 ? GridBright : GridDim;

        // Black down to the row of the blue line, which starts one pixel in (o00224 row 216).
        c.Fill(Left - 1, Top - 1, Right, Bottom + 1, Black);
        // Frame: grey on all four sides, a blue line under and to the right.
        c.HLine(Left, Right, Top, g);
        c.HLine(Left, Right, Bottom, g);
        c.VLine(Left, Top, Bottom, g);
        c.VLine(Right, Top, Bottom, g);
        c.HLine(Left, Right + 1, Bottom + 1, FrameHighlight);
        c.VLine(Right + 1, Top, Bottom + 1, FrameHighlight);

        // Ticks every 5 px along the inside of the frame; 2 px long at the division lines.
        for (int x = Left + 5; x < Right; x += 5)
        {
            bool major = (x - Left) % Div == 0;
            c.Set(x, Top + 1, g);
            c.Set(x, Bottom - 1, g);
            if (major)
            {
                c.Set(x, Top + 2, g);
                c.Set(x, Bottom - 2, g);
            }
        }
        for (int y = Top + 5; y < Bottom; y += 5)
        {
            bool major = (y - Top) % Div == 0;
            c.Set(Left + 1, y, g);
            c.Set(Right - 1, y, g);
            if (major)
            {
                c.Set(Left + 2, y, g);
                c.Set(Right - 2, y, g);
            }
        }

        if (scope.GridMode == 0)
        {
            // Dotted division lines, a dot every 5 px.
            for (int x = Left + Div; x < Right; x += Div)
                for (int y = Top + 5; y < Bottom; y += 5)
                    c.Set(x, y, g);
            for (int y = Top + Div; y < Bottom; y += Div)
                for (int x = Left + 5; x < Right; x += 5)
                    c.Set(x, y, g);
        }

        if (scope.GridMode <= 1)
        {
            // The centre cross carries 3-px ticks every 5 px.
            for (int x = Left + 5; x < Right; x += 5)
                c.VLine(x, CenterY - 1, CenterY + 1, g);
            for (int y = Top + 5; y < Bottom; y += 5)
                c.HLine(CenterX - 1, CenterX + 1, y, g);
        }
    }

    // ------------------------------------------------------------------ traces

    private static void DrawTraces(VmScope scope, PixelCanvas c)
    {
        c.SetClip(Left + 1, Top + 1, Right - 1, Bottom - 1);
        if (scope.IsLive)
        {
            // Only what the scope sent: MATH and REF aren't read from it yet.
            foreach (var ch in new[] { scope.Ch2, scope.Ch1 })
                if (ch.IsOn && scope.LiveTrace(ch) is { Length: > 0 } points)
                    DrawLiveTrace(points, scope.Dots, ch.Color, c);
            c.ResetClip();
            return;
        }
        if (scope.RefChannel.IsOn) DrawTrace(scope, scope.RefChannel, c);
        if (scope.MathChannel.IsOn) DrawTrace(scope, scope.MathChannel, c);
        if (scope.Ch2.IsOn) DrawTrace(scope, scope.Ch2, c);
        if (scope.Ch1.IsOn) DrawTrace(scope, scope.Ch1, c);
        c.ResetClip();
    }

    private static void DrawTrace(VmScope scope, VmChannel ch, PixelCanvas c)
    {
        int? prev = null;
        for (int x = Left + 1; x < Right; x++)
        {
            // Sample the column at a few points so the square wave's edges come out vertical.
            double t0 = scope.TimeAt(x), t1 = scope.TimeAt(x + 1);
            int yMin = int.MaxValue, yMax = int.MinValue;
            for (int k = 0; k < 4; k++)
            {
                double t = t0 + (t1 - t0) * k / 4;
                int y = scope.RowFor(ch, scope.Input(ch, t)) + (int)Math.Round(scope.NoisePixels());
                yMin = Math.Min(yMin, y);
                yMax = Math.Max(yMax, y);
            }
            if (scope.Dots)
            {
                c.Set(x, yMin, ch.Color);
                continue;
            }
            if (prev is int p)
            {
                yMin = Math.Min(yMin, p);
                yMax = Math.Max(yMax, p);
            }
            c.VLine(x, yMin, yMax, ch.Color);
            prev = scope.RowFor(ch, scope.Input(ch, t1));
        }
    }

    /// <summary>
    /// Draws the scope's own waveform points: they are already screen rows (byte 125 is the centre line, 25 counts a
    /// division), and they span the graticule's 12 divisions from left to right.
    /// </summary>
    internal static void DrawLiveTrace(byte[] points, bool dots, uint color, PixelCanvas c)
    {
        int n = points.Length;
        double perPixel = (Right - Left) / (double)n;
        if (dots)
        {
            for (int i = 0; i < n; i++)
                c.Set(Left + (int)(i * perPixel), RowOf(points[i]), color);
            return;
        }
        // Vectors: each column from the lowest to the highest point in it, joined to the column before.
        int? prev = null;
        int i0 = 0;
        for (int x = Left; x < Right && i0 < n; x++)
        {
            int i1 = Math.Min(n, (int)Math.Ceiling((x + 1 - Left) / perPixel));
            if (i1 <= i0)
                continue;
            int yMin = int.MaxValue, yMax = int.MinValue;
            for (int i = i0; i < i1; i++)
            {
                int y = RowOf(points[i]);
                yMin = Math.Min(yMin, y);
                yMax = Math.Max(yMax, y);
            }
            if (prev is int p)
            {
                yMin = Math.Min(yMin, p);
                yMax = Math.Max(yMax, p);
            }
            c.VLine(x, yMin, yMax, color);
            prev = RowOf(points[i1 - 1]);
            i0 = i1;
        }
    }

    /// <summary>The screen row of a waveform byte.</summary>
    internal static int RowOf(byte b) => CenterY + (b - Core.Scpi.Ds1000e.CentreByte);

    // ------------------------------------------------------------------ markers

    private void DrawMarkers(VmScope scope, PixelCanvas c)
    {
        // Ground markers on the left edge, in the channel's colour.
        foreach (var ch in new[] { scope.RefChannel, scope.MathChannel, scope.Ch2, scope.Ch1 })
        {
            if (!ch.IsOn)
                continue;
            int y = Math.Clamp(scope.GroundRow(ch), Top + 3, Bottom - 3);
            // The flags take the darker label shade while a menu is open.
            uint color = scope.MenuVisible ? ch.LabelColor : ch.Color;
            var icon = _assets.Icon("flag-" + ch.Marker.ToLowerInvariant());
            if (icon is not null)
                c.Icon(icon, 0, y - icon.Height / 2, color);
            else
                DrawFlag(c, y, ch.Marker, color);
        }

        // At the top of the graticule: an orange arrow over the centre of the screen and the "T"
        // tag at the trigger point, which sits right under the arrow when the offset is zero
        // (o00297 rows 16-29; o00224 with the trigger two divisions right).
        var marker = _assets.Icon("trigger-position-marker");
        if (marker is not null)
        {
            c.Icon(marker.Rows(0, 4), CenterX - marker.Width / 2, Top + 1, Orange);
            int tx = scope.TriggerColumn;
            if (tx >= Left && tx <= Right)
                c.Icon(marker.Rows(4, marker.Height - 4), tx - marker.Width / 2, Top + 5, Orange);
        }
        else
        {
            for (int i = 0; i < 4; i++)
                c.HLine(CenterX - 3 + i, CenterX + 3 - i, Top + 1 + i, Orange);
        }
    }

    private void DrawFlag(PixelCanvas c, int y, string marker, uint color)
    {
        // 11 x 7 flag pointing right, with the channel's character cut out.
        for (int row = -3; row <= 3; row++)
        {
            int len = row is -3 or 3 ? 8 : 9 + (Math.Abs(row) <= 1 ? 1 : 0) - (Math.Abs(row) == 2 ? 0 : 0);
            c.HLine(0, Math.Min(10, len + (3 - Math.Abs(row)) / 2), y + row, color);
        }
        c.Text(Status, 2, y + 4 - Status.Baseline, marker, Black);
    }

    private void DrawOverlay(VmScope scope, PixelCanvas c)
    {
        if (scope.OverlayText is not { } text)
            return;
        c.SetClip(Left + 1, Top + 1, Right - 1, Bottom - 1);
        if (scope.OverlayLineY is int ly)
            c.HLine(Left + 1, Right - 1, ly, scope.OverlayColor);
        c.Text(Status, Left + 4, Bottom - 4 - Status.Height + (Status.Height - Status.Baseline), text, scope.OverlayColor);
        c.ResetClip();
    }

    // ------------------------------------------------------------------ top bar

    private void DrawTopBar(VmScope scope, PixelCanvas c)
    {
        int textTop = TopBarBaseline - Status.Baseline;

        c.Text(Status, 2, textTop, "RIGOL", RigolText);

        // Run status, set from the left of its box (T'D, AUTO, STOP all start at column 45).
        c.FillRounded(38, 2, 75, 12, Black);
        c.Text(Status, 44, textTop, scope.RunStatus, StatusGreen);

        DrawMemoryBar(scope, c, _assets);

        // Trigger: slope symbol, source in an inverted box, level in the source's colour.
        c.FillRounded(235, 2, 315, 12, Black);
        var src = scope.TriggerChannel;
        // Like the flags, the trigger readout takes the darker shade while a menu is open.
        uint color = src is null ? White : scope.MenuVisible ? src.LabelColor : src.Color;
        var slope = _assets.Icon(scope.TriggerSlope switch
        {
            TriggerSlope.Falling => "slope-falling",
            TriggerSlope.Both => "slope-either",
            _ => "slope-rising",
        });
        if (slope is not null)
            c.Icon(slope, 242, 4, color);
        string srcText = scope.TriggerSource switch
        {
            TriggerSource.Ch1 => "1",
            TriggerSource.Ch2 => "2",
            TriggerSource.Ext => "E",
            _ => "AC",
        };
        // Source in a rounded box with the character cut out (trigger-source-1: 257-265, rows 3-11).
        c.FillRounded(257, 3, 257 + Status.Measure(srcText) + 2, 11, color);
        c.Text(Status, 257, textTop, srcText, Black);
        string level = ScopeFormat.Volts(scope.TriggerLevel);
        c.Text(Status, 313 - Status.Measure(level), textTop, level, color);
    }

    // The memory bar's wave pattern (period 6) on rows 7..9, starting at column 104.
    private static readonly int[] WaveRowForPhase = [8, 7, 7, 8, 9, 9];

    private static void DrawMemoryBar(VmScope scope, PixelCanvas c, ScopeAssets assets)
    {
        const int x0 = 100, x1 = 225;
        c.FillRounded(x0, 1, x1, 12, Black);
        // Brackets.
        c.VLine(x0 + 3, 5, 11, MemoryFrame);
        c.Set(x0 + 4, 5, MemoryFrame);
        c.Set(x0 + 4, 11, MemoryFrame);
        c.VLine(x1 - 3, 5, 11, MemoryFrame);
        c.Set(x1 - 4, 5, MemoryFrame);
        c.Set(x1 - 4, 11, MemoryFrame);

        // The visible part of memory: the whole screen is 12 divisions of a memory 18 divisions long.
        const int first = x0 + 4, last = x1 - 4;
        double span = last - first;
        double mid = first + span / 2 - scope.HorizontalOffset / scope.TimePerDiv * span / 18;
        int w0 = (int)Math.Round(mid - span * 6 / 18), w1 = (int)Math.Round(mid + span * 6 / 18);

        for (int x = first; x <= last; x++)
        {
            bool inside = x > w0 && x < w1;
            c.Set(x, WaveRowForPhase[(x - first) % 6], inside ? MemoryWave : MemoryBar);
        }
        // Window frame.
        int f0 = Math.Clamp(w0, first - 1, last + 1), f1 = Math.Clamp(w1, first - 1, last + 1);
        c.HLine(f0 + 1, f1 - 1, 5, MemoryFrame);
        c.HLine(f0 + 1, f1 - 1, 11, MemoryFrame);
        c.VLine(f0, 6, 10, MemoryFrame);
        c.VLine(f1, 6, 10, MemoryFrame);

        // Trigger point: an orange "T" above the frame.
        int tx = (int)Math.Round(first + span / 2);
        if (assets.Icon("memory-trigger-t") is { } t)
            c.Icon(t, tx - t.Width / 2, 1);
        else
        {
            c.HLine(tx - 2, tx + 2, 1, Orange);
            c.VLine(tx, 2, 4, Orange);
        }
    }

    // ------------------------------------------------------------------ bottom bar

    private void DrawBottomBar(VmScope scope, PixelCanvas c)
    {
        int textTop = BottomBarBaseline - Status.Baseline;

        DrawChannelBox(scope, scope.Ch1, 2, c, textTop);
        DrawChannelBox(scope, scope.Ch2, 88, c, textTop);

        // Timebase.
        c.FillRounded(174, 220, 248, 231, Black);
        c.Text(Status, 176, textTop, "Time " + ScopeFormat.Seconds(scope.TimePerDiv), TimeText);

        // Trigger offset (hidden under the menu when it is open, as on the scope).
        c.FillRounded(252, 220, 316, 231, Black);
        if (_assets.Icon("trigger-box-t") is { } tIcon)
            c.Icon(tIcon, 255, 222);
        else
        {
            c.Fill(255, 222, 261, 228, Orange);
            c.Text(Status, 255, textTop, "T", Black);
        }
        c.Text(Status, 261, textTop, "→" + ScopeFormat.Seconds(scope.HorizontalOffset), Orange);
    }

    private void DrawChannelBox(VmScope scope, VmChannel ch, int left, PixelCanvas c, int textTop)
    {
        if (!ch.IsOn)
            return;
        bool selected = scope.SelectedChannel == ch;
        int right = left + 69 + (ch.BwLimit ? 7 : 0);
        c.FillRounded(left, 220, right, 231, Black);

        // "CH1" and the coupling symbol; inverted (channel colour behind black) when selected.
        var coupling = _assets.Icon(ch.Coupling switch
        {
            Coupling.AC => "coupling-ac",
            Coupling.GND => "coupling-gnd",
            _ => "coupling-dc",
        });
        int nameW = Status.Measure(ch.Name) + (coupling?.Width ?? 6) + 1;
        if (selected)
        {
            c.Fill(left + 2, 222, left + 2 + nameW, 229, ch.LabelColor);
            c.Text(Status, left + 2, textTop, ch.Name, Black);
            if (coupling is not null) c.Icon(coupling, left + 21, 222, Black);
        }
        else
        {
            c.Text(Status, left + 2, textTop, ch.Name, ch.LabelColor);
            if (coupling is not null) c.Icon(coupling, left + 21, 222, ch.LabelColor);
        }

        string scale = ScopeFormat.Volts(ch.Scale);
        uint textColor = ch.LabelColor;   // the bar always uses the darker label shade
        c.Text(Status, left + 66 - Status.Measure(scale), textTop, scale, textColor);

        if (ch.BwLimit)
        {
            var b = _assets.Icon("bandwidth-limit");
            if (b is not null)
                c.Icon(b, left + 69, 222, textColor);
            else
            {
                c.Outline(left + 69, 221, left + 75, 230, textColor);
                c.Text(Status, left + 70, textTop, "B", textColor);
            }
        }
    }

    // ------------------------------------------------------------------ menu

    private void DrawMenu(MenuPage menu, PixelCanvas c)
    {
        // The panel hides the graticule behind it; the gaps between cells show the background.
        c.Fill(MenuPanelLeft, MenuTitleTop, Width - 1, MenuCellTop + 5 * MenuCellPitch - 2, Background);

        // Title bar.
        c.FillRounded(MenuLeft, MenuTitleTop, MenuRight, MenuTitleBottom, MenuTitle);
        DrawMenuText(c, menu.Title, MenuTitleTop + 11, White, spacing: 1);

        for (int i = 0; i < 5; i++)
        {
            int top = MenuCellTop + i * MenuCellPitch;
            c.FillRounded(MenuLeft, top, MenuRight, top + MenuCellHeight - 1, MenuCellFill);
            DrawCell(menu.Cells[i], top, c);
        }
    }

    private void DrawCell(MenuCell cell, int top, PixelCanvas c)
    {
        switch (cell.Kind)
        {
            case MenuCellKind.Well:
                DrawMenuText(c, cell.Label, top + 14, MenuText);
                c.Fill(MenuLeft, top + 21, MenuRight, top + 37, Background);
                // The small notch pointing at the soft key.
                c.Set(263, top + 27, MenuNotch);
                c.HLine(262, 263, top + 28, MenuNotch);
                c.HLine(261, 263, top + 29, MenuNotch);
                c.HLine(262, 263, top + 30, MenuNotch);
                c.Set(263, top + 31, MenuNotch);
                DrawMenuText(c, cell.Value, top + 34, MenuValueText);
                break;

            case MenuCellKind.Box:
                DrawMenuText(c, cell.Label, top + 14, MenuText);
                DrawValueBox(c, top + 22);
                DrawMenuText(c, cell.Value, top + 34, MenuCellFill);
                break;

            case MenuCellKind.Knob:
                // Label two rows higher than elsewhere, the box with the turn symbol, the value
                // in the status font underneath (o00236 "Upper Limit").
                DrawMenuText(c, cell.Label, top + 12, MenuText);
                DrawValueBox(c, top + 16);
                var turn = _assets.Icon("knob");
                if (turn is not null)
                    c.Icon(turn, (MenuLeft + MenuRight + 1) / 2 - turn.Width / 2, top + 17, MenuCellFill);
                c.TextCentered(Status, (MenuLeft + MenuRight + 1) / 2, top + 32, cell.Value, MenuText);
                break;

            case MenuCellKind.Label:
                DrawMenuText(c, cell.Label, top + 24, MenuText);
                break;

            case MenuCellKind.ActionBox:
                DrawValueBox(c, top + 12);
                // Text in a white button is not squeezed but cut off by the box ("Delete File").
                c.SetClip(MenuLeft + 1, top, MenuRight - 1, top + MenuCellHeight - 1);
                DrawMenuText(c, cell.Label, top + 24, MenuCellFill, squeeze: false);
                c.ResetClip();
                break;

            case MenuCellKind.PageDown:
                c.TextCentered(Status, 288, top + 12 - Status.Baseline, cell.Label, MenuText);
                DrawBigArrow(c, top + 21, down: true);
                break;

            case MenuCellKind.PageUp:
                DrawBigArrow(c, top + 4, down: false);
                c.TextCentered(Status, 288, top + 34 - Status.Baseline, cell.Label, MenuText);
                break;

            case MenuCellKind.Back:
                var back = _assets.Icon("menu-return");
                if (back is not null)
                    c.Icon(back, 276, top + 10, MenuText);
                else
                {
                    c.Fill(281, top + 14, 284, top + 25, MenuText);
                    c.Fill(281, top + 22, 299, top + 25, MenuText);
                    for (int i = 0; i < 5; i++)
                        c.HLine(278 + i, 287 - i, top + 18 - i, MenuText);
                }
                break;
        }
    }

    /// <summary>The bevelled white box (15 rows) the scope uses for on/off values and buttons.</summary>
    private static void DrawValueBox(PixelCanvas c, int top)
    {
        c.HLine(MenuLeft + 2, MenuRight - 2, top, BoxTop);
        c.Set(MenuLeft + 1, top + 1, BoxTop);
        c.HLine(MenuLeft + 2, MenuRight - 2, top + 1, White);
        c.Set(MenuRight - 1, top + 1, BoxTop);
        c.VLine(MenuLeft, top + 2, top + 12, BoxTop);
        c.Fill(MenuLeft + 1, top + 2, MenuRight - 1, top + 12, White);
        c.VLine(MenuRight, top + 2, top + 12, Black);
        c.Set(MenuLeft + 1, top + 13, Black);
        c.HLine(MenuLeft + 2, MenuRight - 2, top + 13, White);
        c.Set(MenuRight - 1, top + 13, Black);
        c.HLine(MenuLeft + 2, MenuRight - 2, top + 14, Black);
    }

    /// <summary>The page arrow: a 17-px shaft (6 rows) and an 8-row head 43 px wide, centred on column 289.</summary>
    private static void DrawBigArrow(PixelCanvas c, int top, bool down)
    {
        const int cx = 289;
        for (int r = 0; r < 14; r++)
        {
            int row = down ? top + r : top + 13 - r;
            if (r < 6)
                c.HLine(cx - 8, cx + 8, row, MenuText);
            else
            {
                int half = 21 - (r - 6) * 3;
                c.HLine(cx - half, cx + half, row, MenuText);
            }
        }
    }

    /// <summary>
    /// Menu text, centred on the cell by its ink (without the gap after the last letter). Text
    /// wider than the cell is squeezed to fit, as the scope does, by dropping blank columns
    /// between letters, spread evenly ("Digital Filter"); with <paramref name="squeeze"/> off it
    /// starts at the cell's left edge instead and runs on.
    /// </summary>
    /// <param name="spacing">Extra columns between letters: titles in the blue bar are set looser.</param>
    private void DrawMenuText(PixelCanvas c, string text, int baseline, uint color, int spacing = 0, bool squeeze = true)
    {
        if (text.Length == 0)
            return;
        const int cellWidth = MenuRight - MenuLeft + 1;
        int gaps = text.Length - 1;
        int w = MenuFont.Measure(text) + spacing * gaps - 1;
        int top = baseline - MenuFont.Baseline;

        int drop = squeeze && w > cellWidth && gaps > 0 ? w - cellWidth : 0;
        int x = drop > 0 ? MenuLeft : Math.Max(MenuLeft + 1, (MenuLeft + MenuRight + 1) / 2 - w / 2);
        for (int i = 0; i < text.Length; i++)
        {
            x = c.Text(MenuFont, x, top, text[i].ToString(), color) + spacing;
            if (drop > 0 && i < gaps)
                x -= (i + 1) * drop / gaps - i * drop / gaps;
        }
    }
}
