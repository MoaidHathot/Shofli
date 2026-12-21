using Shofli.Imaging;
using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal sealed class SceneContext
{
    public required UiState State { get; init; }
    public required Avatar Avatar { get; set; }
    public required Confetti Confetti { get; init; }
    public required string Version { get; init; }
    public Theme Theme { get; set; } = Palettes.Default;
    public double Time { get; set; }
    public ImageProtocol? Protocol { get; set; }
    public bool NativeImages => Protocol.HasValue;
    public CellPixels ImagePixels { get; set; } = new(10, 20);
    public int SidebarLimit { get; set; } = 64;
    public bool Snapshot { get; set; }
    public bool Mouse { get; set; } = true;

    public Rgb Paper => Theme.Panel;
    // Avoid re-encoding every photo at every intermediate color of a theme fade.
    public Theme ArtTheme => NativeImages ? State.Palette(snapshot: true) : Theme;
    public double MomentSlide => Snapshot || State.MomentChangedAt <= 0
        ? 1 : Math.Clamp((Time - State.MomentChangedAt) / .25, 0, 1);

    // Fit the source aspect in character cells. Blocks have 2x4 samples per cell;
    // Sixel uses the actual pixel size reported by the terminal (or --cell-size).
    public Rect FitImage(Rect bounds, RgbImage? image)
    {
        return ImageGeometry.Fit(bounds, image?.Width ?? 16, image?.Height ?? 9, Protocol, ImagePixels);
    }

    // A photo: a native Sixel placement when the terminal supports it, quadrant blocks otherwise.
    public void Image(Canvas c, Rect area, RgbImage image)
    {
        area = area.Intersect(c.Clip);
        if (area.Width < 2 || area.Height < 1)
            return;
        c.NativeImages = NativeImages && !c.Ascii;
        if (c.NativeImages)
        {
            // The filmstrip and poster use fixed cover slots, unlike the fitted
            // viewer. With very large fonts even a small slot may exceed the encoder.
            int limit = Protocol == ImageProtocol.Sixel ? ImageGeometry.SixelLimit : ImageGeometry.RasterLimit;
            if (area.Width > limit / ImagePixels.Width || area.Height > limit / ImagePixels.Height)
                area = FitImage(area, image);
        }
        c.Image(area, image, ImageFit.Cover, ArtTheme.Panel, c.NativeImages ? .6f : 0);
    }

    public bool Hovered(string id, int index = -1) => State.HoverId == id && (index < 0 || State.HoverIndex == index);
}

internal readonly record struct Layout(Rect Card, bool Spacious, bool Compact, int SidebarWidth)
{
    // Let the mascot grow with both axes. Keep short forms centered and readable
    // without imposing their dimensions on the workspace or its footer.
    public Rect Form
    {
        get
        {
            const int maxFieldWidth = 110;
            var formWidth = maxFieldWidth + (Compact ? 6 : SidebarWidth + 14);
            var formHeight = Math.Max(40, SidebarWidth * 13 / 32 + 26);
            return Card.Inset(Math.Max(0, (Card.Width - formWidth) / 2), Math.Max(0, (Card.Height - formHeight) / 2));
        }
    }

    public static Layout For(Canvas c, int sidebarLimit)
    {
        var spacious = c.Width >= 104 && c.Height >= 34;
        var compact = c.Width < 76 || c.Height < 24;
        var x = spacious ? Math.Clamp(c.Width / 64, 2, 4) : 1;
        var y = c.Height >= 44 ? 1 : 0;
        // One blank row, the keyboard shortcuts and one trailing row below the card.
        var card = new Rect(x, y, Math.Max(1, c.Width - 2 * x), Math.Max(1, c.Height - y - 3));
        int sidebar = spacious ? Math.Clamp(Math.Min(card.Width / 4, card.Height), 34, sidebarLimit) : 26;
        return new Layout(card, spacious, compact, sidebar);
    }
}

internal static class IntakeScene
{
    private static readonly string[] Idle =
    [
        "Feed me a link. I'm starving.",
        "I watch it. You take the credit.",
        "Long video? Perfect. I have nowhere to be.",
        "Paste a link. The popcorn's on me.",
        "Ask me anything about it. I take notes. Sassy ones.",
        "I skip the sponsor segments. Professionally.",
        "Two hour keynote? Hold my popcorn."
    ];

