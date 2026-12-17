using System.Globalization;
using Shofli.Imaging;

namespace Shofli.Rendering;

[Flags]
internal enum CellStyle : byte { None = 0, Bold = 1, Italic = 2, Underline = 4, Dim = 8 }

// A cell holds one terminal column. Wide graphemes (CJK, emoji) store their text in
// Cluster and mark the following cell as a continuation, which is never written.
internal readonly record struct Cell(char Glyph, Rgb Foreground, Rgb Background, CellStyle Style = CellStyle.None,
    string? Link = null, string? Cluster = null)
{
    public const char Continuation = '\uFFFF';
    public bool IsContinuation => Glyph == Continuation;
}

internal readonly record struct Rect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public Rect Intersect(Rect other)
    {
        var x = Math.Max(X, other.X);
        var y = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);
        return new Rect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }

    public Rect Inset(int horizontal, int vertical) =>
        new(X + horizontal, Y + vertical, Math.Max(0, Width - 2 * horizontal), Math.Max(0, Height - 2 * vertical));
}

// A native (Sixel) image drawn over a block of cells after the text diff.
internal readonly record struct ImagePlacement(int X, int Y, int Columns, int Rows, RgbImage Image)
{
    public bool Contains(int x, int y) => x >= X && x < X + Columns && y >= Y && y < Y + Rows;
}

// A clickable area registered while drawing; the topmost (last added) wins.
internal readonly record struct Hotspot(Rect Area, string Id, int Index = 0);

internal enum BoxStyle { Rounded, Square, Heavy, Double }

internal sealed class Canvas
{
    private readonly Stack<Rect> clips = new();
    private Rect clip;

    public Canvas(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Cells = new Cell[Width * Height];
        clip = new Rect(0, 0, Width, Height);
    }

    public int Width { get; }
    public int Height { get; }
    public Cell[] Cells { get; }
    public bool Ascii { get; set; }
    public List<ImagePlacement> Images { get; } = [];
    public List<Hotspot> Hotspots { get; } = [];
    public Rect Bounds => new(0, 0, Width, Height);

    public Cell this[int x, int y] => Cells[y * Width + x];

    public void Clear(Rgb background)
    {
        Array.Fill(Cells, new Cell(' ', default, background));
        Images.Clear();
        Hotspots.Clear();
        clips.Clear();
        clip = Bounds;
    }

    public void PushClip(Rect area)
    {
        clips.Push(clip);
        clip = clip.Intersect(area);
    }

    public void PopClip() => clip = clips.Count > 0 ? clips.Pop() : Bounds;

    public bool Visible(int x, int y) => clip.Contains(x, y);

    public string? HitTest(int x, int y, out int index)
    {
        for (var i = Hotspots.Count - 1; i >= 0; i--)
        {
            if (!Hotspots[i].Area.Contains(x, y))
                continue;
            index = Hotspots[i].Index;
            return Hotspots[i].Id;
        }
        index = -1;
        return null;
    }

    public void Set(int x, int y, char glyph, Rgb foreground, Rgb? background = null,
        CellStyle style = CellStyle.None, string? link = null)
    {
        if (!clip.Contains(x, y))
            return;
        var index = y * Width + x;
        Detach(x, y);
        if (Ascii && glyph > '~')
            glyph = Fold(glyph);
        Cells[index] = new Cell(glyph, foreground, background ?? Cells[index].Background, style, link);
    }

    public void SetBackground(int x, int y, Rgb background)
    {
        if (!clip.Contains(x, y))
            return;
        var index = y * Width + x;
        Cells[index] = Cells[index] with { Background = background };
    }

    public void Fill(int x, int y, int width, int height, Rgb background, char glyph = ' ', Rgb foreground = default)
    {
        for (var row = Math.Max(y, 0); row < Math.Min(y + height, Height); row++)
        for (var col = Math.Max(x, 0); col < Math.Min(x + width, Width); col++)
            Set(col, row, glyph, foreground, background);
    }

    public void Fill(Rect area, Rgb background) => Fill(area.X, area.Y, area.Width, area.Height, background);

