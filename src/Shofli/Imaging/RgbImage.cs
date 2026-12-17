using System.Numerics;
using Shofli.Rendering;
using StbImageSharp;

namespace Shofli.Imaging;

internal sealed class RgbImage
{
    private static int nextId;
    private readonly Dictionary<(int Width, int Height), RgbImage> scaled = new();
    private Rgb? average;

    public RgbImage(int width, int height, byte[] pixels)
    {
        if (width < 1 || height < 1 || pixels.Length < width * height * 3)
            throw new ArgumentException("Invalid image buffer.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
        Id = Interlocked.Increment(ref nextId);
    }

    public int Id { get; }
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public static RgbImage? TryDecode(byte[] data)
    {
        try
        {
            var result = ImageResult.FromMemory(data, ColorComponents.RedGreenBlue);
            return result.Width > 0 && result.Height > 0 ? new RgbImage(result.Width, result.Height, result.Data) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException
            or NotSupportedException or OverflowException)
        {
            return null;
        }
    }

    public static async Task<RgbImage?> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            return TryDecode(bytes);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Rgb GetPixel(int x, int y)
    {
        var offset = (y * Width + x) * 3;
        return new Rgb(Pixels[offset], Pixels[offset + 1], Pixels[offset + 2]);
    }

    public Vector3 Sample(float u, float v)
    {
        var x = Math.Clamp(u * (Width - 1), 0, Width - 1);
        var y = Math.Clamp(v * (Height - 1), 0, Height - 1);
        var left = (int)x;
        var top = (int)y;
        var right = Math.Min(Width - 1, left + 1);
        var bottom = Math.Min(Height - 1, top + 1);
        return Vector3.Lerp(Vector3.Lerp(Pixel(left, top), Pixel(right, top), x - left),
            Vector3.Lerp(Pixel(left, bottom), Pixel(right, bottom), x - left), y - top);
    }

    public Rgb Average
    {
        get
        {
            if (average is { } known)
                return known;
            var small = Cover(4, 4);
            long r = 0, g = 0, b = 0;
            for (var i = 0; i < small.Pixels.Length; i += 3)
            {
                r += small.Pixels[i];
                g += small.Pixels[i + 1];
                b += small.Pixels[i + 2];
            }
            var count = small.Pixels.Length / 3;
            average = new Rgb((byte)(r / count), (byte)(g / count), (byte)(b / count));
            return average.Value;
        }
    }

    // Crops to the target aspect ratio (centered) and box-filters down, so a 1280x720
    // thumbnail becomes a crisp 60x34 sprite instead of an aliased point sample.
    public RgbImage Fit(int width, int height)
    {
        var scale = Math.Min((double)width / Width, (double)height / Height);
        return Cover(Math.Clamp((int)Math.Round(Width * scale), 1, width), Math.Clamp((int)Math.Round(Height * scale), 1, height));
    }

    public RgbImage Cover(int width, int height)
    {
        width = Math.Clamp(width, 1, 4096);
        height = Math.Clamp(height, 1, 4096);
        lock (scaled)
        {
            if (scaled.TryGetValue((width, height), out var cached))
                return cached;
        }
        var targetAspect = width / (double)height;
        var sourceAspect = Width / (double)Height;
        double sx = 0, sy = 0, sw = Width, sh = Height;
        if (sourceAspect > targetAspect)
        {
            sw = Height * targetAspect;
            sx = (Width - sw) / 2;
        }
        else
        {
            sh = Width / targetAspect;
            sy = (Height - sh) / 2;
        }
        var output = new byte[width * height * 3];
        var stepX = sw / width;
        var stepY = sh / height;
        for (var ty = 0; ty < height; ty++)
        {
            var y0 = sy + ty * stepY;
            var y1 = y0 + stepY;
            var rowStart = Math.Clamp((int)y0, 0, Height - 1);
            var rowEnd = Math.Clamp((int)Math.Ceiling(y1), rowStart + 1, Height);
            for (var tx = 0; tx < width; tx++)
            {
                var x0 = sx + tx * stepX;
                var x1 = x0 + stepX;
                var colStart = Math.Clamp((int)x0, 0, Width - 1);
                var colEnd = Math.Clamp((int)Math.Ceiling(x1), colStart + 1, Width);
                long r = 0, g = 0, b = 0, count = 0;
                for (var y = rowStart; y < rowEnd; y++)
                {
                    var offset = (y * Width + colStart) * 3;
                    for (var x = colStart; x < colEnd; x++, offset += 3)
                    {
                        r += Pixels[offset];
                        g += Pixels[offset + 1];
                        b += Pixels[offset + 2];
                        count++;
                    }
                }
                var target = (ty * width + tx) * 3;
                output[target] = (byte)(r / count);
                output[target + 1] = (byte)(g / count);
                output[target + 2] = (byte)(b / count);
            }
        }
        var result = new RgbImage(width, height, output);
        lock (scaled)
        {
            if (scaled.Count >= 12)
                scaled.Clear();
            scaled[(width, height)] = result;
        }
        return result;
    }

    private Vector3 Pixel(int x, int y)
    {
        var offset = (y * Width + x) * 3;
        return new Vector3(Pixels[offset], Pixels[offset + 1], Pixels[offset + 2]) / 255f;
    }
}