    public static string Line(SceneContext ctx)
    {
        var state = ctx.State;
        if (state.IntakeError is { } error)
            return error;
        if (!state.Url.IsEmpty && VideoSource.TryParse(state.Url.Text, out var source, out _))
            return source.Kind switch
            {
                SourceKind.YouTube => state.Question.IsEmpty ? "Ooh, YouTube. Got a question for me, or just the vibes?" : "Ready when you are, boss.",
                SourceKind.LocalFile => "A local file? Indie cinema. Respect.",
                _ => "Not YouTube, but I'll give it a shot."
            };
        if (!state.Url.IsEmpty)
            return "Hmm, that doesn't look like a link yet...";
        return Idle[(int)(ctx.Time / 5.5) % Idle.Length];
    }

    public static void Render(Canvas c, SceneContext ctx)
    {
        var theme = ctx.Theme;
        var time = ctx.Time;
        var state = ctx.State;
        var layout = Widgets.Card(c, ctx, "01", "Shofli", "SHOFLI");
        var card = layout.Card;
        var paper = ctx.Paper;

        var urlValid = state.Url.IsEmpty || VideoSource.TryParse(state.Url.Text, out _, out _);
        var hoverGo = ctx.Hovered("go");
        ctx.Avatar.Excited = hoverGo || (state.Focus == 2 && !state.Url.IsEmpty);
        var focusLook = state.Focus switch
        {
            0 => new System.Numerics.Vector2(0.9f, 0.55f),
            1 => new System.Numerics.Vector2(0.9f, 0.8f),
            2 => new System.Numerics.Vector2(0.8f, 1f),
            _ => new System.Numerics.Vector2(0.5f, 0.4f)
        };
        ctx.Avatar.Focus = time - Math.Max(state.Url.ChangedAt, state.Question.ChangedAt) < 2.5 || hoverGo ? focusLook
            : System.Numerics.Vector2.Zero;
        ctx.Avatar.SetMood(!state.Url.IsEmpty && urlValid ? Mood.Eager : Mood.Idle, time);

        // Fields and the button always fit; the title block, tips and breadcrumb take what's left.
        var form = layout.Form;
        var contentTop = form.Y + (form.Height < 19 ? 3 : 4);
        var breadcrumb = card.Height >= 26;
        var contentBottom = breadcrumb ? form.Bottom - 3 : form.Bottom - 1;
        var rows = contentBottom - contentTop;
        const int formRows = 14;
        var fieldSpacing = rows < formRows ? 4 : 5;
        var titleRows = rows >= formRows + 9 ? 9 : rows >= formRows + 6 ? 6 : rows >= formRows + 2 ? 2 : 0;
        int fieldX, fieldWidth, y;
        if (!layout.Compact)
        {
            var avatarWidth = layout.SidebarWidth;
            var avatarHeight = Math.Min(avatarWidth * 13 / 32 + 1, Math.Max(6, rows - 6));
            var avatar = new Rect(form.X + 4, contentTop, avatarWidth, avatarHeight);
            ctx.Avatar.Draw(c, avatar, ctx);
            var bubbleRows = Math.Min(layout.Spacious ? 5 : 4, contentBottom - avatar.Bottom - 1);
            var bubble = new Rect(avatar.X, avatar.Bottom + 1, avatarWidth, bubbleRows);
            if (bubbleRows >= 3)
                Widgets.Bubble(c, bubble, Line(ctx), theme, paper, Math.Clamp((time % 5.5) / 0.9, 0, 1), tailLeft: false);
            if (layout.Spacious && contentBottom - bubble.Bottom >= 7)
                Tips(c, new Rect(avatar.X, bubble.Bottom + 1, avatarWidth, contentBottom - bubble.Bottom - 1), theme);
            fieldX = avatar.Right + 5;
            fieldWidth = form.Right - 5 - fieldX;
        }
        else
        {
            fieldX = form.X + 3;
            fieldWidth = form.Width - 6;
        }
        y = contentTop + Math.Max(0, (rows - 31) / 2);
        if (fieldWidth < PixelFont.Measure("SHOFLI") + 1) titleRows = Math.Min(titleRows, 2);
        var reveal = ctx.Snapshot || state.Screen != Screen.Intake ? 1 : Math.Clamp((time - state.ScreenSince) / 0.6, 0, 1);
        if (titleRows == 9)
        {
            c.Text(fieldX, y, "I  W A T C H   I T   S O   Y O U   D O N ' T   H A V E   T O", theme.Muted, maxWidth: fieldWidth);
            PixelFont.Draw(c, fieldX, y + 2, "SHOFLI", theme, time * 0.32, reveal: reveal);
            Pronunciation(c, fieldX + 39, y + 3, form.Right - 5, theme);
            c.Text(fieldX, y + 7, "Paste a video link. Ask a question if you have one. Grab popcorn.", theme.Primary, maxWidth: fieldWidth);
        }
        else if (titleRows == 6)
        {
            PixelFont.Draw(c, fieldX, y, "SHOFLI", theme, time * 0.32, reveal: reveal);
            Pronunciation(c, fieldX + 39, y + 1, form.Right - 5, theme);
        }
        else if (titleRows == 2)
            c.Text(fieldX, y, layout.Compact ? Line(ctx) : "Paste a video link. Ask a question if you have one.", theme.Primary,
                CellStyle.Italic, maxWidth: fieldWidth);
        y += titleRows;

        var sourceLabel = state.Options.Job switch { Job.Compare => "VIDEO A", Job.Channel => "CHANNEL", Job.Playlist => "PLAYLIST", _ => "VIDEO" };
        var hint = state.Options.Job switch
        {
            Job.Compare => "F5 to set video B", Job.Channel or Job.Playlist => $"first {state.Options.Settings.Latest} · F5 to change",
            _ => "YouTube, any video page, or a local file"
        };
        Widgets.Field(c, new Rect(fieldX, y, fieldWidth, 4), sourceLabel, hint, state.UrlEditor,
            "https://www.youtube.com/watch?v=...", theme, time, state.Focus == 0, ctx.Hovered("url"), urlValid, "url", paper, state.Paused);
        y += fieldSpacing;
        Widgets.Field(c, new Rect(fieldX, y, fieldWidth, 4), "QUESTION", "optional", state.QuestionEditor,
            "What's the main argument? Is it worth my time? What did they announce?", theme, time, state.Focus == 1,
            ctx.Hovered("question"), true, "question", paper, state.Paused);
        y += fieldSpacing;
        var pressed = time - state.PressedAt < 0.18;
        var goWidth = Math.Min(24, fieldWidth - 4);
        var buttonHeight = contentBottom - y < 3 ? 1 : 3;
        Widgets.Button(c, new Rect(fieldX + 2, y, goWidth, buttonHeight), c.Ascii ? ">  GO WATCH IT" : "▶  GO WATCH IT", theme, time,
            state.Focus == 2, hoverGo, pressed, !state.Url.IsEmpty && urlValid, "go");
        if (buttonHeight == 3)
        {
            var chipX = fieldX + goWidth + 6;
            Chip(c, ref chipX, y, "MODEL", state.Model, theme, paper, state.Focus == 3, ctx.Hovered("model"), "model", form.Right - 4);
            Chip(c, ref chipX, y, "REASONING", state.Effort, theme, paper, state.Focus == 4, ctx.Hovered("effort"), "effort", form.Right - 4);
        }
        y += buttonHeight + 1;
        if (state.IntakeError is { } error)
            c.Text(fieldX, y, error, theme.Danger, CellStyle.Bold, maxWidth: fieldWidth);
        else if (state.Notice is { } notice)
            c.Text(fieldX, y, notice, theme.Warning, maxWidth: fieldWidth);
        else if (y < contentBottom)
        {
            var x = fieldX;
            var s = state.Options.Settings;
            void Control(string text, string id, int index, bool active)
            {
                var color = active ? theme.Primary : ctx.Hovered(id, index) ? theme.Accent : theme.Muted;
                var n = c.Text(x, y, $" {text} ", active ? theme.Background : color, CellStyle.Bold,
                    maxWidth: fieldX + fieldWidth - x, background: active ? color : Rgb.Lerp(paper, color, .10));
                c.Hotspots.Add(new Hotspot(new Rect(x, y, n, 1), id, index));
                x += n + 1;
            }
            if (fieldWidth >= 53)
                foreach (var mode in Enum.GetValues<WatchMode>()) Control(mode.ToString(), "mode", (int)mode, mode == s.Mode);
            else Control(s.Mode.ToString(), "settings", -1, true);
            Control("F5 Options", "settings", -1, false);
            Control("F7 Library", "library", -1, false);
            if (y + 1 < contentBottom)
            {
                var evidence = s.TranscriptOnly ? "transcript only" : s.VisualOnly ? "visual only" : $"{s.Budget(state.Options.Frames)} samples{(s.SmartFrames ? " + smart seeks" : "")}";
                var separator = c.Ascii ? '.' : '·';
                c.Text(fieldX, y + 1, $"{evidence}  {separator}  {s.Range}  {separator}  {s.Style}  {separator}  {s.Language}", theme.Secondary, CellStyle.Italic, maxWidth: fieldWidth);
            }
        }
        y += 2;
        if (contentBottom - y >= 5)
        {
            c.Text(fieldX, y, "H O W   I T   W O R K S", theme.Muted);
            (string Step, string Label, string Text)[] steps =
            [
                ("1", "EYES  ", "Zakira.Replay pulls the captions, the frames and the metadata"),
                ("2", "BRAINS", $"{state.Model} ({state.Effort}) picks the moments that matter"),
                ("3", "SHOW  ", "you get the TL;DW, your answer, and 5-10 key frames on a timeline")
            ];
            for (var i = 0; i < steps.Length; i++)
            {
                var color = theme.Spectrum(i * 0.3 + time * 0.02);
                var row = y + 2 + i;
                c.Text(fieldX, row, $" {steps[i].Step} ", theme.Background, CellStyle.Bold, background: color);
                c.Text(fieldX + 4, row, steps[i].Label, color, CellStyle.Bold);
                c.Text(fieldX + 11, row, steps[i].Text, theme.Text, maxWidth: fieldWidth - 11);
            }
        }

        if (breadcrumb)
            Breadcrumb(c, card, theme, paper, 0, ctx.Version);
        var footer = new List<(string, string)> { ("F5", "options"), ("F6", "mode"), ("F7", "library"), ("Tab", "next"), ("Enter", "go"), ("Ctrl+V", "paste") };
        if (!layout.Compact) footer.AddRange([("F2", "model"), ("F3", "reasoning"), ("F4", "theme")]);
        footer.Add(("Esc", "quit"));
        Widgets.Footer(c, card.X + 2, Math.Min(c.Height - 1, card.Bottom + 1), card.Width - 4, theme, footer,
            state.Url.IsEmpty ? "READY" : urlValid ? "LOCKED IN" : "HMM", urlValid ? theme.Primary : theme.Danger);
    }

