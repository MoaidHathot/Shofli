using Shofli.Rendering;

namespace Shofli.Ui;

internal sealed class Confetti
{
    private const string Glyphs = "▘▝▖▗▪•*+◆▴▾";
    private readonly List<Particle> particles = [];
    private readonly Random random = new(2026);

    private readonly record struct Particle(double X, double Y, double VelocityX, double VelocityY, double Born,
        double Life, double Hue, int Glyph);

    public bool Active(double time) => particles.Count > 0 && particles.Any(p => time - p.Born < p.Life);

    public void Burst(double time, int width, int height, int count)
    {
        for (var i = 0; i < count; i++)
        {
            // Three cannons: left, right, and a fountain from the middle.
            var cannon = i % 3;
            var x = cannon switch { 0 => width * 0.08, 1 => width * 0.92, _ => width * 0.5 };
            var y = cannon == 2 ? height * 0.35 : height * 0.85;
            var speed = 18 + random.NextDouble() * 34;
            var angle = cannon switch
            {
                0 => -Math.PI / 2 + 0.25 + random.NextDouble() * 0.55,
                1 => -Math.PI / 2 - 0.25 - random.NextDouble() * 0.55,
                _ => -Math.PI / 2 + (random.NextDouble() - 0.5) * 1.6
            };
            particles.Add(new Particle(x, y, Math.Cos(angle) * speed * 1.6, Math.Sin(angle) * speed, time + random.NextDouble() * 0.25,
                2.2 + random.NextDouble() * 1.6, random.NextDouble(), random.Next(Glyphs.Length)));
        }
    }

    public void Draw(Canvas c, Theme theme, double time)
    {
        particles.RemoveAll(p => time - p.Born > p.Life);
        foreach (var p in particles)
        {
            var age = time - p.Born;
            if (age < 0)
                continue;
            var drag = Math.Exp(-age * 0.9);
            var x = p.X + p.VelocityX * (1 - drag) / 0.9;
            var y = p.Y + p.VelocityY * (1 - drag) / 0.9 + 9 * age * age;
            var col = (int)Math.Round(x);
            var row = (int)Math.Round(y);
            if (col < 0 || row < 0 || col >= c.Width || row >= c.Height || c.Images.Any(i => i.Contains(col, row)))
                continue;
            var fade = Math.Clamp((p.Life - age) / 0.6, 0, 1);
            var glyph = c.Ascii ? "*+.o"[(p.Glyph + (int)(age * 8)) % 4] : Glyphs[(p.Glyph + (int)(age * 6)) % Glyphs.Length];
            c.Set(col, row, glyph, Rgb.Lerp(c[col, row].Background, theme.Spectrum(p.Hue), fade), style: CellStyle.Bold);
        }
    }
}

internal static class Transitions
{
    // Copies a cell from one of two canvases, keeping both halves of a wide grapheme together.
    private static void Mix(Canvas target, Canvas from, Canvas to, Func<int, int, bool> useTo)
    {
        for (var y = 0; y < target.Height; y++)
        {
            var previous = false;
            for (var x = 0; x < target.Width; x++)
            {
                var index = y * target.Width + x;
                var chooseTo = from.Cells[index].IsContinuation || to.Cells[index].IsContinuation ? previous : useTo(x, y);
                target.Cells[index] = chooseTo ? to.Cells[index] : from.Cells[index];
                previous = chooseTo;
            }
        }
    }

    public static void Wipe(Canvas target, Canvas from, Canvas to, double progress, Theme theme)
    {
        var p = Ease(progress);
        var travel = target.Width + target.Height * 0.8 + 8;
        double Edge(int y) => p * travel - y * 0.8 - 4;
        Mix(target, from, to, (x, y) => x < Edge(y));
        for (var y = 0; y < target.Height; y++)
        {
            var edge = Edge(y);
            for (var x = (int)edge - 1; x <= (int)edge + 1; x++)
            {
                if (x < 0 || x >= target.Width)
                    continue;
                var glow = 1 - Math.Abs(x - edge) / 2;
                var color = theme.Spectrum(y / (double)target.Height * 0.8 + progress);
                target.Cells[y * target.Width + x] = new Cell(target.Ascii ? '#' : glow > 0.6 ? '█' : '▓', color,
                    Rgb.Lerp(theme.Background, color, 0.5));
            }
        }
    }

    // Theater curtains: close over the old scene, hold on a title card, then open on the new one.
    public static void Curtains(Canvas target, Canvas from, Canvas to, double progress, Theme theme, double time)
    {
        const double close = 0.3, hold = 0.55;
        double cover;
        Canvas behind;
        if (progress < close) { cover = Ease(progress / close); behind = from; }
        else if (progress < hold) { cover = 1; behind = to; }
        else { cover = 1 - Ease((progress - hold) / (1 - hold)); behind = to; }
        Array.Copy(behind.Cells, target.Cells, target.Cells.Length);
        var half = target.Width / 2.0;
        var reach = cover * (half + 2);
        var velvet = Rgb.Hex(0x9C1426);
        var gold = Rgb.Hex(0xF5C451);
        for (var y = 0; y < target.Height; y++)
        {
            var sway = Math.Sin(y * 0.35 + time * 3) * 0.6 * (1 - cover);
            for (var x = 0; x < target.Width; x++)
            {
                var fromEdge = x < half ? x : target.Width - 1 - x;
                var limit = reach + sway;
                if (fromEdge > limit)
                    continue;
                var folds = 0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(fromEdge * 1.1 + (x < half ? 0 : 1.7)));
                var light = 0.75 + 0.25 * (1 - y / (double)target.Height);
                var color = velvet.Scale(folds * light);
                var trim = limit - fromEdge < 1;
                target.Cells[y * target.Width + x] = trim
                    ? new Cell(target.Ascii ? '|' : x < half ? '▐' : '▌', gold, color)
                    : new Cell(' ', default, color);
            }
        }
        // A valance with a golden fringe across the top.
        for (var x = 0; x < target.Width; x++)
        {
            var color = velvet.Scale(0.8 + 0.2 * Math.Sin(x * 0.5));
            target.Cells[x] = new Cell(' ', default, color);
            if (target.Height > 1)
                target.Cells[target.Width + x] = new Cell(target.Ascii ? 'v' : x % 2 == 0 ? '▼' : '▾', gold, color.Scale(0.85));
        }
        if (progress >= close * 0.8 && progress < hold + 0.08 && cover > 0.9)
        {
            const string title = "TL;DW";
            var x = (target.Width - PixelFont.Measure(title)) / 2;
            var y = target.Height / 2 - 3;
            var stage = new Canvas(target.Width, target.Height) { Ascii = target.Ascii };
            Array.Copy(target.Cells, stage.Cells, target.Cells.Length);
            PixelFont.Draw(stage, x, y, title, theme, time, TitleEffect.Glitch, shadow: false);
            var caption = "too long; didn't watch. (I did.)";
            stage.Text((target.Width - caption.Length) / 2, y + 6, caption, gold, CellStyle.Italic);
            Array.Copy(stage.Cells, target.Cells, target.Cells.Length);
        }
        target.Images.Clear();
    }

    public static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }
}
