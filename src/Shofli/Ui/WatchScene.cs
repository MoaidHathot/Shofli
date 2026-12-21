using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal static class WatchScene
{
    private static readonly Dictionary<StageId, string[]> Sass = new()
    {
        [StageId.Summon] = ["Summoning my trusty sidekick, Zakira.Replay...", "Warming up the projector..."],
        [StageId.Probe] = ["Reading the back of the box...", "Checking the runtime. Judging the thumbnail."],
        [StageId.Captions] = ["Hunting for subtitles...", "Captions? Captions. Where are you."],
        [StageId.Media] = ["Rolling the tape...", "Buffering. Like it's 2009."],
        [StageId.Audio] = ["Turning the volume all the way up...", "Extracting the good noises."],
        [StageId.Transcribe] = ["Listening. Very. Carefully.", "Writing down every word. Even the 'um's."],
        [StageId.Frames] = ["Taking screenshots like a paparazzo...", "Pausing on every dramatic moment."],
        [StageId.Evidence] = ["Pinning it all to my evidence wall. Red string included.", "Filing the evidence."],
        [StageId.Think] = ["Thinking so hard my antennas hurt...", "Connecting the dots. Some of them, anyway."],
        [StageId.Snap] = ["Say cheese! Snapping the good bits...", "Rewinding to the juicy parts."],
        [StageId.Verdict] = ["Writing my review. It's going to be iconic.", "Choosing my words. Sassily."]
    };

    public static Mood MoodFor(WatchView watch)
    {
        if (watch.Error is not null) return Mood.Error;
        if (watch.Result is not null) return Mood.Done;
        return watch.Active?.Id switch
        {
            StageId.Summon or StageId.Probe or StageId.Captions or StageId.Media => Mood.Tuning,
            StageId.Think or StageId.Verdict => Mood.Thinking,
            null => Mood.Tuning,
            _ => Mood.Watching
        };
    }

    public static string Status(WatchView watch, double time)
    {
        if (watch.Error is not null) return "Well. That's awkward.";
        if (watch.Result is not null) return "Done. You're welcome.";
        var stage = watch.Active?.Id ?? StageId.Summon;
        var lines = Sass[stage];
        return lines[(int)(time / 4) % lines.Length];
    }

    public static void Render(Canvas c, SceneContext ctx)
    {
        var theme = ctx.Theme;
        var time = ctx.Time;
        var watch = ctx.State.Watch!;
        var layout = Widgets.Card(c, ctx, "02", "Watching", "SHOFLI");
        var card = layout.Card;
        var paper = ctx.Paper;
        ctx.Avatar.SetMood(MoodFor(watch), time);
        ctx.Avatar.Excited = false;
        ctx.Avatar.Screen = ctx.Snapshot ? watch.Frames.LastOrDefault()?.Image ?? watch.Thumbnail : ScreenImage(watch, time);

        if (layout.Compact)
        {
            Compact(c, ctx, card, paper);
            return;
        }
        var leftWidth = layout.Spacious ? layout.SidebarWidth : 28;
        var x = card.X + 4;
        var top = card.Y + 4;
        var roomy = card.Height >= 26;
        var progressRow = roomy ? card.Bottom - 4 : card.Bottom - 2;
        var bottom = progressRow - 1;
        var available = bottom - top;
        var avatar = new Rect(x, top, leftWidth, Math.Min(layout.Spacious ? leftWidth * 13 / 32 : 9, Math.Max(5, available - 8)));
        ctx.Avatar.Draw(c, avatar, ctx);
        var status = Status(watch, time);
        c.Set(x, avatar.Bottom + 1, Widgets.Spin(time, c.Ascii), theme.Primary);
        var statusLines = DisplayText.Wrap(status, leftWidth - 2);
        for (var i = 0; i < Math.Min(2, statusLines.Count); i++)
            c.Text(x + 2, avatar.Bottom + 1 + i, statusLines[i], theme.Primary, CellStyle.Italic, maxWidth: leftWidth - 2);
        var pipelineTop = avatar.Bottom + 4;
        if (bottom - pipelineTop >= 3)
            Stages(c, new Rect(x, pipelineTop, leftWidth, bottom - pipelineTop), watch, theme, time, paper);

        var rx = x + leftWidth + 4;
        var rw = card.Right - 4 - rx;
        var cardHeight = Math.Clamp(layout.Spacious ? Math.Clamp(available * 2 / 5, 14, 32) : 11, 6, Math.Max(6, available - 6));
        VideoCard(c, ctx, new Rect(rx, top, rw, cardHeight), watch);
        var cursor = top + cardHeight + 1;
        var stripHeight = layout.Spacious ? Math.Clamp((available - cardHeight) / 3, 7, 16) : 5;
        if (bottom - cursor >= stripHeight)
        {
            Filmstrip(c, ctx, new Rect(rx, cursor, rw, stripHeight), watch);
            cursor += stripHeight + 1;
        }
        if (bottom - cursor >= 2)
            Activity(c, new Rect(rx, cursor, rw, bottom - cursor), watch, theme, time, paper);

        Overall(c, new Rect(card.X + 4, progressRow, card.Width - 8, 1), watch, theme, time, paper);
        IntakeScene.Breadcrumb(c, card, theme, paper, 1, ctx.Version);
        Widgets.Footer(c, card.X + 2, Math.Min(c.Height - 1, card.Bottom + 1), card.Width - 4, theme,
            [("Esc", "stop watching"), ("D", "evidence"), ("Space", ctx.State.Paused ? "resume" : "pause"), ("T", "theme"), ("Ctrl+C", "quit")],
            watch.Error is not null ? "NO SIGNAL" : "WATCHING", watch.Error is not null ? theme.Danger : theme.Primary);
    }

    // The TV plays whatever has been seen so far, hopping between frames.
    private static RgbImage? ScreenImage(WatchView watch, double time)
    {
        if (watch.Frames.Count == 0)
            return watch.Thumbnail;
        var recent = watch.Frames[^1];
        if (time - recent.ArrivedAt < 1.2)
            return recent.Image;
        return watch.Frames[(int)(time / 1.6) % watch.Frames.Count].Image;
    }

    private static void Stages(Canvas c, Rect area, WatchView watch, Theme theme, double time, Rgb paper)
    {
        if (area.Height < 3)
            return;
        c.Text(area.X, area.Y, "P I P E L I N E", theme.Muted);
        var visible = watch.Stages.Where(s => s.Status != StageStatus.Skipped || area.Height - 2 >= watch.Stages.Length).ToList();
        var stride = area.Height - 2 >= visible.Count * 2 ? 2 : 1;
        var rows = Math.Min(visible.Count, (area.Height - 2) / stride);
        var active = Math.Max(0, visible.FindIndex(s => s.Status == StageStatus.Active));
        var first = Math.Clamp(active - rows / 2, 0, Math.Max(0, visible.Count - rows));
        for (var i = 0; i < rows; i++)
        {
            var stage = visible[first + i];
            var y = area.Y + 2 + i * stride;
            var (glyph, color) = stage.Status switch
            {
                StageStatus.Done => (c.Ascii ? '+' : '✓', theme.Success),
                StageStatus.Active => (Widgets.Spin(time, c.Ascii), theme.Primary),
                StageStatus.Warning => ('!', theme.Warning),
                StageStatus.Failed => (c.Ascii ? 'x' : '✗', theme.Danger),
                StageStatus.Skipped => (c.Ascii ? '-' : '–', theme.Muted.Scale(0.7)),
                _ => (c.Ascii ? 'o' : '○', theme.Muted.Scale(0.8))
            };
            if (stage.Status == StageStatus.Active)
                c.Fill(area.X - 1, y, area.Width + 1, 1, Rgb.Lerp(paper, theme.Primary, 0.08 + 0.04 * Math.Sin(time * 4)));
            c.Set(area.X, y, glyph, color, style: CellStyle.Bold);
            c.Text(area.X + 2, y, stage.Title, stage.Status == StageStatus.Pending ? theme.Muted : theme.Text,
                stage.Status == StageStatus.Active ? CellStyle.Bold : CellStyle.None);
            var right = stage.Status switch
            {
                StageStatus.Done or StageStatus.Failed => Time.Elapsed(TimeSpan.FromSeconds(Math.Max(0, stage.EndedAt - stage.StartedAt))),
                StageStatus.Active => Time.Elapsed(TimeSpan.FromSeconds(Math.Max(0, time - stage.StartedAt))),
                StageStatus.Skipped => "skip",
                StageStatus.Warning => stage.Detail ?? "",
                _ => ""
            };
            c.Text(area.Right - DisplayText.Width(right), y, right, stage.Status is StageStatus.Active or StageStatus.Warning ? color : theme.Muted);
            if (stage.Status == StageStatus.Active && stage.Detail is { } detail && y + 1 < area.Bottom && i == rows - 1)
                c.Text(area.X + 2, y + 1, detail, theme.Muted, CellStyle.Italic, maxWidth: area.Width - 2);
        }
        if (watch.Active is { } current && current.Detail is { } note && area.Width > 20)
            c.Text(area.X + 17, area.Y, DisplayText.Truncate(note, area.Width - 17, c.Ascii), theme.Muted, CellStyle.Italic);
    }

    public static void VideoCard(Canvas c, SceneContext ctx, Rect area, WatchView watch)
    {
        var theme = ctx.Theme;
        var paper = ctx.Paper;
        var video = watch.Video;
        var youTube = watch.Source.Kind == SourceKind.YouTube;
        var platform = youTube ? "YOUTUBE" : watch.Source.Kind == SourceKind.LocalFile ? "LOCAL FILE" : (video.Platform ?? "VIDEO").ToUpperInvariant();
        var badge = youTube ? Rgb.Hex(0xFF0033) : theme.Secondary;
        Widgets.Panel(c, area, "", theme, paper, accent: badge);
        c.Text(area.X + 2, area.Y, $" {(c.Ascii ? ">" : "▶")} {platform} ", Rgb.Hex(0xFFFFFF), CellStyle.Bold, background: badge);
        var inner = area.Inset(2, 1);
        var thumbWidth = Math.Min(inner.Width / 2 - 2, (int)Math.Round((inner.Height - 1) * 32 / 9.0));
        thumbWidth = Math.Max(8, thumbWidth);
        var thumbHeight = Math.Max(3, (int)Math.Round(thumbWidth * 9 / 32.0));
        var thumb = new Rect(inner.X, inner.Y, thumbWidth, Math.Min(thumbHeight, inner.Height - 1));
        if (watch.Thumbnail is { } image)
            ctx.Image(c, thumb, image);
        else
            Placeholder(c, thumb, theme, ctx.Time, paper);
        if (video.DurationSeconds is { } duration)
            Widgets.Badge(c, thumb.X, thumb.Bottom, Time.Stamp(duration), theme.Text, paper, 0.18);
        if (video.IsLive)
            Widgets.Badge(c, thumb.X + 10, thumb.Bottom, "LIVE", theme.Danger, paper);

        var tx = thumb.Right + 2;
        var tw = inner.Right - tx;
        var y = inner.Y;
        var title = video.Title ?? watch.Source.DisplayName;
        foreach (var line in DisplayText.Wrap(title, tw).Take(2))
            c.Text(tx, y++, line, theme.Text, CellStyle.Bold, maxWidth: tw);
        y++;
        if (video.Channel is { } channel)
        {
            var used = c.Text(tx, y, channel, theme.Primary, CellStyle.Bold, maxWidth: tw);
            if (video.Followers is not null)
                c.Text(tx + used + 1, y, $"{(c.Ascii ? '.' : '·')} {Time.Count(video.Followers)} subscribers", theme.Muted, maxWidth: tw - used - 1);
            y++;
        }
        var stats = new List<string>();
        if (video.Views is not null) stats.Add($"{Time.Count(video.Views)} views");
        if (video.Likes is not null) stats.Add($"{Time.Count(video.Likes)} likes");
        if (video.Comments is not null) stats.Add($"{Time.Count(video.Comments)} comments");
        var separator = c.Ascii ? "  *  " : "  •  ";
        while (stats.Count > 1 && DisplayText.Width(string.Join(separator, stats)) > tw)
            stats.RemoveAt(stats.Count - 1);
        if (stats.Count > 0)
            c.Text(tx, y++, string.Join(separator, stats), theme.Accent, maxWidth: tw);
        var when = Time.Ago(video.Uploaded, DateOnly.FromDateTime(DateTime.Now));
        if (when.Length > 0)
            c.Text(tx, y++, $"uploaded {when}", theme.Muted, maxWidth: tw);
        if (watch.Question is { } question && y < inner.Bottom - 1)
        {
            y++;
            foreach (var line in DisplayText.Wrap($"Q: {question}", tw).Take(y + 2 < thumb.Bottom ? 2 : 1))
                c.Text(tx, y++, line, theme.Warning, CellStyle.Italic, maxWidth: tw);
        }
        if (!string.IsNullOrWhiteSpace(video.Description) && y < inner.Bottom)
        {
            y = Math.Max(y + 1, thumb.Bottom + 1 < inner.Bottom ? y + 1 : y);
            var descriptionX = y > thumb.Bottom ? inner.X : tx;
            var descriptionWidth = y > thumb.Bottom ? inner.Width : tw;
            foreach (var line in DisplayText.Wrap(video.Description.Replace('\n', ' '), descriptionWidth))
            {
                if (y >= inner.Bottom - (video.Tags.Count > 0 ? 1 : 0))
                    break;
                c.Text(descriptionX, y++, line, theme.Muted, maxWidth: descriptionWidth);
            }
        }
        if (video.Tags.Count > 0 && y < inner.Bottom + 1)
        {
            var tagY = inner.Bottom;
            var tagX = y > thumb.Bottom ? inner.X : tx;
            foreach (var tag in video.Tags.Take(8))
            {
                var text = "#" + tag.Replace(" ", "");
                int cells = DisplayText.Width(text);
                if (tagX + cells + 2 > inner.Right) break;
                Widgets.Badge(c, tagX, tagY, text, theme.Spectrum(tagX * 0.013), paper, 0.1);
                tagX += cells + 3;
            }
        }
    }

    // While the thumbnail loads: an animated test card.
    private static void Placeholder(Canvas c, Rect area, Theme theme, double time, Rgb paper)
    {
        for (var row = 0; row < area.Height; row++)
        for (var col = 0; col < area.Width; col++)
        {
            var noise = Math.Abs(Math.Sin(col * 12.9898 + row * 78.233 + Math.Floor(time * 14) * 37.719) * 43758.5453) % 1;
            c.Set(area.X + col, area.Y + row, ' ', default, Rgb.Lerp(paper, theme.Muted, 0.05 + noise * 0.25));
        }
        Widgets.Center(c, area, area.Y + area.Height / 2, "tuning in...", theme.Text, CellStyle.Italic);
    }

    private static void Filmstrip(Canvas c, SceneContext ctx, Rect area, WatchView watch)
    {
        var theme = ctx.Theme;
        var paper = ctx.Paper;
        if (area.Height < 4)
            return;
        c.Text(area.X, area.Y, "F R A M E S", theme.Muted);
        var count = watch.Frames.Count;
        var status = watch.Coverage is { } stats ? Widgets.Chrome(c, stats.Line) : count == 0 ? "nothing yet - patience, popcorn" : $"{watch.FrameCount} so far";
        c.Hotspots.Add(new Hotspot(new Rect(area.X, area.Y, area.Width, 1), "evidence"));
        c.Text(area.X + 13, area.Y, status, count == 0 ? theme.Muted : theme.Text, CellStyle.Italic, maxWidth: area.Width - 13);
        var thumbHeight = Math.Max(2, area.Height - 3);
        var thumbWidth = Math.Max(8, (int)Math.Round(thumbHeight * 32 / 9.0));
        var slots = Math.Max(1, (area.Width + 2) / (thumbWidth + 2));
        var frames = watch.Frames.Skip(Math.Max(0, count - slots)).ToList();
        for (var i = 0; i < slots; i++)
        {
            var x = area.X + i * (thumbWidth + 2);
            var frameArea = new Rect(x, area.Y + 1, thumbWidth, thumbHeight);
            if (i < frames.Count)
            {
                var frame = frames[i];
                var age = ctx.Time - frame.ArrivedAt;
                ctx.Image(c, frameArea, frame.Image);
                var flash = Math.Clamp(1 - age / 0.8, 0, 1);
                var label = (frame.Targeted ? "* " : "") + Time.Stamp(frame.Seconds);
                c.Text(x, frameArea.Bottom, label, Rgb.Lerp(frame.Targeted ? theme.Accent : theme.Muted, theme.Text, flash),
                    frame.Targeted ? CellStyle.Bold : CellStyle.None, maxWidth: thumbWidth);
                if (flash > 0 && !c.Ascii)
                    c.HorizontalLine(x, frameArea.Y - 1, thumbWidth, Rgb.Lerp(paper, theme.Text, flash), '▁');
            }
            else
            {
                for (var row = 0; row < thumbHeight; row++)
                    for (var col = 0; col < thumbWidth; col++)
                        c.Set(x + col, frameArea.Y + row, (row + col) % 4 == 0 && !c.Ascii ? '·' : ' ', Rgb.Lerp(paper, theme.Muted, 0.3),
                            Rgb.Lerp(paper, theme.Background, 0.4));
            }
        }
    }

    private static void Activity(Canvas c, Rect area, WatchView watch, Theme theme, double time, Rgb paper)
    {
        if (area.Height < 2)
            return;
        c.Text(area.X, area.Y, watch.QueueLabel ?? "A C T I V I T Y", theme.Muted, maxWidth: area.Width);
        var lines = watch.Agent.Select(line => (line, agent: true))
            .Concat(watch.Log.Select(line => (line, agent: false)))
            .Concat(watch.Notices.Select(line => (line, agent: false)))
            .OrderBy(item => item.line.At)
            .TakeLast(area.Height - 1)
            .ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, agent) = lines[i];
            var y = area.Y + 1 + i;
            var age = time - line.At;
            var fresh = Math.Clamp(1 - age / 1.5, 0, 1);
            var notice = watch.Notices.Contains(line);
            var color = notice ? theme.Warning : agent ? (line.Strong ? theme.Accent : theme.Secondary) : theme.Muted;
            var prefix = notice ? "!" : agent ? (line.Strong ? ">" : "~") : (c.Ascii ? "-" : "›");
            c.Text(area.X, y, prefix, color, CellStyle.Bold);
            c.Text(area.X + 2, y, DisplayText.Truncate(line.Text, area.Width - 2, c.Ascii), Rgb.Lerp(color, theme.Text, fresh * 0.6),
                agent && !line.Strong ? CellStyle.Italic : CellStyle.None);
        }
    }

    private static void Overall(Canvas c, Rect area, WatchView watch, Theme theme, double time, Rgb paper)
    {
        var elapsed = Time.Elapsed(TimeSpan.FromSeconds(Math.Max(0, (watch.FinishedAt ?? time) - watch.StartedAt)));
        var progress = watch.Result is not null ? 1 : watch.Progress;
        var label = $" {progress * 100:0}%  {elapsed} ";
        Widgets.Progress(c, area.X, area.Y, area.Width - label.Length - 1, progress, theme, time, paper);
        c.Text(area.Right - label.Length, area.Y, label, theme.Text, CellStyle.Bold);
    }

    private static void Compact(Canvas c, SceneContext ctx, Rect card, Rgb paper)
    {
        var theme = ctx.Theme;
        var watch = ctx.State.Watch!;
        var x = card.X + 3;
        var width = card.Width - 6;
        var y = card.Y + 4;
        var title = watch.Video.Title ?? watch.Source.DisplayName;
        c.Text(x, y++, title, theme.Text, CellStyle.Bold, maxWidth: width);
        c.Text(x, y++, Status(watch, ctx.Time), theme.Primary, CellStyle.Italic, maxWidth: width);
        y++;
        Stages(c, new Rect(x, y, width, Math.Max(3, card.Bottom - 3 - y)), watch, theme, ctx.Time, paper);
        Overall(c, new Rect(x, card.Bottom - 2, width, 1), watch, theme, ctx.Time, paper);
    }
}