    private static void Pronunciation(Canvas c, int x, int y, int right, Theme theme)
    {
        if (right - x < 12)
            return;
        c.Text(x, y, "shofli /'shof-lee/", theme.Secondary, CellStyle.Italic, maxWidth: right - x);
        c.Text(x, y + 1, "(Arabic): watch it for me", theme.Muted, maxWidth: right - x);
    }

    private static void Chip(Canvas c, ref int x, int y, string label, string value, Theme theme, Rgb paper, bool focused,
        bool hovered, string id, int right)
    {
        var width = Math.Max(DisplayText.Width(label), DisplayText.Width(value)) + 4;
        if (x + width > right)
            return;
        var area = new Rect(x, y, width, 3);
        c.Box(area, focused || hovered ? theme.Accent : Rgb.Lerp(paper, theme.Muted, 0.5),
            Rgb.Lerp(paper, theme.Accent, focused || hovered ? 0.12 : 0.04), focused ? BoxStyle.Heavy : BoxStyle.Rounded);
        c.Text(x + 2, y, $" {label} ", theme.Muted, CellStyle.Bold);
        c.Text(x + 2, y + 1, value, theme.Accent, CellStyle.Bold, maxWidth: width - 3);
        c.Hotspots.Add(new Hotspot(area, id));
        x += width + 2;
    }

