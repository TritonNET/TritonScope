using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace TritonScope.GUI.Rendering;

/// <summary>One glyph: a bit per pixel, bit 0 = leftmost column.</summary>
public sealed record Glyph(int Advance, int Width, ulong[] Rows);

/// <summary>
/// A bitmap font traced from the scope's own screen, loaded from a text .font file:
/// <code>
/// font Status
/// height 12
/// baseline 9
/// glyph U+0041 6
/// .###.
/// ...
/// </code>
/// Each glyph has exactly <c>height</c> rows of '#' (lit) and '.' (off).
/// </summary>
public sealed class BitmapFont
{
    private readonly Dictionary<int, Glyph> _glyphs;
    private readonly Glyph _fallback;

    private BitmapFont(string name, int height, int baseline, Dictionary<int, Glyph> glyphs)
    {
        Name = name;
        Height = height;
        Baseline = baseline;
        _glyphs = glyphs;
        _fallback = glyphs.TryGetValue('?', out var q) ? q : new Glyph(height / 2, 0, new ulong[height]);
    }

    public string Name { get; }
    public int Height { get; }
    public int Baseline { get; }

    public Glyph Get(char c) => _glyphs.TryGetValue(c, out var g) ? g : _fallback;

    public bool Has(char c) => _glyphs.ContainsKey(c);

    public int Measure(string text)
    {
        int w = 0;
        foreach (var c in text)
            w += Get(c).Advance;
        return w;
    }

    public static BitmapFont Parse(TextReader reader)
    {
        string name = "";
        int height = 0, baseline = 0;
        var glyphs = new Dictionary<int, Glyph>();
        int code = -1, advance = 0, width = 0;
        List<ulong>? rows = null;

        void Finish()
        {
            if (rows is null)
                return;
            if (rows.Count != height)
                throw new FormatException($"Glyph U+{code:X4} in font '{name}' has {rows.Count} rows, expected {height}.");
            glyphs[code] = new Glyph(advance, width, rows.ToArray());
            rows = null;
        }

        string? line;
        int lineNo = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNo++;
            // Inside a glyph, a line whose first word is all '#' and '.' is a bitmap row (even a lone "#").
            var firstWord = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } w ? w[0] : "";
            var text = rows is not null && rows.Count < height && firstWord.Length > 0 && IsBitmapRow(firstWord)
                ? firstWord
                : StripComment(line);
            if (text.Length == 0)
                continue;

            if (rows is not null && rows.Count < height && IsBitmapRow(text))
            {
                ulong bits = 0;
                for (int i = 0; i < text.Length; i++)
                    if (text[i] == '#')
                        bits |= 1UL << i;
                width = Math.Max(width, text.Length);
                rows.Add(bits);
                continue;
            }

            var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "font":
                    name = parts.Length > 1 ? parts[1] : "";
                    break;
                case "height":
                    height = int.Parse(parts[1], CultureInfo.InvariantCulture);
                    break;
                case "baseline":
                    baseline = int.Parse(parts[1], CultureInfo.InvariantCulture);
                    break;
                case "glyph":
                    Finish();
                    code = ParseCodePoint(parts[1]);
                    advance = int.Parse(parts[2], CultureInfo.InvariantCulture);
                    width = 0;
                    rows = new List<ulong>(height);
                    break;
                default:
                    throw new FormatException($"Font '{name}' line {lineNo}: unexpected '{text}'.");
            }
        }
        Finish();
        return new BitmapFont(name, height, baseline, glyphs);
    }

    internal static string StripComment(string line)
    {
        // A comment is '#' preceded by whitespace (or at column 0 followed by a space), so bitmap rows survive.
        var t = line.TrimEnd();
        for (int i = 0; i < t.Length; i++)
        {
            if (t[i] != '#')
                continue;
            bool atStart = i == 0 && (t.Length == 1 || t[1] == ' ');
            bool afterSpace = i > 0 && char.IsWhiteSpace(t[i - 1]);
            if (atStart || afterSpace)
                return t[..i].Trim();
        }
        return t.Trim();
    }

    private static bool IsBitmapRow(string text)
    {
        foreach (var c in text)
            if (c is not ('#' or '.'))
                return false;
        return true;
    }

    internal static int ParseCodePoint(string s)
    {
        if (s.StartsWith("U+", StringComparison.OrdinalIgnoreCase))
            return int.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (s.Length >= 3 && s[0] == '\'' && s[^1] == '\'')
            return s[1];
        return s[0];
    }
}

/// <summary>A small multi-colour bitmap; a pixel value of 0 is transparent.</summary>
public sealed record PixelIcon(string Name, int Width, int Height, uint[] Pixels)
{
    /// <summary>Some of the icon's rows, as an icon of their own.</summary>
    public PixelIcon Rows(int first, int count) =>
        new(Name, Width, count, Pixels[(first * Width)..((first + count) * Width)]);
}

/// <summary>
/// The scope's small graphics (slope symbols, coupling symbols, markers, arrows), loaded from a text .icons file:
/// <code>
/// color Y #FFFF00
/// icon slope-rising
/// ....Y
/// </code>
/// One letter per colour; '.' is transparent.
/// </summary>
public sealed class IconSet
{
    private readonly Dictionary<string, PixelIcon> _icons;

    private IconSet(Dictionary<string, PixelIcon> icons) => _icons = icons;

    public PixelIcon? Get(string name) => _icons.TryGetValue(name, out var i) ? i : null;

    public IEnumerable<string> Names => _icons.Keys;

    public static IconSet Parse(TextReader reader)
    {
        var colors = new Dictionary<char, uint>();
        var icons = new Dictionary<string, PixelIcon>(StringComparer.Ordinal);
        string? name = null;
        var rows = new List<string>();

        void Finish()
        {
            if (name is null)
                return;
            int w = 0;
            foreach (var r in rows)
                w = Math.Max(w, r.Length);
            var px = new uint[w * rows.Count];
            for (int y = 0; y < rows.Count; y++)
                for (int x = 0; x < rows[y].Length; x++)
                {
                    char c = rows[y][x];
                    if (c != '.' && colors.TryGetValue(c, out var col))
                        px[y * w + x] = col;
                }
            icons[name] = new PixelIcon(name, w, rows.Count, px);
            name = null;
            rows.Clear();
        }

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            // "color Y #FFFF00" is read before comments are stripped: its '#' is not a comment.
            var raw = line.Trim();
            if (raw.StartsWith("color ", StringComparison.Ordinal))
            {
                var cp = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (cp.Length >= 3)
                    colors[cp[1][0]] = 0xFF000000u | uint.Parse(cp[2].TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                continue;
            }
            var text = BitmapFont.StripComment(line);
            if (text.Length == 0)
                continue;
            var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts[0] == "icon" && parts.Length >= 2)
            {
                Finish();
                name = parts[1];
            }
            else if (name is not null && parts.Length == 1)
            {
                rows.Add(parts[0]);
            }
        }
        Finish();
        return new IconSet(icons);
    }
}
