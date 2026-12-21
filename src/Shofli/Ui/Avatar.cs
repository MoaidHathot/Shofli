using System.Numerics;
using Shofli.Imaging;
using Shofli.Rendering;

namespace Shofli.Ui;

internal enum Mood { Idle, Eager, Tuning, Watching, Thinking, Done, Error }

// Shofli's mascot: a little critter glued to its CRT, drawn procedurally with
// anti-aliased shapes, lit by whatever is on the TV. The same drawing can be
// sampled at 2x4 per cell or directly at the terminal's physical resolution.
internal sealed class Avatar
{
    private const float VirtualWidth = 64;
    private const float VirtualHeight = 52;
    private const float ShadesDuration = .75f, TossPeriod = 2.6f, TossDuration = .65f;
    // One popcorn cycle fits in Masrah's 32-packet Sixel cache. Reusing the
    // same RGB images lets the writer replay poses without requantizing them.
    private const int Poses = 30;
    private const int MaxLoopBytes = 10 * 1024 * 1024;
    private const int MaxPixelsPerSecond = 3_000_000;
    private static readonly Vector3 White = new(0.97f, 0.97f, 1f);
    private Sketch? cells, pixels;
    private RgbImage? portrait;
    private (Theme Theme, RgbImage? Screen, Mood Mood, bool Excited, Vector2 Focus, double Jump) portraitSource;
    private readonly RgbImage?[] loop = new RgbImage?[Poses];
    private long lastPose;
    private Vector2 look;
    private double previous;
    private RgbImage? lastScreen;
    private double screenChangedAt = -10;

    public Mood Mood { get; private set; } = Mood.Idle;
    public double MoodSince { get; private set; }
    public RgbImage? Screen { get; set; }
    public Vector2 Focus { get; set; }
    public bool Excited { get; set; }
    public double JumpAt { get; private set; } = -10;

    public void SetMood(Mood mood, double time)
    {
        if (mood == Mood)
            return;
        Mood = mood;
        MoodSince = time;
    }

    public void Jump(double time) => JumpAt = time;

    // A 64-column Sixel portrait can take a whole frame to paint and encode.
    // Budget for a 13:32 sidebar portrait before layout, including during wipes.
    public static int SidebarLimit(ImageProtocol? protocol, CellPixels cell)
    {
        if (protocol != ImageProtocol.Sixel || !cell.IsValid) return 64;
        double cells = 110_000d / (cell.Width * cell.Height);
        return Math.Clamp((int)Math.Sqrt(cells * 32 / 13), 34, 64);
    }

    private static Sketch Buffer(ref Sketch? buffer, int columns, int rows)
    {
        if (buffer is null || buffer.Surface.Columns != columns || buffer.Surface.Rows != rows)
            buffer = new Sketch(new PixelSurface(columns, rows));
        return buffer;
    }

