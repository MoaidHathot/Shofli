using Shofli.Rendering;

namespace Shofli.Ui;

internal static class Widgets
{
    private static readonly string Spinner = "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏";
    private const string Eighths = " ▏▎▍▌▋▊▉█";

    public static char Spin(double time, bool ascii) => ascii ? "|/-\\"[(int)(time * 10) % 4] : Spinner[(int)(time * 12) % Spinner.Length];

    // The card: a framed surface with accented corners, a header and a glowing rule.
    public static Layout Card(Canvas c, SceneContext ctx, string index, string title, string center)
    {
        var layout = Layout.For(c);
        var area = layout.Card;
        var theme = ctx.Theme;
        var time = ctx.Time;
        var paper = ctx.Paper;
        c.Clear(paper);
        Backdrop(c, theme, time, ctx.Snapshot, area);
        c.Box(area, Rgb.Lerp(paper, theme.Secondary, 0.42));
        Corner(c, area.X, area.Y, theme.Primary, paper, true);
        Corner(c, area.Right - 1, area.Bottom - 1, theme.Secondary, paper, false);
        c.Text(area.X + 3, area.Y + 1, $" {index} ", theme.Background, CellStyle.Bold, background: theme.Primary);
        c.Text(area.X + 4 + index.Length + 2, area.Y + 1, title, theme.Text, CellStyle.Bold, maxWidth: area.Width / 3);
        var spaced = string.Join(' ', center.ToCharArray());
        if (area.Width > spaced.Length + 50)
        {
            var x = area.X + (area.Width - spaced.Length) / 2;
            for (var i = 0; i < spaced.Length; i++)
                c.Set(x + i, area.Y + 1, spaced[i], theme.Spectrum(i / (double)spaced.Length * 0.7 + time * 0.012), style: CellStyle.Bold);
        }
        var name = $" {theme.Name} ";
        c.Text(area.Right - name.Length - 4, area.Y + 1, name, theme.Primary, CellStyle.Bold,
            background: Rgb.Lerp(paper, theme.Primary, 0.1));
        Rule(c, area.X + 3, area.Y + 2, area.Width - 6, theme, time, paper);
        return layout;
    }

    public static void Rule(Canvas c, int x, int y, int width, Theme theme, double time, Rgb paper)
    {
        var position = time * 12 % (width + 20) - 10;
        for (var col = 0; col < width; col++)
        {
            var glow = Math.Max(0, 1 - Math.Abs(col - position) / 8);
            var color = Rgb.Lerp(paper, theme.Spectrum(col / (double)Math.Max(1, width) * 0.8), 0.18 + glow * 0.8);
            c.Set(x + col, y, c.Ascii ? '-' : '─', color);
        }
    }

    private static void Corner(Canvas c, int x, int y, Rgb color, Rgb paper, bool upper)
    {
        c.Set(x, y, c.Ascii ? '+' : upper ? '┏' : '┛', color, paper);
        for (var i = 1; i < 5; i++)
            c.Set(x + (upper ? i : -i), y, c.Ascii ? '-' : '━', color, paper);
        c.Set(x, y + (upper ? 1 : -1), c.Ascii ? '|' : '┃', color, paper);
    }

    private static void Backdrop(Canvas c, Theme theme, double time, bool snapshot, Rect card)
    {
        // The card covers nearly the entire viewport. Animate just the exposed margins.
        var ripple = Math.Sin(time * 0.12) * 0.06;
        var drift = Math.Cos(time * 0.1) * 0.04;
        for (var y = 0; y < c.Height; y++)
        for (var x = 0; x < c.Width; x++)
        {
            if (x == card.X && y >= card.Y && y < card.Bottom)
            {
                x = card.Right - 1;
                continue;
            }
            var u = x / (double)c.Width;
            var v = y / (double)c.Height;
            var band = Math.Exp(-Math.Pow(u - v * 0.34 - 0.15 - ripple, 2) * 55);
            var second = Math.Exp(-Math.Pow(u + v * 0.25 - 0.94 - drift, 2) * 60);
            var color = Rgb.Lerp(theme.Background, theme.Primary, Math.Floor(band * 32) / 32 * 0.06);
            color = Rgb.Lerp(color, theme.Secondary, Math.Floor(second * 32) / 32 * 0.075);
            c.Set(x, y, ' ', default, color);
        }
        for (var i = 0; i < 30; i++)
        {
            var x = (i * 71 + 13) % c.Width;
            var y = (i * i * 7 + 5) % c.Height;
            if (card.Contains(x, y)) continue;
            var sparkle = snapshot ? 0.3 : 0.18 + Math.Round((Math.Sin(time * 0.7 + i) + 1) * 2) / 4 * 0.3;
            c.Set(x, y, i % 9 == 0 ? '+' : c.Ascii ? '.' : '·', Rgb.Lerp(theme.Background, theme.Secondary, sparkle));
        }
    }

