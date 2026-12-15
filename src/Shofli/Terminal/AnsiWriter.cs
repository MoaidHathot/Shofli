using System.Text;
using Shofli.Rendering;

namespace Shofli.Terminal;

// Writes only the cells that changed since the previous frame. Native images are
// composited after the text diff; their cells are never rewritten while they stay
// on screen, because a text write would erase the image pixels underneath.
internal sealed class AnsiWriter(ColorMode colors, bool hyperlinks = false, bool synchronizedUpdates = false)
{
    internal const string BeginFrame = "\x1b[?2026h";
    internal const string EndFrame = "\x1b[?2026l";
    private const byte Normal = 0, Protected = 1, Repaint = 2;
    private readonly StringBuilder builder = new(65_536);
    private readonly SixelEncoder sixel = new();
    private Cell[] previous = [];
    private byte[] mask = [];
    private int previousWidth;
    private Cell? style;
    private string? link;
    private List<ImagePlacement> previousImages = [];
    private CellPixels previousImagePixels;
    private bool? previousSixelMode;

    public CellPixels ImagePixels { get; set; } = new(10, 20);
    public bool? SixelDisplayMode { get; set; }
    public bool EmittedNativeImage { get; private set; }
    public string RestoreSixelMode => SixelDisplayMode switch
    {
        true => "\x1b[?80h", false => "\x1b[?80l", _ => "\x1b[?80r"
    };

    // Forces a complete repaint on the next frame (after a modal closes, for example).
    public void Invalidate() => previous = [];

    public string Render(Canvas canvas)
    {
        builder.Clear();
        style = null;
        link = null;
        var cells = canvas.Cells;
        var resized = previous.Length != cells.Length || previousWidth != canvas.Width;
        var everyImageChanged = resized || ImagePixels != previousImagePixels || SixelDisplayMode != previousSixelMode;
        if (mask.Length != cells.Length)
            mask = new byte[cells.Length];
        else
            Array.Clear(mask);
        var stable = new bool[canvas.Images.Count];
        for (var i = 0; i < canvas.Images.Count; i++)
            stable[i] = !everyImageChanged && previousImages.Contains(canvas.Images[i]);
        if (!resized)
        {
            foreach (var old in previousImages)
                if (everyImageChanged || !canvas.Images.Contains(old))
                    Mark(canvas, old, Repaint);
        }
        for (var i = 0; i < canvas.Images.Count; i++)
            Mark(canvas, canvas.Images[i], stable[i] ? Protected : Repaint);

        if (resized)
        {
            previous = new Cell[cells.Length];
            previousWidth = canvas.Width;
            builder.Append("\x1b[0m\x1b[2J");
        }
        bool Changed(int index) => mask[index] != Protected
            && (resized || mask[index] == Repaint || cells[index] != previous[index]);

        for (var y = 0; y < canvas.Height; y++)
        {
            var x = 0;
            while (x < canvas.Width)
            {
                var index = y * canvas.Width + x;
                if (!Changed(index))
                {
                    x++;
                    continue;
                }
                // A changed continuation is redrawn through its leading cell.
                if (cells[index].IsContinuation && x > 0 && mask[index - 1] != Protected)
                {
                    x--;
                    index--;
                }
                CloseLink();
                builder.Append("\x1b[").Append(y + 1).Append(';').Append(x + 1).Append('H');
                do
                {
                    var cell = cells[index];
                    if (cell.IsContinuation)
                        WriteCell(cell with { Glyph = ' ' });
                    else
                        WriteCell(cell);
                    x++;
                    index++;
                    // The terminal already advanced over the second half of a wide grapheme.
                    if (!cell.IsContinuation && x < canvas.Width && cells[index].IsContinuation)
                    {
                        x++;
                        index++;
                    }
                } while (x < canvas.Width && Changed(index));
            }
        }
        CloseLink();
        builder.Append("\x1b[0m");
        for (var i = 0; i < canvas.Images.Count; i++)
        {
            if (stable[i])
                continue;
            var image = canvas.Images[i];
            var matte = cells[image.Y * canvas.Width + image.X].Background;
            var encoded = sixel.Encode(image.Image, image.Columns * ImagePixels.Width, image.Rows * ImagePixels.Height,
                matte, Math.Min(ImagePixels.Width, ImagePixels.Height) * 0.6f);
            builder.Append("\u001b7");
            if (!SixelDisplayMode.HasValue) builder.Append("\x1b[?80s");
            // DECSDM reset = graphics start at the current cursor, not at page 0,0.
            builder.Append("\x1b[?80l\x1b[").Append(image.Y + 1).Append(';').Append(image.X + 1).Append('H');
            builder.Append(encoded).Append(RestoreSixelMode).Append("\u001b8");
            EmittedNativeImage = true;
        }
        previousImages = [.. canvas.Images];
        previousImagePixels = ImagePixels;
        previousSixelMode = SixelDisplayMode;
        cells.CopyTo(previous, 0);
        if (builder.Length == 4)
            return string.Empty;
        if (synchronizedUpdates)
        {
            builder.Insert(0, BeginFrame);
            builder.Append(EndFrame);
        }
        return builder.ToString();
    }

