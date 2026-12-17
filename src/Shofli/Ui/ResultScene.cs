using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal static class ResultScene
{
    private static (WatchResult Result, int Width, string Theme, List<StyledLine> Lines)? cache;

    public static void Render(Canvas c, SceneContext ctx)
    {
        var theme = ctx.Theme;
        var time = ctx.Time;
        var state = ctx.State;
        var result = state.Watch!.Result!;
        var since = ctx.Snapshot ? 100 : time - state.ScreenSince;
        Widgets.Backdrop(c, theme, time, ctx.Snapshot);
        var layout = Layout.For(c);
        var card = layout.Card;
        var paper = ctx.Paper;
        Widgets.Card(c, card, theme, time, "03", "The Verdict", "TL;DW", paper);
        ctx.Avatar.SetMood(Mood.Done, ctx.Snapshot ? time - 5 : time);
        ctx.Avatar.Excited = false;
        ctx.Avatar.Screen = result.Moments.FirstOrDefault(m => m.Image is not null)?.Image ?? state.Watch.Thumbnail;

        var x = card.X + 4;
        var inner = card.Width - 8;
        var roomy = card.Height >= 26;
        var heroHeight = layout.Spacious ? 10 : roomy ? 8 : 3;
        Hero(c, ctx, new Rect(x, card.Y + 3, inner, heroHeight), result, since, layout);
        var top = card.Y + 3 + heroHeight + 1;
        var bottom = roomy ? card.Bottom - 4 : card.Bottom - 1;
        Widgets.Rule(c, x, top - 1, inner, theme, time, paper);
        var split = !layout.Compact && inner >= 90 && bottom - top >= 15;
        if (split)
        {
            var leftWidth = (int)(inner * 0.46);
            TextPanel(c, ctx, new Rect(x, top, leftWidth, bottom - top), result, since, tabs: false);
            Moments(c, ctx, new Rect(x + leftWidth + 2, top, inner - leftWidth - 2, bottom - top), result, since, tabs: false);
        }
        else if (state.MomentsFocused)
            Moments(c, ctx, new Rect(x, top, inner, bottom - top), result, since, tabs: true);
        else
            TextPanel(c, ctx, new Rect(x, top, inner, bottom - top), result, since, tabs: true);
        if (result.Stats is { } stats && roomy)
        {
            c.Text(x, card.Bottom - 3, $"[D] Evidence  {stats.Line}", theme.Primary, maxWidth: inner);
            c.Hotspots.Add(new Hotspot(new Rect(x, card.Bottom - 3, inner, 1), "evidence"));
        }
        else if (result.ReportPath is { } report && roomy)
            c.Text(x, card.Bottom - 3, $"report: {DisplayText.RedactHome(report)}", theme.Muted, CellStyle.Italic, maxWidth: inner);
        IntakeScene.Breadcrumb(c, card, theme, paper, 2, ctx.Version);
        if (card.Width >= 74)
        {
            Widgets.Badge(c, card.Right - 27, card.Y + 1, "F8 Remote", theme.Accent, paper);
            c.Hotspots.Add(new Hotspot(new Rect(card.Right - 27, card.Y + 1, 11, 1), "actions"));
            if (card.Width > 102)
            {
                Widgets.Badge(c, card.Right - 37, card.Y + 1, "A Ask", theme.Primary, paper);
                c.Hotspots.Add(new Hotspot(new Rect(card.Right - 37, card.Y + 1, 7, 1), "ask"));
            }
        }
        Widgets.Footer(c, card.X + 2, Math.Min(c.Height - 1, card.Bottom + 1), card.Width - 4, theme,
            [("A", "ask"), ("F8", "all actions"), ("V", "transcript"), ("F", "frames"), ("S", "save"), ("←/→", "moments"), ("Enter", "open"), ("N", "new"), ("Q", "quit")],
            $"{result.Rating:0.#}/10", theme.Warning);
        if (!ctx.Snapshot)
            ctx.Confetti.Draw(c, theme, time);
    }

    private static void Hero(Canvas c, SceneContext ctx, Rect area, WatchResult result, double since, Layout layout)
    {
        var theme = ctx.Theme;
        var paper = ctx.Paper;
        var x = area.X;
        var verdict = DisplayText.Sanitize(result.Verdict);
        var video = result.Video;
        var saved = result.Settings.End(video.DurationSeconds) - (result.Settings.From ?? 0) is { } duration && duration > result.Elapsed.TotalSeconds + 30
            ? $"saved you {Time.Stamp(duration - result.Elapsed.TotalSeconds)} of watching" : null;
        if (area.Height < 8)
        {
            // Short terminals: one line of title, stars and savings, then the verdict.
            c.Text(x, area.Y, "TL;DW", theme.Primary, CellStyle.Bold);
            Widgets.Stars(c, x + 7, area.Y, result.Rating, theme, 1);
            c.Text(x + 18, area.Y, $"{result.Rating:0.#}/10", theme.Warning, CellStyle.Bold);
            if (saved is not null && x + 26 + saved.Length + 2 < area.Right)
                Widgets.Badge(c, x + 26, area.Y, saved, theme.Success, paper, 0.14);
            var short_ = DisplayText.Wrap($"\u201C{verdict}\u201D", area.Width);
            for (var i = 0; i < Math.Min(area.Height - 1, short_.Count); i++)
                c.Text(x, area.Y + 1 + i, short_[i], theme.Text, CellStyle.Bold | CellStyle.Italic, maxWidth: area.Width);
            return;
        }
        if (!layout.Compact)
        {
            var avatarWidth = layout.Spacious ? 26 : 20;
            ctx.Avatar.Draw(c, new Rect(x, area.Y, avatarWidth, area.Height), theme, ctx.Time, paper);
            x += avatarWidth + 3;
        }
        var titleWidth = PixelFont.Measure("TL;DW");
        PixelFont.Draw(c, x, area.Y + 1, "TL;DW", theme, ctx.Time * 0.3, since < 1.8 ? TitleEffect.Glitch : TitleEffect.Gradient,
            reveal: Math.Clamp(since / 0.5, 0, 1));
        Widgets.Stars(c, x, area.Y + 6, result.Rating, theme, Math.Clamp((since - 0.6) / 1.2, 0, 1));
        c.Text(x + 11, area.Y + 6, $"{result.Rating:0.#}/10", theme.Warning, CellStyle.Bold);
        var quoteX = x + titleWidth + 4;
        var quoteWidth = area.Right - quoteX;
        var lines = DisplayText.Wrap($"\u201C{verdict}\u201D", Math.Max(10, quoteWidth));
        var shown = (int)Math.Clamp((since - 0.3) * 70, 0, verdict.Length + 2);
        var used = 0;
        for (var i = 0; i < Math.Min(lines.Count, 4); i++)
        {
            var line = lines[i];
            var visible = Math.Clamp(shown - used, 0, line.Length);
            c.Text(quoteX, area.Y + 1 + i, line[..visible], theme.Text, CellStyle.Bold | CellStyle.Italic, maxWidth: quoteWidth);
            used += line.Length + 1;
        }
        if (saved is not null && quoteWidth >= saved.Length + 2)
            Widgets.Badge(c, quoteX, area.Y + 6, saved, theme.Success, paper, 0.14);
        if (area.Height < 9)
            return;
        var meta = new List<string> { video.Title ?? result.Source.DisplayName };
        if (video.Channel is { } channel) meta.Add(channel);
        if (video.DurationSeconds is { } length) meta.Add(Time.Stamp(length));
        var metaLine = DisplayText.Truncate(string.Join(c.Ascii ? " | " : "  ·  ", meta), area.Right - x);
        c.Text(x, area.Y + 8, metaLine, theme.Muted, maxWidth: area.Right - x);
        var engine = $"watched in {Time.Elapsed(result.Elapsed)} by {result.Model} ({result.ReasoningEffort})";
        if (area.Height >= 10)
            c.Text(x, area.Y + 9, engine, theme.Secondary, CellStyle.Italic, maxWidth: area.Right - x);
    }

    // When only one panel fits, its title row becomes a pair of clickable tabs.
    private static void Tabs(Canvas c, SceneContext ctx, Rect area, bool moments)
    {
        var theme = ctx.Theme;
        var x = area.X + 2;
        foreach (var (label, id, active) in new[] { ("ANSWER & SUMMARY", "tab-text", !moments), ("KEY MOMENTS", "tab-moments", moments) })
        {
            var text = $" {label} ";
            c.Text(x, area.Y, text, active ? theme.Background : theme.Muted, CellStyle.Bold,
                background: active ? (moments ? theme.Accent : theme.Primary) : Rgb.Lerp(ctx.Paper, theme.Background, 0.25));
            c.Hotspots.Add(new Hotspot(new Rect(x, area.Y, text.Length, 1), id));
            x += text.Length + 1;
        }
        c.Text(x + 1, area.Y, "Tab switches", theme.Muted, CellStyle.Italic, maxWidth: area.Right - x - 3);
    }

    private static List<StyledLine> Content(WatchResult result, int width, Theme theme)
    {
        if (cache is { } hit && ReferenceEquals(hit.Result, result) && hit.Width == width && hit.Theme == theme.Name)
            return hit.Lines;
        Func<double, string>? Link = result.Sources.Count > 0 ? null : seconds => result.Source.DeepLink(seconds, result.Video.WebpageUrl);
        var lines = new List<StyledLine>();
        void Header(string text, Rgb color)
        {
            if (lines.Count > 0) lines.Add(StyledLine.Empty);
            lines.Add(new StyledLine([new Span(string.Join(' ', text.ToCharArray()), color, CellStyle.Bold)]));
            lines.Add(StyledLine.Empty);
        }
        if (result.Question is { } question)
        {
            Header("YOU ASKED", theme.Accent);
            lines.AddRange(Markdown.Layout($"> {question}", width, theme, Link));
            Header("THE ANSWER", theme.Primary);
            lines.AddRange(Markdown.Layout(result.Answer ?? "_I couldn't find an answer in this one._", width, theme, Link));
            if (result.Confidence is { } confidence)
            {
                lines.Add(StyledLine.Empty);
                var color = confidence.StartsWith("high", StringComparison.OrdinalIgnoreCase) ? theme.Success
                    : confidence.StartsWith("low", StringComparison.OrdinalIgnoreCase) ? theme.Danger : theme.Warning;
                lines.Add(new StyledLine([new Span("confidence: ", theme.Muted), new Span(confidence, color, CellStyle.Bold)]));
            }
        }
        if (!string.IsNullOrWhiteSpace(result.TlDr))
        {
            Header("T L ; D W", theme.Secondary);
            lines.AddRange(Markdown.Layout($"**{result.TlDr.Replace("**", "")}**", width, theme, Link));
        }
        Header("SUMMARY", theme.Primary);
        lines.AddRange(Markdown.Layout(result.Summary, width, theme, Link));
        if (result.Takeaways.Count > 0)
        {
            Header("TAKEAWAYS", theme.Accent);
            lines.AddRange(Markdown.Layout(string.Join('\n', result.Takeaways.Select(t => $"- {t}")), width, theme, Link));
        }
        foreach (var turn in result.Conversation)
        {
            Header("FOLLOW UP", theme.Secondary);
            lines.AddRange(Markdown.Layout($"> {turn.Question}\n{turn.Answer}", width, theme, Link));
        }
        cache = (result, width, theme.Name, lines);
        return lines;
    }

    private static void TextPanel(Canvas c, SceneContext ctx, Rect area, WatchResult result, double since, bool tabs)
    {
        var theme = ctx.Theme;
        var state = ctx.State;
        if (area.Height < 3 || area.Width < 12)
            return;
        Widgets.Panel(c, area, tabs ? "" : result.Question is null ? "THE GIST" : "THE ANSWER", theme, ctx.Paper,
            tabs || !state.MomentsFocused, theme.Primary);
        if (tabs)
            Tabs(c, ctx, area, moments: false);
        var inner = area.Inset(2, 1);
        var lines = Content(result, inner.Width - 1, theme);
        state.MaxScroll = Math.Max(0, lines.Count - inner.Height);
        state.Scroll = Math.Clamp(state.Scroll, 0, state.MaxScroll);
        // The text types itself out on arrival; scrolling or a snapshot shows it all.
        var budget = ctx.Snapshot || state.Scroll > 0 ? int.MaxValue : (int)Math.Max(0, (since - 0.9) * 420);
        c.PushClip(inner);
        for (var row = 0; row < inner.Height && row + state.Scroll < lines.Count; row++)
        {
            var line = lines[row + state.Scroll];
            var length = line.Spans.Sum(span => span.Text.Length);
            if (budget <= 0)
                break;
            if (length > budget)
            {
                var partial = new List<Span>();
                var left = budget;
                foreach (var span in line.Spans)
                {
                    if (left <= 0) break;
                    partial.Add(span.Text.Length <= left ? span : span with { Text = span.Text[..left] });
                    left -= span.Text.Length;
                }
                new StyledLine(partial, line.Indent).Draw(c, inner.X, inner.Y + row, inner.Width - 1);
                c.Set(inner.X + line.Indent + Math.Min(budget, inner.Width - 2), inner.Y + row, c.Ascii ? '_' : '▌', theme.Primary);
                break;
            }
            line.Draw(c, inner.X, inner.Y + row, inner.Width - 1);
            budget -= length;
        }
        c.PopClip();
        if (state.MaxScroll > 0)
        {
            // A slim scrollbar.
            var thumb = Math.Max(1, inner.Height * inner.Height / Math.Max(1, lines.Count));
            var top = inner.Y + (int)Math.Round((inner.Height - thumb) * (state.Scroll / (double)state.MaxScroll));
            for (var row = 0; row < inner.Height; row++)
                c.Set(inner.Right - 1 + 1, inner.Y + row, c.Ascii ? '|' : row + inner.Y >= top && row + inner.Y < top + thumb ? '┃' : '│',
                    row + inner.Y >= top && row + inner.Y < top + thumb ? theme.Primary : Rgb.Lerp(ctx.Paper, theme.Muted, 0.4));
        }
        c.Hotspots.Add(new Hotspot(area, "text"));
    }

    private static void Moments(Canvas c, SceneContext ctx, Rect area, WatchResult result, double since, bool tabs)
    {
        var theme = ctx.Theme;
        var state = ctx.State;
        var paper = ctx.Paper;
        if (area.Height < 6 || area.Width < 20)
            return;
        Widgets.Panel(c, area, tabs ? "" : $"KEY MOMENTS  {state.SelectedMoment + 1}/{Math.Max(1, result.Moments.Count)}", theme, paper,
            tabs || state.MomentsFocused, theme.Accent);
        if (tabs)
            Tabs(c, ctx, area, moments: true);
        if (result.Moments.Count == 0)
        {
            Widgets.Center(c, area, area.Y + area.Height / 2, "No moments this time.", theme.Muted, CellStyle.Italic);
            return;
        }
        state.SelectedMoment = Math.Clamp(state.SelectedMoment, 0, result.Moments.Count - 1);
        var moment = result.Moments[state.SelectedMoment];
        var inner = area.Inset(2, 1);
        const int timelineRows = 3;
        var body = inner.Height - timelineRows;
        // Short, wide panels put the frame beside the caption; tall ones stack them.
        var horizontal = inner.Width >= 60 && body < 13;
        Rect frame;
        int textX, textY, textWidth;
        if (horizontal)
        {
            var height = Math.Max(3, body - 1);
            var width = Math.Min(inner.Width / 2, (int)Math.Round(height * 32 / 9.0));
            height = Math.Min(height, Math.Max(3, (int)Math.Round(width * 9 / 32.0)));
            frame = new Rect(inner.X, inner.Y, width, height);
            textX = frame.Right + 2;
            textY = inner.Y;
            textWidth = inner.Right - textX;
        }
        else
        {
            var height = body - 4;
            var width = Math.Min(inner.Width, (int)Math.Round(height * 32 / 9.0));
            height = Math.Min(height, Math.Max(0, (int)Math.Round(width * 9 / 32.0)));
            frame = height >= 3 ? new Rect(inner.X + (inner.Width - width) / 2, inner.Y, width, height) : new Rect(inner.X, inner.Y, 0, 0);
            textX = inner.X;
            textY = frame.Height > 0 ? frame.Bottom + 1 : inner.Y;
            textWidth = inner.Width;
        }
        if (frame.Height > 0)
        {
            // Moments slide in from the side when the selection changes.
            var slide = ctx.Snapshot ? 1 : Math.Clamp((ctx.Time - state.MomentChangedAt) / 0.25, 0, 1);
            if (moment.Image is { } image && (since > 1.6 || ctx.Snapshot))
            {
                if (slide < 1 && !ctx.NativeImages)
                {
                    var offset = (int)((1 - Transitions.Ease(slide)) * frame.Width * 0.3);
                    Imaging.BlockImage.Draw(c, frame with { X = frame.X + offset, Width = frame.Width - offset }, image, paper);
                }
                else
                    ctx.Image(c, frame, image);
            }
            else
            {
                c.Fill(frame, Rgb.Lerp(paper, theme.Background, 0.4));
                Widgets.Center(c, frame, frame.Y + frame.Height / 2, moment.Image is null ? "(no frame for this one)" : "rolling...",
                    theme.Muted, CellStyle.Italic);
            }
            c.Hotspots.Add(new Hotspot(frame, "frame"));
        }
        var stamp = $" {Time.Stamp(moment.Seconds)} ";
        c.Text(textX, textY, stamp, theme.Background, CellStyle.Bold, background: theme.Accent);
        var titleLines = DisplayText.Wrap(DisplayText.Sanitize(moment.Title), Math.Max(4, textWidth - stamp.Length - 1));
        c.Text(textX + stamp.Length + 1, textY, titleLines[0], theme.Text, CellStyle.Bold, maxWidth: textWidth - stamp.Length - 1,
            link: result.Link(moment));
        var captionTop = textY + 1;
        var captionBottom = inner.Bottom - timelineRows - (horizontal ? 0 : 0);
        var caption = DisplayText.Wrap(DisplayText.Sanitize(moment.Caption), Math.Max(4, textWidth));
        for (var i = 0; i < caption.Count && captionTop + i < captionBottom; i++)
            c.Text(textX, captionTop + i, caption[i], theme.Muted, maxWidth: textWidth);
        Timeline(c, ctx, new Rect(inner.X, inner.Bottom - timelineRows, inner.Width, timelineRows), result);
    }

    private static void Timeline(Canvas c, SceneContext ctx, Rect area, WatchResult result)
    {
        var theme = ctx.Theme;
        var state = ctx.State;
        if (result.Sources.Count > 0)
        {
            var source = result.ForMoment(result.Moments[state.SelectedMoment]);
            c.Text(area.X, area.Y + 1, DisplayText.Sanitize(source.Video.Title ?? source.Source.DisplayName), theme.Primary, maxWidth: area.Width);
            c.Text(area.X, area.Y + 2, "Tab in the viewer to change videos", theme.Muted, maxWidth: area.Width);
            return;
        }
        var start = result.Settings.From ?? 0;
        var endTime = result.Settings.End(result.Video.DurationSeconds) ?? Math.Max(start + 1, result.Moments.Max(m => m.Seconds) * 1.05);
        var duration = Math.Max(.1, endTime - start);
        var y = area.Y + 1;
        var width = area.Width;
        for (var col = 0; col < width; col++)
        {
            var position = (result.Moments[state.SelectedMoment].Seconds - start) / duration;
            var played = col / (double)Math.Max(1, width - 1) <= position;
            c.Set(area.X + col, y, c.Ascii ? '-' : played ? '━' : '─', played ? theme.Spectrum(col / (double)width * 0.6) : theme.Muted.Scale(0.7));
        }
        foreach (var chapter in result.Video.Chapters)
        {
            var col = (int)Math.Round((chapter.Start - start) / duration * (width - 1));
            if (col > 0 && col < width)
                c.Set(area.X + col, y, c.Ascii ? '+' : '┼', theme.Muted);
        }
        for (var i = 0; i < result.Moments.Count; i++)
        {
            var moment = result.Moments[i];
            var col = Math.Clamp((int)Math.Round((moment.Seconds - start) / duration * (width - 1)), 0, width - 1);
            var selected = i == state.SelectedMoment;
            var hovered = ctx.Hovered("moment", i);
            var color = selected ? theme.Accent : hovered ? theme.Text : theme.Primary;
            c.Set(area.X + col, y, c.Ascii ? (selected ? '#' : 'o') : selected ? '◆' : '◇', color, style: CellStyle.Bold);
            c.Hotspots.Add(new Hotspot(new Rect(area.X + col - 1, y - 1, 3, 3), "moment", i));
            if (selected || hovered)
            {
                var label = Time.Stamp(moment.Seconds);
                var lx = Math.Clamp(area.X + col - label.Length / 2, area.X, area.Right - label.Length);
                c.Text(lx, y - 1, label, color, CellStyle.Bold);
            }
        }
        c.Text(area.X, y + 1, Time.Stamp(start), theme.Muted);
        var end = Time.Stamp(endTime);
        c.Text(area.Right - end.Length, y + 1, end, theme.Muted);
    }
}