    public static void Badge(Canvas c, int x, int y, string text, Rgb color, Rgb paper, double strength = 0.12)
        => c.Text(x, y, $" {text} ", color, CellStyle.Bold, background: Rgb.Lerp(paper, color, strength));

    public static void Key(Canvas c, int x, int y, string key, Theme theme)
        => c.Text(x, y, $" {key} ", theme.Background, CellStyle.Bold, background: theme.Primary);

    // A chunky three-row button with a gradient face and a moving sheen.
    public static void Button(Canvas c, Rect area, string label, Theme theme, double time, bool focused, bool hovered,
        bool pressed, bool enabled, string id)
    {
        var face = enabled ? theme.Spectrum(time * 0.05) : theme.Muted.Scale(0.5);
        var edge = pressed ? 0.0 : 1.0;
        var lit = hovered || focused;
        for (var row = 0; row < area.Height; row++)
        for (var col = 0; col < area.Width; col++)
        {
            var u = col / (double)Math.Max(1, area.Width - 1);
            var color = enabled ? Rgb.Lerp(theme.Spectrum(u * 0.6 + time * 0.05), face, 0.3) : face;
            var sheen = enabled && !pressed ? Math.Max(0, 1 - Math.Abs(col - (time * 26 % (area.Width + 30) - 15)) / 4) : 0;
            color = Rgb.Lerp(color, theme.Text, sheen * 0.45);
            if (!lit && enabled) color = Rgb.Lerp(color, theme.Background, 0.25);
            if (pressed) color = color.Scale(0.75);
            c.Set(area.X + col, area.Y + row, ' ', default, color);
        }
        if (edge > 0 && area.Height > 1 && !c.Ascii)
            for (var col = 1; col < area.Width; col++)
                c.Set(area.X + col, area.Bottom, '▀', Rgb.Lerp(theme.Background, face, 0.35));
        var x = area.X + Math.Max(0, (area.Width - DisplayText.Width(label)) / 2);
        var y = area.Y + area.Height / 2;
        for (var i = 0; i < label.Length && x + i < area.Right; i++)
            c.Set(x + i, y, label[i], enabled ? theme.Background : theme.Text, null, CellStyle.Bold);
        if (focused && !c.Ascii)
        {
            c.Set(area.X - 2, y, '▶', theme.Primary);
            c.Set(area.Right + 1, y, '◀', theme.Primary);
        }
        c.Hotspots.Add(new Hotspot(area, id));
    }

    public static void Field(Canvas c, Rect area, string label, string? hint, TextField field, string placeholder,
        Theme theme, double time, bool focused, bool hovered, bool valid, string id, Rgb paper)
    {
        var border = focused ? theme.Primary : hovered ? Rgb.Lerp(theme.Muted, theme.Primary, 0.5) : Rgb.Lerp(paper, theme.Muted, 0.6);
        if (!valid) border = theme.Danger;
        c.Text(area.X, area.Y, label, focused ? theme.Primary : theme.Muted, CellStyle.Bold);
        if (hint is not null && label.Length + 2 + DisplayText.Width(hint) <= area.Width)
            c.Text(area.X + label.Length + 2, area.Y, hint, theme.Muted, CellStyle.Italic);
        var box = new Rect(area.X, area.Y + 1, area.Width, 3);
        c.Box(box, border, Rgb.Lerp(paper, theme.Background, focused ? 0.55 : 0.35), focused ? BoxStyle.Heavy : BoxStyle.Rounded);
        var inner = box.Width - 4;
        var text = field.Text;
        var x = box.X + 2;
        var y = box.Y + 1;
        if (text.Length == 0)
            c.Text(x, y, placeholder, Rgb.Lerp(theme.Muted, paper, 0.25), CellStyle.Italic, maxWidth: inner);
        // Scroll horizontally so the cursor stays visible.
        var start = Math.Max(0, field.Cursor - inner + 1);
        var visible = text.Length > start ? text[start..] : "";
        var rtl = Bidi.RightToLeft(visible);
        if (rtl) x += Math.Max(0, inner - DisplayText.Width(visible));
        c.Text(x, y, visible, theme.Text, maxWidth: inner);
        if (focused && (time - field.ChangedAt < 0.6 || (int)(time * 2.2) % 2 == 0))
        {
            var prefix = DisplayText.Width(text[start..Math.Min(text.Length, field.Cursor)]);
            var cursorX = rtl ? Math.Max(box.X + 1, box.Right - 3 - prefix) : x + prefix;
            if (cursorX < box.Right - 1)
            {
                var under = field.Cursor < text.Length ? text[field.Cursor] : ' ';
                c.Set(cursorX, y, under, theme.Background, theme.Primary);
            }
        }
        if (start > 0)
            c.Set(box.X + 1, y, c.Ascii ? '<' : '‹', theme.Muted);
        c.Hotspots.Add(new Hotspot(new Rect(box.X, area.Y, box.Width, 4), id, start));
    }