    public void Draw(Canvas canvas, Rect area, SceneContext ctx)
    {
        if (area.Width < 6 || area.Height < 4) return;
        var cell = ctx.ImagePixels;
        int width = area.Width * cell.Width, height = area.Height * cell.Height;
        if (ctx.Protocol != ImageProtocol.Sixel || canvas.Ascii || canvas.Monochrome ||
            !cell.IsValid || width > ImageGeometry.SixelLimit || height > ImageGeometry.SixelLimit ||
            area.Intersect(canvas.Clip) != area)
        {
            var art = Buffer(ref cells, area.Width, area.Height);
            Paint(art, art.Width, art.Height, ctx);
            art.Surface.Present(canvas, area.X, area.Y, ctx.Paper);
            return;
        }

        var source = (ctx.ArtTheme, Screen, Mood, Excited, Focus, JumpAt);
        bool sameSize = portrait?.Width == width && portrait.Height == height;
        bool sameSource = sameSize && portraitSource == source;
        // Deliver a burst of typing immediately instead of competing with it
        // for the terminal stream. The GO jump still responds on the same turn.
        var editing = (Mood is Mood.Idle or Mood.Eager) && ctx.Time - JumpAt > .55 &&
            ctx.Time - Math.Max(ctx.State.Url.ChangedAt, ctx.State.Question.ChangedAt) < .15;
        bool defer = !ctx.Snapshot && (editing || (Mood == Mood.Done && ctx.MomentSlide < 1));
        // A steady cadence avoids the visible 4 fps idle / 12 fps moving jumps.
        // Bound work for very large fonts and give navigation priority over decoration.
        double rate = Math.Min(Poses / (double)TossPeriod, (double)MaxPixelsPerSecond / (width * height));
        long pose = (long)(ctx.Time * rate);
        bool due = !ctx.Snapshot && lastPose != pose;
        if (portrait is not null && ((sameSize && defer) || (sameSource && !due)))
        {
            ctx.Image(canvas, area, portrait);
            return;
        }
        if (!sameSource) Array.Clear(loop);
        // Only the settled verdict repeats. The other moods follow input,
        // change expressions, or show live footage on the miniature TV.
        bool reuse = Mood == Mood.Done && !ctx.Snapshot && ctx.Time - MoodSince >= ShadesDuration &&
            width * height <= MaxLoopBytes / (3 * Poses);
        int index = (int)(pose % Poses);
        if (reuse && loop[index] is { } cached) portrait = cached;
        else
        {
            var s = Buffer(ref pixels, (width + 1) / 2, (height + 3) / 4);
            Paint(s, width, height, ctx, reuse ? index : null);
            portrait = RgbImage.FromSurface(s.Surface, new Rect(0, 0, width, height));
            if (reuse) loop[index] = portrait;
        }
        portraitSource = source;
        lastPose = pose;
        ctx.Image(canvas, area, portrait);
    }

