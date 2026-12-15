namespace Shofli.Rendering;

internal enum TitleEffect { Gradient, Glitch }

// Original 5x7 letterforms. Two vertical pixels share one cell (half blocks), so a
// line of big text is 4 rows tall and every glyph is 6 columns wide (with spacing).
internal static class PixelFont
{
    public const int GlyphWidth = 6;
    public const int Rows = 4;

    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['A'] = ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
        ['B'] = ["11110", "10001", "10001", "11110", "10001", "10001", "11110"],
        ['C'] = ["01110", "10001", "10000", "10000", "10000", "10001", "01110"],
        ['D'] = ["11110", "10011", "10001", "10001", "10001", "10011", "11110"],
        ['E'] = ["11111", "10000", "10000", "11110", "10000", "10000", "11111"],
        ['F'] = ["11111", "10000", "10000", "11110", "10000", "10000", "10000"],
        ['G'] = ["01110", "10001", "10000", "10111", "10001", "10001", "01111"],
        ['H'] = ["10001", "10001", "10001", "11111", "10001", "10001", "10001"],
        ['I'] = ["11111", "00100", "00100", "00100", "00100", "00100", "11111"],
        ['J'] = ["00111", "00010", "00010", "00010", "00010", "10010", "01100"],
        ['K'] = ["10001", "10010", "10100", "11000", "10100", "10010", "10001"],
        ['L'] = ["10000", "10000", "10000", "10000", "10000", "10000", "11111"],
        ['M'] = ["10001", "11011", "10101", "10101", "10001", "10001", "10001"],
        ['N'] = ["10001", "11001", "11001", "10101", "10011", "10011", "10001"],
        ['O'] = ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
        ['P'] = ["11110", "10001", "10001", "11110", "10000", "10000", "10000"],
        ['Q'] = ["01110", "10001", "10001", "10001", "10101", "10010", "01101"],
        ['R'] = ["11110", "10001", "10001", "11110", "10100", "10010", "10001"],
        ['S'] = ["01111", "10000", "10000", "01110", "00001", "00001", "11110"],
        ['T'] = ["11111", "00100", "00100", "00100", "00100", "00100", "00100"],
        ['U'] = ["10001", "10001", "10001", "10001", "10001", "10001", "01110"],
        ['V'] = ["10001", "10001", "10001", "10001", "10001", "01010", "00100"],
        ['W'] = ["10001", "10001", "10001", "10101", "10101", "11011", "10001"],
        ['X'] = ["10001", "10001", "01010", "00100", "01010", "10001", "10001"],
        ['Y'] = ["10001", "10001", "01010", "00100", "00100", "00100", "00100"],
        ['Z'] = ["11111", "00001", "00010", "00100", "01000", "10000", "11111"],
        ['0'] = ["01110", "10001", "10011", "10101", "11001", "10001", "01110"],
        ['1'] = ["00100", "01100", "00100", "00100", "00100", "00100", "01110"],
        ['2'] = ["01110", "10001", "00001", "00010", "00100", "01000", "11111"],
        ['3'] = ["11110", "00001", "00001", "01110", "00001", "00001", "11110"],
        ['4'] = ["00010", "00110", "01010", "10010", "11111", "00010", "00010"],
        ['5'] = ["11111", "10000", "11110", "00001", "00001", "10001", "01110"],
        ['6'] = ["00110", "01000", "10000", "11110", "10001", "10001", "01110"],
        ['7'] = ["11111", "00001", "00010", "00100", "01000", "01000", "01000"],
        ['8'] = ["01110", "10001", "10001", "01110", "10001", "10001", "01110"],
        ['9'] = ["01110", "10001", "10001", "01111", "00001", "00010", "01100"],
        ['.'] = ["00000", "00000", "00000", "00000", "00000", "01100", "01100"],
        [','] = ["00000", "00000", "00000", "00000", "01100", "00100", "01000"],
        ['!'] = ["00100", "00100", "00100", "00100", "00100", "00000", "00100"],
        ['?'] = ["01110", "10001", "00001", "00010", "00100", "00000", "00100"],
        [':'] = ["00000", "01100", "01100", "00000", "01100", "01100", "00000"],
        [';'] = ["00000", "01100", "01100", "00000", "01100", "00100", "01000"],
        ['-'] = ["00000", "00000", "00000", "11111", "00000", "00000", "00000"],
        ['\''] = ["01100", "00100", "01000", "00000", "00000", "00000", "00000"],
        ['/'] = ["00001", "00010", "00010", "00100", "01000", "01000", "10000"],
        ['&'] = ["01100", "10010", "10100", "01000", "10101", "10010", "01101"],
        ['#'] = ["01010", "01010", "11111", "01010", "11111", "01010", "01010"],
        ['+'] = ["00000", "00100", "00100", "11111", "00100", "00100", "00000"],
        ['('] = ["00010", "00100", "01000", "01000", "01000", "00100", "00010"],
        [')'] = ["01000", "00100", "00010", "00010", "00010", "00100", "01000"],
        ['%'] = ["11000", "11001", "00010", "00100", "01000", "10011", "00011"],
        ['>'] = ["01000", "00100", "00010", "00001", "00010", "00100", "01000"],
        ['<'] = ["00010", "00100", "01000", "10000", "01000", "00100", "00010"],
        [' '] = ["00000", "00000", "00000", "00000", "00000", "00000", "00000"]
    };

    public static int Measure(string text) => Math.Max(0, text.Length * GlyphWidth - 1);

    public static bool Supports(char ch) => Glyphs.ContainsKey(char.ToUpperInvariant(ch));

    // The 5x7 bitmap rows of a glyph ("1" = ink), for drawing into images.
    public static string[]? Bitmap(char ch) => Glyphs.TryGetValue(char.ToUpperInvariant(ch), out var rows) ? rows : null;

    // reveal: 0..1 portion of the letters shown (typewriter-style entrance).
    public static void Draw(Canvas canvas, int x, int y, string text, Theme theme, double time,
        TitleEffect effect = TitleEffect.Gradient, double reveal = 1, double phase = 0, bool shadow = true)
    {
        text = text.ToUpperInvariant();
        var width = Measure(text);
        var visibleLetters = (int)Math.Ceiling(Math.Clamp(reveal, 0, 1) * text.Length);
        for (var letter = 0; letter < visibleLetters; letter++)
        {
            if (!Glyphs.TryGetValue(text[letter], out var glyph))
                continue;
            for (var row = 0; row < Rows; row++)
            {
                var offset = 0;
                if (effect == TitleEffect.Glitch)
                {
                    // Brief horizontal tears on a few rows, a few times per second.
                    var tick = (int)(time * 12);
                    var noise = Hash(tick * 31 + row * 7 + letter);
                    offset = noise > 0.93 ? (noise > 0.965 ? 1 : -1) : 0;
                }
                for (var col = 0; col < 5; col++)
                {
                    var upper = glyph[row * 2][col] == '1';
                    var lower = row * 2 + 1 < 7 && glyph[row * 2 + 1][col] == '1';
                    if (!upper && !lower)
                        continue;
                    var column = letter * GlyphWidth + col;
                    var color = theme.Spectrum(column / (double)Math.Max(1, width) * 0.55 + row * 0.045 + time * 0.03 + phase);
                    // A slow highlight sweeps across the lettering without hiding it.
                    var sweep = time * 14 % (width + 40) - 20;
                    var shimmer = Math.Max(0, 1 - Math.Abs(column - sweep) / 5);
                    color = Rgb.Lerp(color, theme.Text, shimmer * 0.6);
                    var glyphChar = canvas.Ascii ? '#' : upper && lower ? '█' : upper ? '▀' : '▄';
                    if (shadow && !canvas.Ascii)
                    {
                        // A soft drop shadow one cell down-right, behind the letters.
                        var sx = x + column + 1 + offset;
                        var sy = y + row + 1;
                        if (sx >= 0 && sy >= 0 && sx < canvas.Width && sy < canvas.Height && canvas[sx, sy].Glyph == ' ')
                            canvas.Set(sx, sy, glyphChar, Rgb.Lerp(canvas[sx, sy].Background, theme.Secondary, 0.22));
                    }
                    if (effect == TitleEffect.Glitch && offset != 0)
                    {
                        // Chromatic split on torn rows.
                        canvas.Set(x + column + offset - 1, y + row, glyphChar, Rgb.Lerp(theme.Accent, Rgb.Hex(0xFF2E63), 0.5));
                        canvas.Set(x + column + offset + 1, y + row, glyphChar, Rgb.Lerp(theme.Primary, Rgb.Hex(0x08D9D6), 0.5));
                    }
                    canvas.Set(x + column + offset, y + row, glyphChar, color);
                }
            }
        }
    }

    private static double Hash(int value)
    {
        unchecked
        {
            var h = (uint)value * 2654435761u;
            h ^= h >> 15;
            h *= 2246822519u;
            h ^= h >> 13;
            return (h & 0xFFFFFF) / (double)0x1000000;
        }
    }
}