    // value: 0..1, or null for an indeterminate sweep.
    public static void Progress(Canvas c, int x, int y, int width, double? value, Theme theme, double time, Rgb paper)
    {
        var track = Rgb.Lerp(paper, theme.Muted, 0.18);
        for (var col = 0; col < width; col++)
            c.Set(x + col, y, c.Ascii ? '.' : '─', track);
        if (value is { } amount)
        {
            var filled = Math.Clamp(amount, 0, 1) * width;
            var whole = (int)filled;
            for (var col = 0; col < width && col <= whole; col++)
            {
                var color = theme.Spectrum(col / (double)Math.Max(1, width) * 0.6 + time * 0.03);
                var sweep = Math.Max(0, 1 - Math.Abs(col - (time * 30 % (width + 24) - 12)) / 5);
                color = Rgb.Lerp(color, theme.Text, sweep * 0.5);
                if (col < whole)
                    c.Set(x + col, y, c.Ascii ? '#' : '█', color);
                else if (!c.Ascii)
                {
                    var partial = (int)((filled - whole) * 8);
                    if (partial > 0) c.Set(x + col, y, Eighths[partial], color);
                }
            }
            return;
        }
        var head = (time * 0.6 % 1) * (width + 12) - 6;
        for (var col = 0; col < width; col++)
        {
            var glow = Math.Max(0, 1 - Math.Abs(col - head) / 6);
            if (glow > 0)
                c.Set(x + col, y, c.Ascii ? '=' : '━', Rgb.Lerp(track, theme.Spectrum(col / (double)width), glow));
        }
    }

    public static void Stars(Canvas c, int x, int y, double rating, Theme theme, double reveal)
    {
        var shown = Math.Clamp(rating / 2, 0, 5) * Math.Clamp(reveal, 0, 1);
        for (var i = 0; i < 5; i++)
        {
            var fill = Math.Clamp(shown - i, 0, 1);
            var color = fill >= 0.75 ? theme.Warning : fill >= 0.25 ? Rgb.Lerp(theme.Muted, theme.Warning, 0.55) : theme.Muted.Scale(0.6);
            c.Set(x + i * 2, y, c.Ascii ? (fill >= 0.5 ? '*' : '.') : fill >= 0.25 ? '★' : '☆', color, style: CellStyle.Bold);
        }
    }

    public static void Panel(Canvas c, Rect area, string title, Theme theme, Rgb paper, bool focused = false, Rgb? accent = null)
    {
        var color = accent ?? theme.Secondary;
        c.Box(area, Rgb.Lerp(paper, color, focused ? 0.85 : 0.45), Rgb.Lerp(paper, theme.Background, 0.25));
        if (title.Length > 0)
            c.Text(area.X + 2, area.Y, $" {title} ", focused ? theme.Background : color, CellStyle.Bold,
                background: focused ? color : Rgb.Lerp(paper, theme.Background, 0.25));
    }

    // A rounded bubble with a little tail pointing at whoever is talking.
    public static void Bubble(Canvas c, Rect area, string text, Theme theme, Rgb paper, double reveal, bool tailLeft)
    {
        if (area.Width < 8 || area.Height < 3)
            return;
        var fill = Rgb.Lerp(paper, theme.Surface, 0.7);
        c.Box(area, Rgb.Lerp(fill, theme.Primary, 0.6), fill);
        var shown = text[..(int)Math.Ceiling(text.Length * Math.Clamp(reveal, 0, 1))];
        var lines = DisplayText.Wrap(shown, area.Width - 4);
        for (var i = 0; i < lines.Count && i < area.Height - 2; i++)
            c.Text(area.X + 2, area.Y + 1 + i, lines[i], theme.Text, CellStyle.Italic);
        if (!c.Ascii)
        {
            if (tailLeft)
                c.Set(area.X, area.Y + area.Height / 2, '◀', Rgb.Lerp(fill, theme.Primary, 0.6));
            else
                c.Set(area.X + 4, area.Y, '▲', Rgb.Lerp(fill, theme.Primary, 0.6));
        }
    }

    public static void Footer(Canvas c, int x, int y, int width, Theme theme, IReadOnlyList<(string Key, string Action)> keys,
        string badge, Rgb badgeColor)
    {
        var cursor = x;
        foreach (var (key, action) in keys)
        {
            var needed = key.Length + action.Length + 3;
            if (cursor + needed > x + width - badge.Length - 4)
                break;
            c.Text(cursor, y, key, theme.Text, CellStyle.Bold);
            c.Text(cursor + key.Length + 1, y, action, theme.Muted);
            cursor += needed;
        }
        Badge(c, x + width - badge.Length - 2, y, badge, badgeColor, theme.Background, 0.16);
    }

    public static void Center(Canvas c, Rect area, int y, string text, Rgb color, CellStyle style = CellStyle.None)
        => c.Text(area.X + Math.Max(0, (area.Width - DisplayText.Width(text)) / 2), y, text, color, style, maxWidth: area.Width);
}