    private void Paint(Sketch s, int width, int height, SceneContext ctx, int? loopPose = null)
    {
        var theme = ctx.ArtTheme;
        var time = ctx.Time;
        var surface = s.Surface;
        // A pose missed during navigation may first be drawn several cycles
        // later. Sample it at its own phase so it still joins its neighbors.
        var t = loopPose is { } iPose ? iPose * TossPeriod / Poses : (float)time;
        var phase = t * (MathF.Tau / TossPeriod);
        var dt = (float)Math.Clamp(time - previous, 0, 0.1);
        previous = time;
        if (!ReferenceEquals(Screen, lastScreen))
        {
            lastScreen = Screen;
            screenChangedAt = time;
        }

        var scale = MathF.Min(width / VirtualWidth, height / VirtualHeight);
        var ox = (width - VirtualWidth * scale) / 2;
        var oy = (height - VirtualHeight * scale) / 2;
        float X(float v) => ox + v * scale;
        float Y(float v) => oy + v * scale;
        float L(float v) => v * scale;

        var primary = theme.Primary.ToVector();
        var secondary = theme.Secondary.ToVector();
        var accent = theme.Accent.ToVector();
        var ink = theme.Background.ToVector() * 0.8f;
        var background = theme.Panel.ToVector();

        // Backdrop: soft vertical falloff, twinkles and a floor.
        for (var py = 0; py < height; py++)
        {
            var v = py / (float)height;
            var row = background * (1.06f - v * 0.16f);
            surface.Row(py).Fill(row);
        }
        for (var i = 0; i < 7; i++)
        {
            var sx = X(4 + Hash(i * 13) * 56);
            var sy = Y(2 + Hash(i * 29) * 14);
            var lightTime = Mood == Mood.Done ? phase : t * (0.8f + Hash(i) * 0.9f);
            var twinkle = MathF.Pow(MathF.Max(0, MathF.Sin(lightTime + i * 2.1f)), 6);
            surface.Glow(sx, sy, Vector3.Lerp(secondary, White, 0.4f), L(0.7f), 0.08f + twinkle * 0.5f);
        }
        s.Ellipse(X(33), Y(47.5f), L(29), L(3.2f), background * 0.72f, 0.9f);

        // The TV and what's on it.
        var screenColor = DrawTelevision(s, X, Y, L, theme, t, ctx.Snapshot ? 1 : (float)(time - screenChangedAt));
        var screenCenter = new Vector2(X(15), Y(28));
        surface.Glow(screenCenter.X + L(6), screenCenter.Y, screenColor, L(15), 0.10f);

        // The critter.
        var jump = (float)Math.Clamp((time - JumpAt) / 0.55, 0, 1);
        var hop = jump is > 0 and < 1 ? -MathF.Sin(jump * MathF.PI) * 7 : 0;
        var eager = Mood == Mood.Eager || Excited;
        var bob = MathF.Sin(Mood == Mood.Done ? phase : t * (eager ? 6.5f : 2.2f)) * (eager ? 0.9f : 0.5f) + hop;
        var cx = 44f;
        var cy = 31f + bob;

        s.Ellipse(X(38), Y(45.2f + Math.Min(0, hop) * 0.15f), L(3.4f), L(1.9f), Vector3.Lerp(secondary, ink, 0.35f));
        s.Ellipse(X(50), Y(45.2f + Math.Min(0, hop) * 0.15f), L(3.4f), L(1.9f), Vector3.Lerp(secondary, ink, 0.35f));
        var tipGlow = (MathF.Sin(Mood is Mood.Thinking or Mood.Tuning ? t * 12 : phase) + 1) / 2;
        foreach (var (baseX, tipX, offset) in new[] { (40f, 36.5f, 0f), (48f, 51.5f, 1.7f) })
        {
            var sway = MathF.Sin(phase + offset) * 0.8f;
            s.Capsule(X(baseX), Y(cy - 12), X(tipX + sway), Y(cy - 20.5f), L(0.55f), Vector3.Lerp(secondary, ink, 0.25f));
            var lit = Mood == Mood.Thinking && offset > 0 ? 1 - tipGlow : tipGlow;
            s.Circle(X(tipX + sway), Y(cy - 20.5f), L(1.35f), Vector3.Lerp(accent, White, 0.25f + 0.3f * lit));
            surface.Glow(X(tipX + sway), Y(cy - 20.5f), accent, L(2.6f), 0.12f + 0.25f * lit);
        }
        var rim = screenColor;
        s.EllipseShaded(X(cx), Y(cy), L(12.5f), L(14f), (nx, ny) =>
        {
            var color = Vector3.Lerp(primary, secondary, Math.Clamp((ny + 1) * 0.55f, 0, 1));
            var light = 0.84f + 0.2f * MathF.Max(0, -ny) - 0.32f * MathF.Pow(MathF.Max(0, nx), 2);
            var spill = MathF.Pow(MathF.Max(0, -nx), 3) * 0.55f;
            var gloss = MathF.Exp(-((nx + 0.38f) * (nx + 0.38f) * 18 + (ny + 0.55f) * (ny + 0.55f) * 22)) * 0.35f;
            return color * light + rim * spill + new Vector3(gloss);
        });
        s.Ellipse(X(cx + 0.8f), Y(cy + 5.5f), L(7.2f), L(6.8f), Vector3.Lerp(primary, White, 0.55f), 0.28f);
        s.Ellipse(X(cx - 8.5f), Y(cy + 0.4f), L(2.2f), L(1.3f), accent, 0.38f);
        s.Ellipse(X(cx + 8.5f), Y(cy + 0.4f), L(2.2f), L(1.3f), accent, 0.38f);

        DrawFace(s, X, Y, L, cx, cy, t, dt, ink);
        DrawAccessories(s, X, Y, L, cx, cy, t, (float)(time - MoodSince), ink, accent, primary);
        if (Mood is Mood.Watching or Mood.Thinking or Mood.Done)
            DrawPopcorn(s, X, Y, L, cx, cy, t);
        if (Mood == Mood.Thinking)
            DrawThought(s, X, Y, L, cx, cy, t, ink);
        if (Mood == Mood.Error)
        {
            for (var i = 0; i < 3; i++)
            {
                var angle = t * 3 + i * MathF.Tau / 3;
                s.Circle(X(cx + MathF.Cos(angle) * 7), Y(cy - 15 + MathF.Sin(angle) * 2), L(0.9f), Vector3.Lerp(accent, White, 0.4f));
            }
            s.Ellipse(X(cx + 9), Y(cy - 9), L(1.1f), L(1.6f), new Vector3(0.6f, 0.85f, 1f), 0.9f);
        }
    }