    public string Snapshot(Canvas canvas)
    {
        builder.Clear();
        style = null;
        link = null;
        for (var y = 0; y < canvas.Height; y++)
        {
            for (var x = 0; x < canvas.Width; x++)
            {
                var cell = canvas[x, y];
                if (!cell.IsContinuation)
                    WriteCell(cell);
            }
            CloseLink();
            builder.Append("\x1b[0m\r\n");
            style = null;
        }
        return builder.ToString();
    }

    private void Mark(Canvas canvas, ImagePlacement image, byte value)
    {
        for (var row = Math.Max(0, image.Y); row < Math.Min(canvas.Height, image.Y + image.Rows); row++)
        for (var col = Math.Max(0, image.X); col < Math.Min(canvas.Width, image.X + image.Columns); col++)
        {
            var index = row * canvas.Width + col;
            // A stable image wins over a repaint request from an old, overlapping placement.
            if (value == Protected || mask[index] != Protected)
                mask[index] = value;
        }
    }

    private void WriteCell(Cell cell)
    {
        var previousStyle = style?.Style;
        if (style is null)
            builder.Append("\x1b[0m");
        var bold = (cell.Style & CellStyle.Bold) != 0;
        var dim = (cell.Style & CellStyle.Dim) != 0;
        if (style is null || (previousStyle & (CellStyle.Bold | CellStyle.Dim)) != (cell.Style & (CellStyle.Bold | CellStyle.Dim)))
        {
            builder.Append("\x1b[22m");
            if (bold) builder.Append("\x1b[1m");
            if (dim) builder.Append("\x1b[2m");
        }
        if (style is null || (previousStyle & CellStyle.Italic) != (cell.Style & CellStyle.Italic))
            builder.Append((cell.Style & CellStyle.Italic) != 0 ? "\x1b[3m" : "\x1b[23m");
        if (style is null || (previousStyle & CellStyle.Underline) != (cell.Style & CellStyle.Underline))
            builder.Append((cell.Style & CellStyle.Underline) != 0 ? "\x1b[4m" : "\x1b[24m");
        if (style is null || style.Value.Foreground != cell.Foreground)
            WriteColor(cell.Foreground, false);
        if (style is null || style.Value.Background != cell.Background)
            WriteColor(cell.Background, true);
        if (hyperlinks && link != cell.Link)
        {
            CloseLink();
            if (cell.Link is not null)
            {
                builder.Append("\x1b]8;;").Append(cell.Link).Append("\x1b\\");
                link = cell.Link;
            }
        }
        if (cell.Cluster is not null)
            builder.Append(cell.Cluster);
        else
            builder.Append(cell.Glyph);
        style = cell;
    }

    private void CloseLink()
    {
        if (link is null)
            return;
        builder.Append("\x1b]8;;\x1b\\");
        link = null;
    }

    private void WriteColor(Rgb color, bool background)
    {
        switch (colors)
        {
            case ColorMode.TrueColor:
                builder.Append(background ? "\x1b[48;2;" : "\x1b[38;2;")
                    .Append(color.R).Append(';').Append(color.G).Append(';').Append(color.B).Append('m');
                break;
            case ColorMode.Ansi256:
                builder.Append(background ? "\x1b[48;5;" : "\x1b[38;5;").Append(Palette256(color)).Append('m');
                break;
            case ColorMode.Ansi16:
                var index = Palette16(color);
                builder.Append("\x1b[").Append((background ? 40 : 30) + index % 8 + (index >= 8 ? 60 : 0)).Append('m');
                break;
        }
    }

    private static readonly int[] CubeLevels = [0, 95, 135, 175, 215, 255];
    private static readonly Rgb[] LegacyPalette =
    [
        Rgb.Hex(0x000000), Rgb.Hex(0x800000), Rgb.Hex(0x008000), Rgb.Hex(0x808000),
        Rgb.Hex(0x000080), Rgb.Hex(0x800080), Rgb.Hex(0x008080), Rgb.Hex(0xC0C0C0),
        Rgb.Hex(0x808080), Rgb.Hex(0xFF0000), Rgb.Hex(0x00FF00), Rgb.Hex(0xFFFF00),
        Rgb.Hex(0x0000FF), Rgb.Hex(0xFF00FF), Rgb.Hex(0x00FFFF), Rgb.Hex(0xFFFFFF)
    ];

    internal static int Palette256(Rgb color)
    {
        static int Level(byte value)
        {
            var best = 0;
            for (var i = 1; i < CubeLevels.Length; i++)
                if (Math.Abs(value - CubeLevels[i]) < Math.Abs(value - CubeLevels[best])) best = i;
            return best;
        }
        var r = Level(color.R);
        var g = Level(color.G);
        var b = Level(color.B);
        var cube = new Rgb((byte)CubeLevels[r], (byte)CubeLevels[g], (byte)CubeLevels[b]);
        var gray = Math.Clamp((int)Math.Round(((color.R + color.G + color.B) / 3.0 - 8) / 10), 0, 23);
        var grayValue = (byte)(8 + gray * 10);
        return Distance(color, new Rgb(grayValue, grayValue, grayValue)) < Distance(color, cube)
            ? 232 + gray : 16 + 36 * r + 6 * g + b;
    }

    internal static int Palette16(Rgb color)
    {
        var best = 0;
        for (var i = 1; i < LegacyPalette.Length; i++)
            if (Distance(color, LegacyPalette[i]) < Distance(color, LegacyPalette[best])) best = i;
        return best;
    }

    private static int Distance(Rgb a, Rgb b) => (a.R - b.R) * (a.R - b.R)
        + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B);
}
