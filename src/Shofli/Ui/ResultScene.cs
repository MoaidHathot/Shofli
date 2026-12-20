using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal static class ResultScene
{
    public static void Render(Canvas c, SceneContext ctx)
    {
        var theme = ctx.Theme;
        var time = ctx.Time;
        var state = ctx.State;
        var result = state.Watch!.Result!;
        var since = ctx.Snapshot ? 100 : time - state.ScreenSince;
        var layout = Widgets.Card(c, ctx, "03", "The Verdict", "TL;DW");
        var card = layout.Card;
        var paper = ctx.Paper;
        ctx.Avatar.SetMood(Mood.Done, ctx.Snapshot ? time - 5 : time);
        ctx.Avatar.Excited = false;
        ctx.Avatar.Screen = result.Moments.FirstOrDefault(m => m.Image is not null)?.Image ?? state.Watch.Thumbnail;

        var x = card.X + 4;
        var inner = card.Width - 8;
        var roomy = card.Height >= 26;
        var heroHeight = layout.Spacious && card.Height >= 33 ? 10
            : !layout.Compact && card.Height >= 31 ? 8 : card.Height >= 14 ? 3 : 1;
        // Spend at most four spare rows on the portrait. Keep the report, selected
        // frame and moment index at their usual sizes on shorter terminals.
        if (heroHeight == 10)
            heroHeight += Math.Clamp(Math.Min((inner - 120) / 16, (card.Height - 45) / 5), 0, 4);
        Hero(c, ctx, new Rect(x, card.Y + 3, inner, heroHeight), result, since, layout);
        var top = card.Y + 3 + heroHeight + 1;
        var bottom = roomy ? card.Bottom - 4 : card.Bottom - 1;
        Widgets.Rule(c, x, top - 1, inner, theme, time, paper);
        var body = new Rect(x, top, inner, bottom - top);
        if ((inner >= 90 && body.Height >= 15) || (inner >= 134 && body.Height >= 10))
        {
            // Spend extra width on navigation and the picture, not 150-character lines.
            const int gap = 2;
            var indexWidth = inner >= 200 && body.Height >= 18 && result.Moments.Count > 1 ? Math.Clamp(inner / 6, 38, 56) : 0;
            var available = inner - (indexWidth > 0 ? indexWidth + gap : 0);
            var leftWidth = Math.Min(82, (int)(available * 0.46));
            TextPanel(c, ctx, body with { Width = leftWidth }, result, since, tabs: false);
            Moments(c, ctx, new Rect(x + leftWidth + gap, top, available - leftWidth - gap, body.Height), result, since, tabs: false);
            if (indexWidth > 0)
                MomentIndex(c, ctx, new Rect(body.Right - indexWidth, top, indexWidth, body.Height), result);
        }
        else if (inner >= 28 && body.Height >= 34)
        {
            // Tall, narrow panes have room for both panels in a vertical split.
            var pictureRows = Math.Min(body.Height * 3 / 5, inner * 9 / 32 + 10);
            TextPanel(c, ctx, body with { Height = body.Height - pictureRows - 1 }, result, since, tabs: false);
            Moments(c, ctx, new Rect(x, bottom - pictureRows, inner, pictureRows), result, since, tabs: false);
        }
        else if (state.MomentsFocused)
            Moments(c, ctx, body, result, since, tabs: true);
        else
            TextPanel(c, ctx, body, result, since, tabs: true);
        if (result.Stats is { } stats && roomy)
        {
            c.Text(x, card.Bottom - 3, $"[D] Evidence  {Widgets.Chrome(c, stats.Line)}", theme.Primary, maxWidth: inner);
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
        var quote = c.Ascii ? $"\"{verdict}\"" : $"\u201C{verdict}\u201D";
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
            var short_ = DisplayText.Wrap(quote, area.Width);
            for (var i = 0; i < Math.Min(area.Height - 1, short_.Count); i++)
                c.Text(x, area.Y + 1 + i, short_[i], theme.Text, CellStyle.Bold | CellStyle.Italic, maxWidth: area.Width);
            return;
        }
        if (!layout.Compact)
        {
            var extra = Math.Max(0, area.Height - 10);
            var avatarWidth = layout.Spacious ? 26 + extra * 5 / 2 : 20;
            ctx.Avatar.DrawVerdict(c, new Rect(x, area.Y, avatarWidth, area.Height), ctx);
            x += avatarWidth + 3;
            area = area.Inset(0, extra / 2);
        }
        var titleWidth = PixelFont.Measure("TL;DW");
        PixelFont.Draw(c, x, area.Y + 1, "TL;DW", theme, ctx.Time * 0.3, since < 1.8 ? TitleEffect.Glitch : TitleEffect.Gradient,
            reveal: Math.Clamp(since / 0.5, 0, 1));
        Widgets.Stars(c, x, area.Y + 6, result.Rating, theme, Math.Clamp((since - 0.6) / 1.2, 0, 1));
        c.Text(x + 11, area.Y + 6, $"{result.Rating:0.#}/10", theme.Warning, CellStyle.Bold);
        var quoteX = x + titleWidth + 4;
        var quoteWidth = Math.Min(100, area.Right - quoteX);
        var lines = DisplayText.Wrap(quote, Math.Max(10, quoteWidth));
        var remaining = ctx.Snapshot ? int.MaxValue : (int)Math.Max(0, (since - 0.3) * 70);
        for (var i = 0; i < Math.Min(lines.Count, 4); i++)
        {
            var line = lines[i];
            if (remaining <= 0) break;
            var visible = remaining >= 2 * line.Length ? line : DisplayText.Prefix(line, remaining);
            c.Text(quoteX, area.Y + 1 + i, visible, theme.Text, CellStyle.Bold | CellStyle.Italic, maxWidth: quoteWidth);
            remaining -= DisplayText.Width(line) + 1;
        }
        if (saved is not null && quoteWidth >= saved.Length + 2)
            Widgets.Badge(c, quoteX, area.Y + 6, saved, theme.Success, paper, 0.14);
        if (area.Height < 9)
            return;
        var meta = new List<string> { video.Title ?? result.Source.DisplayName };
        if (video.Channel is { } channel) meta.Add(channel);
        if (video.DurationSeconds is { } length) meta.Add(Time.Stamp(length));
        var metaLine = DisplayText.Truncate(string.Join(c.Ascii ? " | " : "  ·  ", meta), area.Right - x, c.Ascii);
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
        var summary = area.Width < 38 ? "SUMMARY" : "ANSWER & SUMMARY";
        var highlights = area.Width < 28 ? "CLIPS" : "KEY MOMENTS";
        foreach (var (label, id, active) in new[] { (summary, "tab-text", !moments), (highlights, "tab-moments", moments) })
        {
            var text = $" {label} ";
            c.Text(x, area.Y, text, active ? theme.Background : theme.Muted, CellStyle.Bold,
                background: active ? (moments ? theme.Accent : theme.Primary) : Rgb.Lerp(ctx.Paper, theme.Background, 0.25));
            c.Hotspots.Add(new Hotspot(new Rect(x, area.Y, text.Length, 1), id));
            x += text.Length + 1;
        }
        if (area.Right - x >= 15) c.Text(x + 1, area.Y, "Tab switches", theme.Muted, CellStyle.Italic);
    }

    private static List<StyledLine> Content(WatchView watch, int width, Theme theme)
    {
        // The first frame of a theme blend already has its destination name,
        // but not its colors. Cache the actual palette and only for this watch.
        if (watch.ReportLines is { } hit && hit.Width == width && hit.Theme == theme)
            return hit.Lines;
        var result = watch.Result!;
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
        watch.ReportLines = (width, theme, lines);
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
        var lines = Content(state.Watch!, inner.Width - 1, theme);
        var maxScroll = Math.Max(0, lines.Count - inner.Height);
        if (state.TextSize != (inner.Width, inner.Height) && state.MaxScroll > 0)
            state.Scroll = (int)Math.Round((double)state.Scroll / state.MaxScroll * maxScroll);
        state.TextSize = (inner.Width, inner.Height);
        state.MaxScroll = maxScroll;
        state.Scroll = Math.Clamp(state.Scroll, 0, state.MaxScroll);
        // The text types itself out on arrival; scrolling or a snapshot shows it all.
        var budget = ctx.Snapshot || state.Scroll > 0 ? int.MaxValue : (int)Math.Max(0, (since - 0.9) * 420);
        c.PushClip(inner);
        for (var row = 0; row < inner.Height && row + state.Scroll < lines.Count; row++)
        {
            var line = lines[row + state.Scroll];
            var length = line.Columns;
            if (budget <= 0)
                break;
            if (length > budget)
            {
                var partial = new List<Span>();
                var left = budget;
                foreach (var span in line.Spans)
                {
                    if (left <= 0) break;
                    int columns = DisplayText.Width(span.Text);
                    partial.Add(columns <= left ? span : span with { Text = DisplayText.Prefix(span.Text, left) });
                    left -= columns;
                }
                var visible = new StyledLine(partial, line.Indent);
                visible.Draw(c, inner.X, inner.Y + row, inner.Width - 1);
                var rtl = partial.FirstOrDefault(s => s.Text.Any(char.IsLetter)).Text is { } first && Bidi.RightToLeft(first);
                var after = Math.Min(line.Indent + visible.Columns, inner.Width - 2);
                c.Set(rtl ? inner.Right - 2 - after : inner.X + after, inner.Y + row, c.Ascii ? '_' : '▌', theme.Primary);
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
        c.Hotspots.Add(new Hotspot(tabs ? inner : area, "text"));
    }

    private static void MomentIndex(Canvas c, SceneContext ctx, Rect area, WatchResult result)
    {
        var theme = ctx.Theme;
        var state = ctx.State;
        Widgets.Panel(c, area, "JUMP TO", theme, ctx.Paper);
        var inner = area.Inset(1, 1);
        var count = result.Moments.Count;
        var stride = Math.Clamp(inner.Height / count, 2, 6);
        var visible = Math.Min(count, inner.Height / stride);
        var first = Math.Clamp(state.SelectedMoment - visible / 2, 0, count - visible);
        for (var i = first; i < first + visible; i++)
        {
            var moment = result.Moments[i];
            var row = new Rect(inner.X, inner.Y + (i - first) * stride, inner.Width, stride);
            var selected = i == state.SelectedMoment;
            var color = selected ? theme.Accent : theme.Secondary;
            if (selected || ctx.Hovered("moment", i))
                c.Fill(row, Rgb.Lerp(ctx.Paper, color, selected ? 0.18 : 0.09));
            if (selected) c.Set(row.X, row.Y, c.Ascii ? '>' : '▶', color);
            var left = row.X + 2;
            if (stride >= 4 && moment.Image is { } image)
            {
                var slot = new Rect(left, row.Y, Math.Min(16, row.Width / 3), stride - 1);
                ctx.Image(c, ctx.FitImage(slot, image), image);
                left = slot.Right + 2;
            }
            c.Text(left, row.Y, Time.Stamp(moment.Seconds), color, CellStyle.Bold);
            var width = row.Right - left - 1;
            var title = DisplayText.Wrap(DisplayText.Sanitize(moment.Title), width);
            for (var j = 0; j < Math.Min(title.Count, Math.Max(1, stride - 2)); j++)
                c.Text(left, row.Y + j + 1, title[j], selected ? theme.Text : theme.Muted, maxWidth: width);
            c.Hotspots.Add(new Hotspot(row, "moment", i));
        }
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
        var horizontal = inner.Width >= 60 && (body < 13 || inner.Width >= body * 6);
        Rect frame;
        int textX, textY, textWidth;
        if (horizontal)
        {
            var slot = new Rect(inner.X, inner.Y, inner.Width / 2, body - 1);
            frame = ctx.FitImage(slot, moment.Image);
            textX = slot.Right + 2;
            textY = inner.Y;
            textWidth = inner.Right - textX;
        }
        else
        {
            var height = body - 4;
            frame = ctx.FitImage(inner with { Height = height }, moment.Image);
            if (frame.Height < 3) frame = frame with { Height = 0 };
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
                    BlockImage.Draw(c, frame with { X = frame.X + offset, Width = frame.Width - offset }, image, paper);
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
        var captionBottom = inner.Bottom - timelineRows;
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