    private Vector3 DrawTelevision(Sketch s, Func<float, float> X, Func<float, float> Y, Func<float, float> L,
        Theme theme, float t, float sinceChange)
    {
        var surface = s.Surface;
        var body = Vector3.Lerp(theme.Surface.ToVector(), theme.Muted.ToVector(), 0.32f);
        var accent = theme.Accent.ToVector();
        s.Capsule(X(12), Y(17.5f), X(7), Y(9.5f), L(0.55f), body * 1.2f);
        s.Capsule(X(18), Y(17.5f), X(23), Y(9.5f), L(0.55f), body * 1.2f);
        s.Circle(X(7), Y(9.5f), L(1.2f), accent);
        s.Circle(X(23), Y(9.5f), L(1.2f), accent);
        s.Capsule(X(8), Y(43), X(6.2f), Y(47), L(0.8f), body * 0.8f);
        s.Capsule(X(22), Y(43), X(23.8f), Y(47), L(0.8f), body * 0.8f);
        s.RoundRect(X(2.5f), Y(17), X(27.5f), Y(44), L(3.2f), body);
        s.RoundRect(X(2.5f), Y(17), X(27.5f), Y(19.5f), L(1.5f), Vector3.Lerp(body, Vector3.One, 0.18f), 0.6f);
        s.RoundRect(X(5.2f), Y(19.8f), X(24.8f), Y(36.8f), L(2.2f), new Vector3(0.03f, 0.04f, 0.06f));
        s.Circle(X(8.5f), Y(40), L(1.25f), body * 0.55f);
        s.Circle(X(12.2f), Y(40), L(1.25f), body * 0.55f);
        for (var i = 0; i < 3; i++)
            s.Capsule(X(16.5f), Y(38.6f + i * 1.4f), X(23.5f), Y(38.6f + i * 1.4f), L(0.35f), body * 0.6f);
        var led = Mood == Mood.Error ? new Vector3(1, 0.25f, 0.3f)
            : Mood is Mood.Idle or Mood.Eager ? new Vector3(1, 0.7f, 0.2f) * (0.6f + 0.4f * MathF.Sin(t * 3)) : new Vector3(0.35f, 1, 0.55f);
        s.Circle(X(25.2f), Y(42.2f), L(0.55f), led);

        var x0 = (int)MathF.Ceiling(X(6.1f));
        var y0 = (int)MathF.Ceiling(Y(20.7f));
        var x1 = (int)MathF.Floor(X(23.9f));
        var y1 = (int)MathF.Floor(Y(35.9f));
        var width = Math.Max(1, x1 - x0);
        var height = Math.Max(1, y1 - y0);
        var picture = Screen is { } image && Mood is Mood.Watching or Mood.Thinking or Mood.Done ? image.Cover(width, height) : null;
        var tick = (int)(t * 24);
        var sum = Vector3.Zero;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var u = (x + 0.5f) / width;
            var v = (y + 0.5f) / height;
            Vector3 color;
            if (Mood == Mood.Error)
                color = Bars(u, v, t);
            else if (Mood == Mood.Tuning || (picture is not null && Mood != Mood.Done && sinceChange < 0.22f))
                color = new Vector3(0.12f + 0.75f * Hash(x * 7919 + y * 104729 + tick * 15485863));
            else if (picture is not null)
            {
                var offset = (y * width + x) * 3;
                color = new Vector3(picture.Pixels[offset], picture.Pixels[offset + 1], picture.Pixels[offset + 2]) / 255f;
                if (Mood == Mood.Thinking)
                {
                    // A VHS "rewind" band rolls up the dimmed picture.
                    var band = MathF.Exp(-MathF.Pow((v + t * 0.9f) % 1.3f - 0.5f, 2) * 90);
                    color = color * 0.45f + new Vector3(band * 0.55f);
                }
                else if (Mood == Mood.Done)
                    color = Vector3.Lerp(color, theme.Spectrum(u * 0.5 + t / TossPeriod).ToVector(), 0.25f);
            }
            else if (Mood is Mood.Watching or Mood.Thinking or Mood.Done)
                color = theme.Spectrum(u * 0.6 + v * 0.2 + (Mood == Mood.Done ? t / TossPeriod : t * 0.08)).ToVector() * 0.85f;
            else
            {
                // Standby: a pulsing play button on a dark screen.
                var tx = u - 0.42f;
                var ty = v - 0.5f;
                var inside = tx > 0 && tx < 0.26f && MathF.Abs(ty) < (0.26f - tx) * 0.9f;
                var pulse = 0.55f + 0.45f * MathF.Sin(t * 3);
                color = inside ? theme.Primary.ToVector() * pulse : new Vector3(0.05f, 0.07f, 0.1f);
            }
            // Scanlines and a vignette sell the CRT.
            var vignette = 1 - 0.55f * (MathF.Pow(MathF.Abs(u - 0.5f) * 2, 4) + MathF.Pow(MathF.Abs(v - 0.5f) * 2, 4));
            color *= (y % 2 == 0 ? 1 : 0.82f) * vignette;
            sum += color;
            surface.Blend(x0 + x, y0 + y, color, 1);
        }
        s.RoundRect(X(6.1f), Y(20.7f), X(11), Y(23.5f), L(1.5f), Vector3.One, 0.08f);
        return sum / (width * height);
    }

    private void DrawFace(Sketch s, Func<float, float> X, Func<float, float> Y, Func<float, float> L,
        float cx, float cy, float t, float dt, Vector3 ink)
    {
        var saccade = Math.Floor(t / 1.15);
        var jitter = new Vector2(Hash((int)saccade) * 2 - 1, Hash((int)saccade + 77) * 2 - 1);
        var target = Mood switch
        {
            Mood.Watching or Mood.Tuning => new Vector2(-0.9f, 0.1f) + jitter * 0.18f,
            Mood.Thinking => new Vector2(MathF.Sin(t * 0.8f) * 0.65f, -0.85f),
            Mood.Done or Mood.Error => Vector2.Zero,
            _ => Focus + jitter * (Excited ? 0.08f : 0.25f)
        };
        look = Vector2.Lerp(look, target, 1 - MathF.Exp(-dt * 10));

        var cycle = Math.Floor(t / 3.3);
        var phase = t - cycle * 3.3 - Hash((int)cycle + 5) * 2.2;
        var blink = phase is >= 0 and < 0.18 ? MathF.Sin((float)(phase / 0.18) * MathF.PI) : 0;
        if (Mood == Mood.Done) blink = 0;

        foreach (var ex in new[] { cx - 4.5f, cx + 4.5f })
        {
            var ey = cy - 5;
            if (Mood == Mood.Error)
            {
                s.Capsule(X(ex - 2), Y(ey - 2), X(ex + 2), Y(ey + 2), L(0.6f), ink);
                s.Capsule(X(ex - 2), Y(ey + 2), X(ex + 2), Y(ey - 2), L(0.6f), ink);
                continue;
            }
            var open = 1 - blink * 0.92f;
            s.Ellipse(X(ex), Y(ey), L(4.1f), L(4.7f * open), White);
            if (open < 0.25f)
                continue;
            var pupil = new Vector2(ex + look.X * 1.6f, ey + look.Y * 1.9f);
            s.Circle(X(pupil.X), Y(pupil.Y), L(2.2f), ink);
            s.Circle(X(pupil.X - 0.8f), Y(pupil.Y - 0.9f), L(Excited || Mood == Mood.Eager ? 1.05f : 0.75f), White);
            if (Excited || Mood == Mood.Eager)
                s.Circle(X(pupil.X + 0.7f), Y(pupil.Y + 0.6f), L(0.4f), White);
        }

        var my = cy + 3.2f;
        switch (Mood)
        {
            case Mood.Watching:
                var chew = MathF.Max(0, MathF.Sin(t * 9)) * (Chewing(t) ? 1 : 0);
                if (chew > 0.05f)
                    s.Ellipse(X(cx), Y(my + 0.4f), L(1.6f), L(0.6f + chew * 1.1f), ink);
                else
                    s.Arc(X(cx), Y(my - 1.2f), L(2.4f), 0.25f * MathF.PI, 0.75f * MathF.PI, L(0.9f), ink);
                break;
            case Mood.Tuning:
            case Mood.Error:
                s.Ellipse(X(cx), Y(my + 0.5f), L(1.2f), L(1.4f), ink);
                break;
            case Mood.Thinking:
                s.Capsule(X(cx - 1.8f), Y(my + 0.4f), X(cx + 1.6f), Y(my - 0.1f), L(0.55f), ink);
                break;
            case Mood.Done:
                s.Arc(X(cx), Y(my - 2.2f), L(4f), 0.15f * MathF.PI, 0.85f * MathF.PI, MathF.Max(1.35f, L(1.1f)), ink);
                break;
            default:
                s.Arc(X(cx), Y(my - 1.4f), L(Excited || Mood == Mood.Eager ? 3.1f : 2.6f), 0.2f * MathF.PI, 0.8f * MathF.PI, L(0.9f), ink);
                break;
        }
    }

    private void DrawAccessories(Sketch s, Func<float, float> X, Func<float, float> Y, Func<float, float> L,
        float cx, float cy, float t, float sinceMood, Vector3 ink, Vector3 accent, Vector3 primary)
    {
        var ey = cy - 5;
        if (Mood is Mood.Watching or Mood.Thinking)
        {
            // Cinema 3D glasses.
            s.Capsule(X(cx - 9.6f), Y(ey - 0.4f), X(cx + 9.6f), Y(ey - 0.4f), L(0.55f), ink);
            s.RoundRect(X(cx - 8.9f), Y(ey - 3.5f), X(cx - 0.6f), Y(ey + 3.3f), L(1.4f), new Vector3(1f, 0.2f, 0.25f), 0.5f);
            s.RoundRect(X(cx + 0.6f), Y(ey - 3.5f), X(cx + 8.9f), Y(ey + 3.3f), L(1.4f), new Vector3(0.2f, 0.85f, 1f), 0.5f);
        }
        if (Mood == Mood.Done)
        {
            // Deal with it: the shades slide down and land with a little bounce.
            var p = Math.Clamp(sinceMood / ShadesDuration, 0, 1);
            var drop = p < 1 ? -14 * MathF.Pow(1 - p, 2) + MathF.Sin(p * MathF.PI * 3) * (1 - p) * 1.5f : 0;
            var y = ey + drop;
            // Small block portraits average pairs of scanlines. Snap the shade edges
            // to those pairs so the bridge and two lenses don't blur into one stripe.
            bool small = L(1) < 1.2f;
            float Lens(float v) => small ? MathF.Round(Y(v) / 2) * 2 : Y(v);
            float gap = small ? 1.35f : .8f;
            var black = new Vector3(0.04f, 0.04f, 0.06f);
            s.Capsule(X(cx - 10), Lens(y - 1.6f), X(cx + 10), Lens(y - 1.6f), MathF.Max(.75f, L(.6f)), ink);
            s.RoundRect(X(cx - 9.2f), Lens(y - 2.4f), X(cx - gap), Lens(y + 2.6f), L(1.2f), black);
            s.RoundRect(X(cx + gap), Lens(y - 2.4f), X(cx + 9.2f), Lens(y + 2.6f), L(1.2f), black);
            var glint = t % TossPeriod * (2.2f / TossPeriod) - 0.6f;
            if (glint is > 0 and < 1)
            {
                s.Capsule(X(cx - 8 + glint * 6), Y(y + 1.5f), X(cx - 6 + glint * 6), Y(y - 1.5f), L(0.35f), Vector3.One, 0.8f);
                s.Capsule(X(cx + 2 + glint * 6), Y(y + 1.5f), X(cx + 4 + glint * 6), Y(y - 1.5f), L(0.35f), Vector3.One, 0.8f);
            }
        }
        if (Excited || Mood == Mood.Eager)
        {
            for (var i = 0; i < 2; i++)
            {
                var sparkle = (t * 1.3f + i * 0.5f) % 1;
                var sx = cx + (i == 0 ? -13 : 13);
                var sy = cy - 12 - sparkle * 4;
                s.Capsule(X(sx - 1.2f), Y(sy), X(sx + 1.2f), Y(sy), L(0.3f), Vector3.Lerp(accent, primary, sparkle), 1 - sparkle);
                s.Capsule(X(sx), Y(sy - 1.2f), X(sx), Y(sy + 1.2f), L(0.3f), Vector3.Lerp(accent, primary, sparkle), 1 - sparkle);
            }
        }
    }

    private static bool Chewing(float t) => t % TossPeriod > 1.1f && t % TossPeriod < 2.2f;

    private static void DrawPopcorn(Sketch s, Func<float, float> X, Func<float, float> Y, Func<float, float> L,
        float cx, float cy, float t)
    {
        var cream = new Vector3(1f, 0.93f, 0.7f);
        var butter = new Vector3(1f, 0.82f, 0.38f);
        var red = new Vector3(0.93f, 0.2f, 0.24f);
        var top = cy + 4.5f;
        float[] puffs = [51.5f, 54f, 56.5f, 59f, 52.8f, 55.3f, 57.8f];
        for (var i = 0; i < puffs.Length; i++)
        {
            var py = top + (i < 4 ? 0.6f : -0.9f);
            s.Circle(X(puffs[i]), Y(py), L(1.65f), i % 2 == 0 ? cream : butter);
        }
        s.RoundRect(X(50), Y(top), X(60.5f), Y(top + 11), L(1.1f), new Vector3(0.98f, 0.97f, 0.95f));
        for (var stripe = 0; stripe < 3; stripe++)
            s.RoundRect(X(51.2f + stripe * 3.3f), Y(top + 0.4f), X(52.9f + stripe * 3.3f), Y(top + 10.6f), L(0.5f), red);
        // Every so often a kernel arcs from the bucket into the critter's mouth.
        var flight = t % TossPeriod;
        if (flight < TossDuration)
        {
            var p = flight / TossDuration;
            var kx = 55.5f + (cx - 55.5f) * p;
            var ky = top - 1.5f + (cy + 3 - (top - 1.5f)) * p - MathF.Sin(p * MathF.PI) * 8;
            s.Circle(X(kx), Y(ky), L(1.05f), cream);
        }
    }

    private static void DrawThought(Sketch s, Func<float, float> X, Func<float, float> Y, Func<float, float> L,
        float cx, float cy, float t, Vector3 ink)
    {
        var cloud = new Vector3(0.96f, 0.96f, 1f);
        s.Circle(X(cx + 9.5f), Y(cy - 14.5f), L(0.9f), cloud, 0.9f);
        s.Circle(X(cx + 12f), Y(cy - 17.8f), L(1.4f), cloud, 0.9f);
        s.Circle(X(57), Y(6.8f), L(3.3f), cloud, 0.92f);
        s.Circle(X(60.6f), Y(7.6f), L(2.8f), cloud, 0.92f);
        s.Circle(X(53.8f), Y(7.8f), L(2.7f), cloud, 0.92f);
        for (var i = 0; i < 3; i++)
        {
            var bounce = MathF.Max(0, MathF.Sin(t * 6 - i * 0.9f)) * 0.9f;
            s.Circle(X(54.6f + i * 2.6f), Y(7.4f - bounce), L(0.65f), ink);
        }
    }

    private static readonly Vector3[] ColorBars =
    [
        new(0.75f, 0.75f, 0.75f), new(0.75f, 0.75f, 0f), new(0f, 0.75f, 0.75f), new(0f, 0.75f, 0f),
        new(0.75f, 0f, 0.75f), new(0.75f, 0f, 0f), new(0f, 0f, 0.75f)
    ];

    private static Vector3 Bars(float u, float v, float t)
    {
        var color = v < 0.72f ? ColorBars[Math.Clamp((int)(u * 7), 0, 6)] : new Vector3(0.08f + (u > 0.5f ? 0.1f : 0));
        var flicker = 0.85f + 0.15f * Hash((int)(t * 20));
        return color * flicker;
    }

    private static float Hash(int value)
    {
        unchecked
        {
            var h = (uint)value * 2654435761u;
            h ^= h >> 15;
            h *= 2246822519u;
            h ^= h >> 13;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
