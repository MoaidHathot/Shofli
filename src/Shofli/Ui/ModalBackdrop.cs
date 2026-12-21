using System.Buffers;

namespace Shofli.Ui;

// Sixel sits above the text layer. Keep only the pieces outside the dialog,
// sampled from the original on-screen image (never stretch it to the gap).
internal sealed class ModalBackdrop
{
    private const double DimAmount = .55;
    private readonly List<ImagePlacement> originals = [], visible = [];
    private Rect dialog;
    private CellPixels pixels;

    public void Clear()
    {
        originals.Clear();
        visible.Clear();
    }

    public void Apply(Canvas canvas, Rect box, CellPixels cell)
    {
        // Keep at most one backdrop. Reuse image identities while typing so
        // Masrah can protect unchanged cells and skip all image transmission.
        if (dialog != box || pixels != cell || !originals.SequenceEqual(canvas.Images))
        {
            Clear();
            dialog = box;
            pixels = cell;
            originals.AddRange(canvas.Images);
            foreach (var image in originals) Slice(image);
        }
        canvas.Dim(canvas.Bounds, DimAmount);
        canvas.Images.AddRange(visible);
        canvas.Hotspots.Clear();
    }

    private void Slice(ImagePlacement image)
    {
        var area = image.Bounds;
        var cut = area.Intersect(dialog);
        if (cut == area) return;
        var raster = image.Image.Resize(area.Width * pixels.Width, area.Height * pixels.Height, image.Fit, image.Matte);
        if (cut.IsEmpty)
        {
            Add(area, image.CornerRadius);
            return;
        }
        Add(new Rect(area.X, area.Y, area.Width, cut.Y - area.Y));
        Add(new Rect(area.X, cut.Bottom, area.Width, area.Bottom - cut.Bottom));
        Add(new Rect(area.X, cut.Y, cut.X - area.X, cut.Height));
        Add(new Rect(cut.Right, cut.Y, area.Right - cut.Right, cut.Height));

        void Add(Rect part, float radius = 0)
        {
            if (part.IsEmpty) return;
            var x = (part.X - area.X) * pixels.Width;
            var y = (part.Y - area.Y) * pixels.Height;
            var width = part.Width * pixels.Width;
            var height = part.Height * pixels.Height;
            int stride = width * 3;
            var scratch = ArrayPool<byte>.Shared.Rent(stride * height);
            try
            {
                for (int row = 0; row < height; row++)
                {
                    var source = raster.Pixels.Slice(((y + row) * raster.Width + x) * 3, stride);
                    var target = scratch.AsSpan(row * stride, stride);
                    for (int i = 0; i < stride; i++) target[i] = (byte)(source[i] * (1 - DimAmount));
                }
                var crop = new RgbImage(width, height, scratch.AsSpan(0, stride * height));
                visible.Add(new ImagePlacement(part.X, part.Y, part.Width, part.Height, crop,
                    ImageFit.Stretch, image.Matte.Scale(1 - DimAmount * .6), radius));
            }
            finally { ArrayPool<byte>.Shared.Return(scratch); }
        }
    }
}
