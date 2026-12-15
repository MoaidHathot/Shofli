using System.Numerics;

namespace Shofli.Rendering;

// Renders at two samples across and four down each cell. Adaptive quadrant blocks
// preserve sharp silhouettes; ordinary half blocks handle smooth areas.
internal sealed class PixelSurface(int columns, int rows)
{
    private const string Blocks = " ▘▝▀▖▌▞▛▗▚▐▜▄▙▟█";
    public int Columns { get; } = Math.Max(1, columns);
    public int Rows { get; } = Math.Max(1, rows);
    public int Width => Columns * 2;
    public int Height => Rows * 4;
    public Vector3[] Pixels { get; } = new Vector3[Math.Max(1, columns) * Math.Max(1, rows) * 8];

    public void Clear(Vector3 color) => Array.Fill(Pixels, color);

    public void Blend(int x, int y, Vector3 color, float alpha)
    {
        if ((uint)x >= Width || (uint)y >= Height || alpha <= 0)
            return;
        var index = y * Width + x;
        Pixels[index] = alpha >= 1 ? color : Vector3.Lerp(Pixels[index], color, alpha);
    }

    public void Add(int x, int y, Vector3 color)
    {
        if ((uint)x >= Width || (uint)y >= Height)
            return;
        Pixels[y * Width + x] += color;
    }

    public void Glow(float x, float y, Vector3 color, float radius, float intensity)
    {
        var bound = (int)MathF.Ceiling(radius * 2.2f);
        for (var py = Math.Max(0, (int)y - bound); py <= Math.Min(Height - 1, (int)y + bound); py++)
        for (var px = Math.Max(0, (int)x - bound); px <= Math.Min(Width - 1, (int)x + bound); px++)
        {
            var dx = px + 0.5f - x;
            var dy = py + 0.5f - y;
            Pixels[py * Width + px] += color * (MathF.Exp(-(dx * dx + dy * dy) / (radius * radius)) * intensity);
        }
    }

    public void Present(Canvas canvas, int x, int y, Rgb paper)
    {
        Span<Vector3> quadrants = stackalloc Vector3[4];
        for (var row = 0; row < Rows; row++)
        for (var col = 0; col < Columns; col++)
        {
            var index = row * 4 * Width + col * 2;
            quadrants[0] = (Pixels[index] + Pixels[index + Width]) * 0.5f;
            quadrants[1] = (Pixels[index + 1] + Pixels[index + Width + 1]) * 0.5f;
            index += Width * 2;
            quadrants[2] = (Pixels[index] + Pixels[index + Width]) * 0.5f;
            quadrants[3] = (Pixels[index + 1] + Pixels[index + Width + 1]) * 0.5f;
            if (canvas.Ascii)
            {
                var average = (quadrants[0] + quadrants[1] + quadrants[2] + quadrants[3]) * 0.25f;
                var brightness = Vector3.Dot(average, new Vector3(0.2126f, 0.7152f, 0.0722f));
                var glyph = " .:-=+*#%@"[Math.Clamp((int)(brightness * 13), 0, 9)];
                canvas.Set(x + col, y + row, glyph, ToRgb(average * 1.4f), paper);
                continue;
            }
            var mask = 3;
            var error = Fit(quadrants, mask, out var front, out var back);
            for (var candidate = 1; candidate < 8; candidate++)
            {
                // Quiet gradients do not need changing quadrant partitions.
                if (error < 0.0025f) break;
                if (candidate == 3) continue;
                var next = Fit(quadrants, candidate, out var foreground, out var background);
                if (next >= error * 0.92f) continue;
                (mask, error, front, back) = (candidate, next, foreground, background);
            }
            var fg = ToRgb(front);
            var bg = ToRgb(back);
            canvas.Set(x + col, y + row, fg == bg ? ' ' : Blocks[mask], fg, bg);
        }
    }

    private static float Fit(ReadOnlySpan<Vector3> colors, int mask, out Vector3 foreground, out Vector3 background)
    {
        foreground = background = Vector3.Zero;
        var count = 0;
        for (var i = 0; i < 4; i++)
        {
            if ((mask & (1 << i)) != 0) { foreground += colors[i]; count++; }
            else background += colors[i];
        }
        foreground /= count;
        background /= 4 - count;
        var error = 0f;
        for (var i = 0; i < 4; i++)
            error += Vector3.DistanceSquared(colors[i], (mask & (1 << i)) != 0 ? foreground : background);
        return error;
    }

    // Tiny changes in dark gradients do not need a new escape sequence.
    private static Rgb ToRgb(Vector3 color)
    {
        static byte Channel(float value) => (byte)(Math.Clamp((int)(value * 127.5f), 0, 127) * 2);
        return new Rgb(Channel(color.X), Channel(color.Y), Channel(color.Z));
    }
}

// Anti-aliased signed-distance shapes over a PixelSurface, in subpixel coordinates.
internal sealed class Sketch(PixelSurface surface)
{
    public PixelSurface Surface { get; } = surface;
    public int Width => Surface.Width;
    public int Height => Surface.Height;

    public void Circle(float cx, float cy, float radius, Vector3 color, float alpha = 1)
        => Shape(cx - radius, cy - radius, cx + radius, cy + radius, color, alpha,
            (x, y) => MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius);

    public void Ellipse(float cx, float cy, float rx, float ry, Vector3 color, float alpha = 1)
        => Shape(cx - rx, cy - ry, cx + rx, cy + ry, color, alpha, (x, y) =>
        {
            var nx = (x - cx) / rx;
            var ny = (y - cy) / ry;
            var length = MathF.Sqrt(nx * nx + ny * ny);
            return (length - 1) * MathF.Min(rx, ry);
        });

