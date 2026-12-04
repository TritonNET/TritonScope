using System;

namespace TritonScope.GUI.Rendering;

/// <summary>
/// A small software framebuffer for drawing the scope's 320 x 234 screen pixel by pixel,
/// exactly as the scope's own firmware does: no anti-aliasing, no blending.
/// Pixels are 0xAARRGGBB.
/// </summary>
public sealed class PixelCanvas
{
    public PixelCanvas(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new uint[width * height];
        ResetClip();
    }

    public int Width { get; }
    public int Height { get; }
    public uint[] Pixels { get; }

    // Inclusive clip rectangle.
    private int _clipLeft, _clipTop, _clipRight, _clipBottom;

    public void SetClip(int left, int top, int right, int bottom)
    {
        _clipLeft = Math.Max(0, left);
        _clipTop = Math.Max(0, top);
        _clipRight = Math.Min(Width - 1, right);
        _clipBottom = Math.Min(Height - 1, bottom);
    }

    public void ResetClip() => SetClip(0, 0, Width - 1, Height - 1);

    public void Clear(uint color) => Array.Fill(Pixels, color);

    public void Set(int x, int y, uint color)
    {
        if (x < _clipLeft || x > _clipRight || y < _clipTop || y > _clipBottom)
            return;
        Pixels[y * Width + x] = color;
    }

    public uint Get(int x, int y) => Pixels[y * Width + x];

    /// <summary>Fills the rectangle from (left, top) to (right, bottom), both inclusive.</summary>
    public void Fill(int left, int top, int right, int bottom, uint color)
    {
        int l = Math.Max(left, _clipLeft), r = Math.Min(right, _clipRight);
        int t = Math.Max(top, _clipTop), b = Math.Min(bottom, _clipBottom);
        for (int y = t; y <= b; y++)
            Array.Fill(Pixels, color, y * Width + l, Math.Max(0, r - l + 1));
    }

    /// <summary>Fills a rectangle whose four corner pixels are left out, like the scope's status boxes.</summary>
    public void FillRounded(int left, int top, int right, int bottom, uint color)
    {
        Fill(left + 1, top, right - 1, top, color);
        Fill(left, top + 1, right, bottom - 1, color);
        Fill(left + 1, bottom, right - 1, bottom, color);
    }

    public void HLine(int x0, int x1, int y, uint color) => Fill(Math.Min(x0, x1), y, Math.Max(x0, x1), y, color);

    public void VLine(int x, int y0, int y1, uint color) => Fill(x, Math.Min(y0, y1), x, Math.Max(y0, y1), color);

    public void Outline(int left, int top, int right, int bottom, uint color)
    {
        HLine(left, right, top, color);
        HLine(left, right, bottom, color);
        VLine(left, top, bottom, color);
        VLine(right, top, bottom, color);
    }

    /// <summary>Bresenham line, both end points included.</summary>
    public void Line(int x0, int y0, int x1, int y1, uint color)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            Set(x0, y0, color);
            if (x0 == x1 && y0 == y1)
                break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    /// <summary>Draws text with its cell's top row at <paramref name="top"/>; returns the x after the last glyph.</summary>
    public int Text(BitmapFont font, int x, int top, string text, uint color)
    {
        foreach (var ch in text)
        {
            var g = font.Get(ch);
            for (int row = 0; row < font.Height; row++)
            {
                ulong bits = g.Rows[row];
                for (int col = 0; bits != 0; col++, bits >>= 1)
                    if ((bits & 1) != 0)
                        Set(x + col, top + row, color);
            }
            x += g.Advance;
        }
        return x;
    }

    /// <summary>Draws text centred horizontally on <paramref name="centerX"/>.</summary>
    public void TextCentered(BitmapFont font, int centerX, int top, string text, uint color)
        => Text(font, centerX - font.Measure(text) / 2, top, text, color);

    /// <summary>
    /// Draws an icon. Every lit pixel takes <paramref name="color"/> when given, otherwise the icon's own colour.
    /// </summary>
    public void Icon(PixelIcon icon, int x, int y, uint? color = null)
    {
        for (int row = 0; row < icon.Height; row++)
            for (int col = 0; col < icon.Width; col++)
            {
                uint c = icon.Pixels[row * icon.Width + col];
                if (c != 0)
                    Set(x + col, y + row, color ?? c);
            }
    }

    /// <summary>Copies the canvas into a 32-bit BGRA (premultiplied, fully opaque) destination row by row.</summary>
    public void CopyTo(IntPtr destination, int rowBytes)
    {
        for (int y = 0; y < Height; y++)
        {
            var row = new IntPtr(destination.ToInt64() + (long)y * rowBytes);
            System.Runtime.InteropServices.Marshal.Copy((int[])(object)Pixels, y * Width, row, Width);
        }
    }
}