    // Draws text and returns the number of columns used.
    public int Text(int x, int y, string text, Rgb foreground, CellStyle style = CellStyle.None,
        int maxWidth = int.MaxValue, Rgb? background = null, string? link = null)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0)
            return 0;
        text = Bidi.Visual(text);
        var limit = maxWidth == int.MaxValue ? int.MaxValue : x + maxWidth;
        var start = x;
        if (IsSimple(text))
        {
            foreach (var ch in text)
            {
                if (x >= limit)
                    break;
                Set(x++, y, Ascii ? Fold(ch) : ch, foreground, background, style, link);
            }
            return x - start;
        }
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var grapheme = enumerator.GetTextElement();
            var width = DisplayText.GraphemeWidth(grapheme);
            if (width == 0)
                continue;
            if (Ascii && width == 2)
            {
                // Wide symbols and emoji don't survive an ASCII-only terminal.
                grapheme = "?";
                width = 1;
            }
            if (x + width > limit)
                break;
            if (width == 1 && grapheme.Length == 1)
                Set(x, y, Ascii ? Fold(grapheme[0]) : grapheme[0], foreground, background, style, link);
            else
                SetCluster(x, y, grapheme, width, foreground, background, style, link);
            x += width;
        }
        return x - start;
    }

    // --ascii: typographic and drawing symbols that commonly appear in text.
    private static char Fold(char ch) => ch switch
    {
        '•' or '★' or '◆' or '✦' => '*',
        '☆' or '◇' or '·' => '.',
        '│' or '┃' => '|',
        '─' or '━' or '—' or '–' => '-',
        '←' or '◀' => '<',
        '→' or '▶' => '>',
        '↑' => '^',
        '↓' => 'v',
        '“' or '”' => '"',
        '‘' or '’' => '\'',
        '…' => '.',
        '✓' => '+',
        '✗' => 'x',
        _ => ch
    };

    public void Box(Rect area, Rgb border, Rgb? background = null, BoxStyle style = BoxStyle.Rounded)
    {
        if (area.Width < 2 || area.Height < 2)
            return;
        if (background is { } fill)
            Fill(area, fill);
        var (topLeft, topRight, bottomLeft, bottomRight, horizontal, vertical) = Ascii
            ? ('+', '+', '+', '+', '-', '|')
            : style switch
            {
                BoxStyle.Square => ('┌', '┐', '└', '┘', '─', '│'),
                BoxStyle.Heavy => ('┏', '┓', '┗', '┛', '━', '┃'),
                BoxStyle.Double => ('╔', '╗', '╚', '╝', '═', '║'),
                _ => ('╭', '╮', '╰', '╯', '─', '│')
            };
        for (var col = 1; col < area.Width - 1; col++)
        {
            Set(area.X + col, area.Y, horizontal, border);
            Set(area.X + col, area.Bottom - 1, horizontal, border);
        }
        for (var row = 1; row < area.Height - 1; row++)
        {
            Set(area.X, area.Y + row, vertical, border);
            Set(area.Right - 1, area.Y + row, vertical, border);
        }
        Set(area.X, area.Y, topLeft, border);
        Set(area.Right - 1, area.Y, topRight, border);
        Set(area.X, area.Bottom - 1, bottomLeft, border);
        Set(area.Right - 1, area.Bottom - 1, bottomRight, border);
    }

    public void HorizontalLine(int x, int y, int width, Rgb color, char glyph = '─')
    {
        var actual = Ascii && glyph is '─' or '━' or '═' ? '-' : glyph;
        for (var col = 0; col < width; col++)
            Set(x + col, y, actual, color);
    }

    // Darkens an area (modal backdrops, inactive panels).
    public void Dim(Rect area, double amount)
    {
        area = area.Intersect(Bounds);
        for (var row = area.Y; row < area.Bottom; row++)
        for (var col = area.X; col < area.Right; col++)
        {
            var index = row * Width + col;
            var cell = Cells[index];
            Cells[index] = cell with
            {
                Foreground = cell.Foreground.Scale(1 - amount),
                Background = cell.Background.Scale(1 - amount * 0.6),
                Link = null
            };
        }
    }

    public string ToPlainText()
    {
        var builder = new System.Text.StringBuilder();
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var cell = this[x, y];
                if (!cell.IsContinuation)
                    builder.Append(cell.Cluster ?? cell.Glyph.ToString());
            }
            builder.Append('\n');
        }
        return builder.ToString();
    }

    private void SetCluster(int x, int y, string grapheme, int width, Rgb foreground, Rgb? background,
        CellStyle style, string? link)
    {
        if (!clip.Contains(x, y) || (width == 2 && !clip.Contains(x + 1, y)))
            return;
        var index = y * Width + x;
        Detach(x, y);
        if (width == 2)
            Detach(x + 1, y);
        var single = grapheme.Length == 1;
        Cells[index] = new Cell(single ? grapheme[0] : ' ', foreground, background ?? Cells[index].Background,
            style, link, single ? null : grapheme);
        if (width == 2)
            Cells[index + 1] = new Cell(Cell.Continuation, foreground, background ?? Cells[index + 1].Background, style, link);
    }

    // Overwriting half of a wide grapheme would leave the other half dangling.
    private void Detach(int x, int y)
    {
        var index = y * Width + x;
        var cell = Cells[index];
        if (cell.IsContinuation && x > 0)
        {
            var lead = Cells[index - 1];
            Cells[index - 1] = new Cell(' ', lead.Foreground, lead.Background);
        }
        else if (x + 1 < Width && Cells[index + 1].IsContinuation)
        {
            var next = Cells[index + 1];
            Cells[index + 1] = new Cell(' ', next.Foreground, next.Background);
        }
    }

    private static bool IsSimple(string text)
    {
        foreach (var ch in text)
            if (ch < 0x20 || (ch >= 0x0300 && (ch < 0x2010 || ch > 0x25FF || (ch >= 0x2300 && ch <= 0x23FF))))
                return false;
        return true;
    }
}
