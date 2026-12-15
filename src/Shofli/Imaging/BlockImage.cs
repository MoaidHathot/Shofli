using Shofli.Rendering;

namespace Shofli.Imaging;

// Character-cell rendering of photos: 2x4 samples per cell through adaptive quadrant blocks.
internal static class BlockImage
{
    private static readonly Dictionary<(int Image, int Columns, int Rows, bool Ascii), Cell[]> Cache = new();

    public static void Draw(Canvas canvas, Rect area, RgbImage image, Rgb paper)
    {
        if (area.IsEmpty)
            return;
        var key = (image.Id, area.Width, area.Height, canvas.Ascii);
        if (!Cache.TryGetValue(key, out var cells))
        {
            var surface = new PixelSurface(area.Width, area.Height);
            var scaled = image.Cover(surface.Width, surface.Height);
            for (var i = 0; i < surface.Pixels.Length; i++)
            {
                var offset = i * 3;
                surface.Pixels[i] = new System.Numerics.Vector3(scaled.Pixels[offset], scaled.Pixels[offset + 1],
                    scaled.Pixels[offset + 2]) / 255f;
            }
            var sprite = new Canvas(area.Width, area.Height) { Ascii = canvas.Ascii };
            sprite.Clear(paper);
            surface.Present(sprite, 0, 0, paper);
            cells = sprite.Cells.ToArray();
            if (Cache.Count > 96)
                Cache.Clear();
            Cache[key] = cells;
        }
        for (var row = 0; row < area.Height; row++)
        for (var col = 0; col < area.Width; col++)
        {
            var cell = cells[row * area.Width + col];
            canvas.Set(area.X + col, area.Y + row, cell.Glyph, cell.Foreground, cell.Background);
        }
    }
}
