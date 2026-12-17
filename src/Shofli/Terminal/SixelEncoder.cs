using System.Text;
using Shofli.Imaging;
using Shofli.Rendering;

namespace Shofli.Terminal;

// A standard 256-color Sixel encoder: raster attributes, an adaptive (median cut) RGB
// palette per image, six-row bit planes and run-length encoding. No native image
// library or external encoder is needed at runtime.
internal sealed class SixelEncoder
{
    internal const int MaxSide = 2048;
    private readonly Dictionary<(int Image, int Width, int Height, Rgb Matte), string> cache = new();
    private readonly LinkedList<(int Image, int Width, int Height, Rgb Matte)> order = new();

    public string Encode(RgbImage image, int width, int height, Rgb matte, float cornerRadius = 0)
    {
        width = Math.Clamp(width, 1, MaxSide);
        height = Math.Clamp(height, 1, MaxSide);
        var key = (image.Id, width, height, matte);
        if (cache.TryGetValue(key, out var saved))
            return saved;
        var scaled = image.Cover(width, height);
        var palette = BuildPalette(scaled, matte);
        var lookup = BuildLookup(palette);
        var indices = new byte[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = (y * width + x) * 3;
            var r = scaled.Pixels[offset];
            var g = scaled.Pixels[offset + 1];
            var b = scaled.Pixels[offset + 2];
            if (cornerRadius > 0)
            {
                // Rounded corners fade into the panel's matte color.
                var qx = MathF.Max(0, MathF.Abs(x + 0.5f - width / 2f) - (width / 2f - cornerRadius));
                var qy = MathF.Max(0, MathF.Abs(y + 0.5f - height / 2f) - (height / 2f - cornerRadius));
                var coverage = Math.Clamp(cornerRadius - MathF.Sqrt(qx * qx + qy * qy) + 0.5f, 0, 1);
                if (coverage < 1)
                {
                    r = (byte)(matte.R + (r - matte.R) * coverage);
                    g = (byte)(matte.G + (g - matte.G) * coverage);
                    b = (byte)(matte.B + (b - matte.B) * coverage);
                }
            }
            indices[y * width + x] = lookup[(r >> 3) * 1024 + (g >> 3) * 32 + (b >> 3)];
        }

        var output = new StringBuilder(width * height / 2);
        output.Append("\x1bP0;1;0q\"1;1;").Append(width).Append(';').Append(height);
        for (var i = 0; i < palette.Length; i++)
        {
            var color = palette[i];
            output.Append('#').Append(i).Append(";2;").Append(Percent(color.R)).Append(';')
                .Append(Percent(color.G)).Append(';').Append(Percent(color.B));
        }
        var masks = new byte[palette.Length * width];
        var used = new bool[palette.Length];
        for (var row = 0; row < height; row += 6)
        {
            Array.Clear(masks);
            Array.Clear(used);
            for (var dy = 0; dy < 6 && row + dy < height; dy++)
            for (var x = 0; x < width; x++)
            {
                var index = indices[(row + dy) * width + x];
                masks[index * width + x] |= (byte)(1 << dy);
                used[index] = true;
            }
            var first = true;
            for (var color = 0; color < palette.Length; color++)
            {
                if (!used[color]) continue;
                if (!first) output.Append('$');
                first = false;
                output.Append('#').Append(color);
                var offset = color * width;
                var last = width - 1;
                while (last > 0 && masks[offset + last] == 0) last--;
                for (var x = 0; x <= last;)
                {
                    var value = masks[offset + x];
                    var run = 1;
                    while (x + run <= last && masks[offset + x + run] == value) run++;
                    var symbol = (char)('?' + value);
                    if (run >= 4) output.Append('!').Append(run).Append(symbol);
                    else output.Append(symbol, run);
                    x += run;
                }
            }
            if (row + 6 < height) output.Append('-');
        }
        output.Append("\x1b\\");
        var encoded = output.ToString();
        cache[key] = encoded;
        order.AddLast(key);
        // A handful of images and sizes is enough; avoid retaining every resize.
        while (order.Count > 32)
        {
            cache.Remove(order.First!.Value);
            order.RemoveFirst();
        }
        return encoded;
    }

