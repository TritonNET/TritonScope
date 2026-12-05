using System.Linq;
using TritonScope.GUI.Rendering;
using Xunit;
using static TritonScope.GUI.Rendering.ScreenRenderer;

namespace TritonScope.GUI.Tests;

/// <summary>The scope's waveform bytes drawn on the 320 x 234 screen.</summary>
public class LiveTraceTests
{
    private const uint Yellow = 0xFFFFFF00;

    private static PixelCanvas Draw(byte[] points, bool dots = false)
    {
        var c = new PixelCanvas(Width, Height);
        DrawLiveTrace(points, dots, Yellow, c);
        return c;
    }

    private static int[] Lit(PixelCanvas c, int x) => Enumerable.Range(0, Height).Where(y => c.Get(x, y) == Yellow).ToArray();

    [Theory]
    [InlineData(125, CenterY)]   // the centre line
    [InlineData(25, Top)]        // four divisions up
    [InlineData(225, Bottom)]    // four divisions down
    [InlineData(100, CenterY - Div)]
    public void Bytes_are_screen_rows(byte b, int row)
    {
        Assert.Equal(row, RowOf(b));
    }

    [Fact]
    public void Six_hundred_points_fill_the_graticule_from_edge_to_edge()
    {
        var c = Draw(Enumerable.Repeat((byte)125, 600).ToArray());

        for (int x = Left; x < Right; x++)
            Assert.Equal([CenterY], Lit(c, x));
        Assert.Empty(Lit(c, Left - 1));
        Assert.Empty(Lit(c, Right));
    }

    [Fact]
    public void A_square_wave_gets_a_vertical_edge()
    {
        // One division up for the first half, one down for the second.
        var points = Enumerable.Range(0, 600).Select(i => (byte)(i < 300 ? 100 : 150)).ToArray();

        var c = Draw(points);

        Assert.Equal([CenterY - Div], Lit(c, Left + 10));
        Assert.Equal([CenterY + Div], Lit(c, Right - 10));
        int edge = Left + 150;
        Assert.Equal(Enumerable.Range(CenterY - Div, 2 * Div + 1), Lit(c, edge));
    }

    [Fact]
    public void Dots_mode_draws_only_the_points()
    {
        var points = Enumerable.Range(0, 600).Select(i => (byte)(i < 300 ? 100 : 150)).ToArray();

        var c = Draw(points, dots: true);

        Assert.Equal([CenterY + Div], Lit(c, Left + 150));
        Assert.Equal([CenterY - Div], Lit(c, Left + 149));
    }
}