    public void RoundRect(float x0, float y0, float x1, float y1, float radius, Vector3 color, float alpha = 1)
    {
        var cx = (x0 + x1) / 2;
        var cy = (y0 + y1) / 2;
        var hx = (x1 - x0) / 2 - radius;
        var hy = (y1 - y0) / 2 - radius;
        Shape(x0, y0, x1, y1, color, alpha, (x, y) =>
        {
            var qx = MathF.Abs(x - cx) - hx;
            var qy = MathF.Abs(y - cy) - hy;
            var outside = MathF.Sqrt(MathF.Max(qx, 0) * MathF.Max(qx, 0) + MathF.Max(qy, 0) * MathF.Max(qy, 0));
            return outside + MathF.Min(MathF.Max(qx, qy), 0) - radius;
        });
    }

    public void Capsule(float ax, float ay, float bx, float by, float radius, Vector3 color, float alpha = 1)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var lengthSquared = MathF.Max(1e-5f, dx * dx + dy * dy);
        Shape(MathF.Min(ax, bx) - radius, MathF.Min(ay, by) - radius, MathF.Max(ax, bx) + radius,
            MathF.Max(ay, by) + radius, color, alpha, (x, y) =>
            {
                var t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / lengthSquared, 0, 1);
                var px = ax + dx * t - x;
                var py = ay + dy * t - y;
                return MathF.Sqrt(px * px + py * py) - radius;
            });
    }

    public void Ring(float cx, float cy, float radius, float thickness, Vector3 color, float alpha = 1)
        => Shape(cx - radius - thickness, cy - radius - thickness, cx + radius + thickness, cy + radius + thickness,
            color, alpha, (x, y) => MathF.Abs(MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius) - thickness / 2);

    // An arc of a circle between two angles (radians, 0 = right, clockwise in screen space).
    public void Arc(float cx, float cy, float radius, float from, float to, float thickness, Vector3 color, float alpha = 1)
        => Shape(cx - radius - thickness, cy - radius - thickness, cx + radius + thickness, cy + radius + thickness,
            color, alpha, (x, y) =>
            {
                var angle = MathF.Atan2(y - cy, x - cx);
                if (angle < from) angle += MathF.Tau;
                var inside = angle >= from && angle <= to;
                var distance = MathF.Abs(MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius) - thickness / 2;
                return inside ? distance : 99;
            });

    public void Triangle(float ax, float ay, float bx, float by, float cx, float cy, Vector3 color, float alpha = 1)
        => Shape(MathF.Min(ax, MathF.Min(bx, cx)), MathF.Min(ay, MathF.Min(by, cy)), MathF.Max(ax, MathF.Max(bx, cx)),
            MathF.Max(ay, MathF.Max(by, cy)), color, alpha, (x, y) =>
            {
                var e0 = Edge(x, y, ax, ay, bx, by);
                var e1 = Edge(x, y, bx, by, cx, cy);
                var e2 = Edge(x, y, cx, cy, ax, ay);
                return MathF.Max(e0, MathF.Max(e1, e2));
            });

    private static float Edge(float x, float y, float ax, float ay, float bx, float by)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var length = MathF.Max(1e-5f, MathF.Sqrt(dx * dx + dy * dy));
        return ((x - ax) * dy - (y - ay) * dx) / length;
    }

    // An ellipse whose color varies per pixel (gradients, rim light, shading).
    public void EllipseShaded(float cx, float cy, float rx, float ry, Func<float, float, Vector3> color, float alpha = 1)
    {
        var left = Math.Max(0, (int)MathF.Floor(cx - rx) - 1);
        var top = Math.Max(0, (int)MathF.Floor(cy - ry) - 1);
        var right = Math.Min(Width - 1, (int)MathF.Ceiling(cx + rx) + 1);
        var bottom = Math.Min(Height - 1, (int)MathF.Ceiling(cy + ry) + 1);
        for (var y = top; y <= bottom; y++)
        for (var x = left; x <= right; x++)
        {
            var nx = (x + 0.5f - cx) / rx;
            var ny = (y + 0.5f - cy) / ry;
            var d = (MathF.Sqrt(nx * nx + ny * ny) - 1) * MathF.Min(rx, ry);
            var coverage = Math.Clamp(0.5f - d, 0, 1);
            if (coverage > 0)
                Surface.Blend(x, y, color(nx, ny), coverage * alpha);
        }
    }

    // Coverage is evaluated at the pixel center with a one-pixel smooth edge.
    private void Shape(float x0, float y0, float x1, float y1, Vector3 color, float alpha, Func<float, float, float> distance)
    {
        if (alpha <= 0)
            return;
        var left = Math.Max(0, (int)MathF.Floor(x0) - 1);
        var top = Math.Max(0, (int)MathF.Floor(y0) - 1);
        var right = Math.Min(Width - 1, (int)MathF.Ceiling(x1) + 1);
        var bottom = Math.Min(Height - 1, (int)MathF.Ceiling(y1) + 1);
        for (var y = top; y <= bottom; y++)
        for (var x = left; x <= right; x++)
        {
            var d = distance(x + 0.5f, y + 0.5f);
            var coverage = Math.Clamp(0.5f - d, 0, 1);
            if (coverage > 0)
                Surface.Blend(x, y, color, coverage * alpha);
        }
    }
}
