using Shofli.Rendering;
using StbImageWriteSharp;

namespace Shofli.Imaging;

// Tiles frames into one labeled sheet, so a model limited to one image per prompt
// still sees every moment, in order, with its timestamp burned in.
internal static class ImageComposer
{
    public static RgbImage Grid(IReadOnlyList<(RgbImage Image, string Label)> cells, int cellWidth = 480, int cellHeight = 270)
    {
        var columns = cells.Count switch { 1 => 1, <= 4 => 2, <= 9 => 3, <= 16 => 4, <= 25 => 5, _ => 6 };
        var rows = (cells.Count + columns - 1) / columns;
        const int gap = 6;
        var width = columns * cellWidth + (columns + 1) * gap;
        var height = rows * cellHeight + (rows + 1) * gap;
        var pixels = new byte[width * height * 3];
        Array.Fill(pixels, (byte)18);
        for (var i = 0; i < cells.Count; i++)
        {
            var x0 = gap + i % columns * (cellWidth + gap);
            var y0 = gap + i / columns * (cellHeight + gap);
            var scaled = cells[i].Image.Fit(cellWidth, cellHeight);
            var left = x0 + (cellWidth - scaled.Width) / 2;
            var top = y0 + (cellHeight - scaled.Height) / 2;
            for (var y = 0; y < scaled.Height; y++)
                scaled.Pixels.Slice(y * scaled.Width * 3, scaled.Width * 3).CopyTo(pixels.AsSpan(((top + y) * width + left) * 3));
            Label(pixels, width, x0 + 8, y0 + 8, cells[i].Label);
        }
        return new RgbImage(width, height, pixels);
    }

    public static void SaveJpeg(RgbImage image, string path, int quality = 85)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        new ImageWriter().WriteJpg(image.Pixels.ToArray(), image.Width, image.Height, ColorComponents.RedGreenBlue, stream, quality);
    }

    // Burns "#1 2:15" in the pixel font (3x scale) on a dark plate.
    private static void Label(byte[] pixels, int width, int x, int y, string text)
    {
        const int scale = 3;
        var plateWidth = text.Length * 6 * scale + 2 * scale;
        var plateHeight = 7 * scale + 2 * scale;
        for (var py = 0; py < plateHeight; py++)
        for (var px = 0; px < plateWidth; px++)
        {
            var offset = ((y + py) * width + x + px) * 3;
            if (offset + 2 >= pixels.Length) continue;
            pixels[offset] = (byte)(pixels[offset] / 4);
            pixels[offset + 1] = (byte)(pixels[offset + 1] / 4);
            pixels[offset + 2] = (byte)(pixels[offset + 2] / 4);
        }
        for (var i = 0; i < text.Length; i++)
        {
            if (PixelFont.Bitmap(text[i]) is not { } rows)
                continue;
            for (var row = 0; row < 7; row++)
            for (var col = 0; col < 5; col++)
            {
                if (rows[row][col] != '1') continue;
                for (var sy = 0; sy < scale; sy++)
                for (var sx = 0; sx < scale; sx++)
                {
                    var px = x + scale + (i * 6 + col) * scale + sx;
                    var py = y + scale + row * scale + sy;
                    var offset = (py * width + px) * 3;
                    if (offset + 2 >= pixels.Length) continue;
                    pixels[offset] = 255;
                    pixels[offset + 1] = 214;
                    pixels[offset + 2] = 110;
                }
            }
        }
    }
}