    private static int Percent(byte value) => (value * 100 + 127) / 255;

    private static byte[] BuildLookup(Rgb[] palette)
    {
        var lookup = new byte[32 * 32 * 32];
        for (var r = 0; r < 32; r++)
        for (var g = 0; g < 32; g++)
        for (var b = 0; b < 32; b++)
        {
            var color = new Rgb((byte)(r * 8 + 4), (byte)(g * 8 + 4), (byte)(b * 8 + 4));
            var best = 0;
            var distance = int.MaxValue;
            for (var i = 0; i < palette.Length; i++)
            {
                var p = palette[i];
                var error = (color.R - p.R) * (color.R - p.R) + (color.G - p.G) * (color.G - p.G)
                    + (color.B - p.B) * (color.B - p.B);
                if (error < distance) { distance = error; best = i; }
            }
            lookup[r * 1024 + g * 32 + b] = (byte)best;
        }
        return lookup;
    }

    private sealed record Bin(int R, int G, int B, int Count);

    private sealed class Box(List<Bin> bins)
    {
        public List<Bin> Bins { get; } = bins;
        public int Axis { get; private set; }
        public long Score { get; private set; }
        public int Count { get; private set; }

        public void Measure()
        {
            Count = Bins.Sum(b => b.Count);
            var ranges = new[] { Bins.Max(b => b.R) - Bins.Min(b => b.R),
                Bins.Max(b => b.G) - Bins.Min(b => b.G), Bins.Max(b => b.B) - Bins.Min(b => b.B) };
            Axis = Array.IndexOf(ranges, ranges.Max());
            Score = Bins.Count > 1 ? (long)Count * ranges[Axis] * ranges[Axis] : 0;
        }

        public Rgb Average() => new((byte)(Bins.Sum(b => (long)b.R * b.Count) / Count),
            (byte)(Bins.Sum(b => (long)b.G * b.Count) / Count), (byte)(Bins.Sum(b => (long)b.B * b.Count) / Count));
    }

    private static Rgb[] BuildPalette(RgbImage image, Rgb matte)
    {
        var counts = new int[32768];
        var red = new long[32768];
        var green = new long[32768];
        var blue = new long[32768];
        for (var i = 0; i < image.Width * image.Height; i++)
        {
            var offset = i * 3;
            var r = image.Pixels[offset];
            var g = image.Pixels[offset + 1];
            var b = image.Pixels[offset + 2];
            var bin = (r >> 3) * 1024 + (g >> 3) * 32 + (b >> 3);
            counts[bin]++;
            red[bin] += r;
            green[bin] += g;
            blue[bin] += b;
        }
        var bins = new List<Bin>();
        for (var i = 0; i < counts.Length; i++)
            if (counts[i] > 0)
                bins.Add(new Bin((int)(red[i] / counts[i]), (int)(green[i] / counts[i]), (int)(blue[i] / counts[i]), counts[i]));
        var boxes = new List<Box> { new(bins) };
        boxes[0].Measure();
        while (boxes.Count < 255)
        {
            var largest = boxes.MaxBy(b => b.Score)!;
            if (largest.Score == 0) break;
            largest.Bins.Sort((a, b) => largest.Axis switch { 0 => a.R.CompareTo(b.R), 1 => a.G.CompareTo(b.G), _ => a.B.CompareTo(b.B) });
            var sum = 0;
            var split = 0;
            while (split < largest.Bins.Count - 1 && sum < largest.Count / 2)
                sum += largest.Bins[split++].Count;
            split = Math.Clamp(split, 1, largest.Bins.Count - 1);
            var a = new Box(largest.Bins.GetRange(0, split));
            var b = new Box(largest.Bins.GetRange(split, largest.Bins.Count - split));
            a.Measure();
            b.Measure();
            boxes.Remove(largest);
            boxes.Add(a);
            boxes.Add(b);
        }
        return [matte, .. boxes.Select(b => b.Average())];
    }
}