    private static void Tips(Canvas c, Rect area, Theme theme)
    {
        if (area.Height < 4)
            return;
        c.Text(area.X, area.Y, "W O R K S   W I T H", theme.Muted);
        string[] tips = ["YouTube (videos, shorts, lives)", "Conference & session pages", "Most video sites yt-dlp knows", "Local .mp4 / .mkv / .webm files"];
        for (var i = 0; i < tips.Length && i + 2 < area.Height; i++)
        {
            c.Set(area.X, area.Y + 2 + i, c.Ascii ? '*' : '◆', theme.Spectrum(i * 0.22));
            c.Text(area.X + 2, area.Y + 2 + i, tips[i], theme.Text, maxWidth: area.Width - 2);
        }
    }

    public static void Breadcrumb(Canvas c, Rect card, Theme theme, Rgb paper, int active, string version)
    {
        if (card.Height < 26)
            return;
        var y = card.Bottom - 2;
        var x = card.X + 4;
        string[] steps = ["01 PASTE", "02 WATCH", "03 VERDICT"];
        var tag = $"shofli v{version}";
        if (card.Width < 8 + tag.Length + steps.Sum(step => step.Length + 4))
        {
            c.Text(x, y, $" {steps[active]} ", theme.Background, CellStyle.Bold, background: theme.Primary);
            if (card.Width >= 10 + tag.Length + steps[active].Length)
                c.Text(card.Right - tag.Length - 4, y, tag, theme.Muted);
            return;
        }
        for (var i = 0; i < steps.Length; i++)
        {
            if (i == active)
                c.Text(x, y, $" {steps[i]} ", theme.Background, CellStyle.Bold, background: theme.Primary);
            else
                c.Text(x + 1, y, steps[i], theme.Muted);
            x += steps[i].Length + 4;
        }
        c.Text(card.Right - tag.Length - 4, y, tag, theme.Muted);
    }
}
