using System.Text;
using System.Text.RegularExpressions;
using Shofli.Rendering;

namespace Shofli.Ui;

internal sealed record StyledLine(IReadOnlyList<Span> Spans, int Indent = 0)
{
    public static readonly StyledLine Empty = new([]);
    public int Columns { get; } = Spans.Sum(span => DisplayText.Width(span.Text));

    public void Draw(Canvas c, int x, int y, int maxWidth)
    {
        var runs = Spans;
        if (c.Ascii && Spans.Count > 0 && Spans[0].Text is "│ " or "• ")
        {
            var copy = Spans.ToArray();
            copy[0] = copy[0] with { Text = copy[0].Text == "│ " ? "| " : "* " };
            runs = copy;
        }
        if (runs.Any(s => Bidi.NeedsLayout(s.Text)))
        {
            var rtl = Bidi.RightToLeft(runs.FirstOrDefault(span => span.Text.Any(char.IsLetter)).Text ?? "");
            Bidi.DrawRuns(c, new Rect(x + (rtl ? 0 : Indent), y, maxWidth - Indent, 1), runs);
            return;
        }
        var cursor = x + Indent;
        foreach (var span in runs)
        {
            var remaining = x + maxWidth - cursor;
            if (remaining <= 0)
                break;
            cursor += c.Text(cursor, y, span.Text, span.Color, span.Style, remaining, link: span.Link);
        }
    }
}

internal static partial class Markdown
{
    public static List<StyledLine> Layout(string markdown, int width, Theme theme, Func<double, string>? linkForSeconds,
        Rgb? textColor = null)
    {
        var text = textColor ?? theme.Text;
        var lines = new List<StyledLine>();
        width = Math.Max(8, width);
        foreach (var raw in DisplayText.Sanitize(markdown, keepNewLines: true).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0)
            {
                if (lines.Count > 0 && lines[^1].Spans.Count > 0)
                    lines.Add(StyledLine.Empty);
                continue;
            }
            var trimmed = line.TrimStart();
            var heading = HeadingPattern().Match(trimmed);
            var bullet = BulletPattern().Match(trimmed);
            if (heading.Success)
            {
                Wrap(lines, Inline(heading.Groups["text"].Value, theme.Primary, CellStyle.Bold, theme, linkForSeconds), width, "", 0);
            }
            else if (bullet.Success)
            {
                var marker = bullet.Groups["number"].Success ? bullet.Groups["number"].Value + " " : "• ";
                var nested = line.Length - trimmed.Length >= 2 ? 2 : 0;
                Wrap(lines, Inline(bullet.Groups["text"].Value, text, CellStyle.None, theme, linkForSeconds), width,
                    marker, nested, theme.Accent);
            }
            else if (trimmed.StartsWith('>'))
            {
                Wrap(lines, Inline(trimmed.TrimStart('>', ' '), theme.Muted, CellStyle.Italic, theme, linkForSeconds), width, "│ ", 0,
                    theme.Secondary);
            }
            else
                Wrap(lines, Inline(trimmed, text, CellStyle.None, theme, linkForSeconds), width, "", 0);
        }
        while (lines.Count > 0 && lines[^1].Spans.Count == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    // **bold**, *italic*/_italic_, `code`, [text](url) and timestamps (2:15) become styled spans.
    internal static List<Span> Inline(string text, Rgb color, CellStyle style, Theme theme, Func<double, string>? linkForSeconds)
    {
        var spans = new List<Span>();
        var index = 0;
        foreach (Match match in InlinePattern().Matches(text))
        {
            if (match.Index > index)
                Timestamps(spans, text[index..match.Index], color, style, theme, linkForSeconds);
            if (match.Groups["bold"].Success)
                Timestamps(spans, match.Groups["bold"].Value, theme.Text, style | CellStyle.Bold, theme, linkForSeconds);
            else if (match.Groups["italic"].Success || match.Groups["under"].Success)
                Timestamps(spans, match.Groups["italic"].Success ? match.Groups["italic"].Value : match.Groups["under"].Value,
                    color, style | CellStyle.Italic, theme, linkForSeconds);
            else if (match.Groups["code"].Success)
                spans.Add(new Span(match.Groups["code"].Value, theme.Accent, style));
            else if (match.Groups["label"].Success)
            {
                var url = match.Groups["url"].Value;
                spans.Add(new Span(match.Groups["label"].Value, theme.Primary, style | CellStyle.Underline,
                    url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url : null));
            }
            index = match.Index + match.Length;
        }
        if (index < text.Length)
            Timestamps(spans, text[index..], color, style, theme, linkForSeconds);
        return spans;
    }

    private static void Timestamps(List<Span> spans, string text, Rgb color, CellStyle style, Theme theme,
        Func<double, string>? linkForSeconds)
    {
        var index = 0;
        foreach (Match match in TimestampPattern().Matches(text))
        {
            if (match.Index > index)
                spans.Add(new Span(text[index..match.Index], color, style));
            Watching.Time.TryParse(match.Groups["time"].Value, out var seconds);
            spans.Add(new Span(match.Value, theme.Accent, style | CellStyle.Bold, linkForSeconds?.Invoke(seconds)));
            index = match.Index + match.Length;
        }
        if (index < text.Length)
            spans.Add(new Span(text[index..], color, style));
    }

    private static void Wrap(List<StyledLine> lines, List<Span> spans, int width, string marker, int indent, Rgb? markerColor = null)
    {
        var hanging = indent + DisplayText.Width(marker);
        var available = Math.Max(4, width - hanging);
        var current = new List<Span>();
        var used = 0;
        var first = true;
        void Flush()
        {
            if (first && marker.Length > 0)
                current.Insert(0, new Span(marker, markerColor ?? spans.FirstOrDefault().Color, CellStyle.Bold));
            lines.Add(new StyledLine([.. current], first ? indent : hanging));
            current.Clear();
            used = 0;
            first = false;
        }
        foreach (var span in spans)
        {
            var words = Regex.Split(span.Text, "(\\s+)");
            foreach (var word in words)
            {
                if (word.Length == 0)
                    continue;
                if (string.IsNullOrWhiteSpace(word))
                {
                    if (used > 0 && used < available)
                    {
                        current.Add(span with { Text = " " });
                        used++;
                    }
                    continue;
                }
                var piece = word;
                while (piece.Length > 0)
                {
                    var wordWidth = DisplayText.Width(piece);
                    if (used + wordWidth <= available)
                    {
                        current.Add(span with { Text = piece });
                        used += wordWidth;
                        break;
                    }
                    if (used > 0)
                    {
                        while (current.Count > 0 && current[^1].Text == " ") { current.RemoveAt(current.Count - 1); }
                        Flush();
                        continue;
                    }
                    // A long word may include wide cells or multi-codepoint graphemes.
                    var prefix = DisplayText.Prefix(piece, available);
                    current.Add(span with { Text = prefix });
                    piece = piece[prefix.Length..];
                    Flush();
                }
            }
        }
        if (current.Count > 0 || first)
            Flush();
    }

    public static string Plain(string markdown) =>
        InlinePattern().Replace(markdown, m => m.Groups["bold"].Success ? m.Groups["bold"].Value
            : m.Groups["italic"].Success ? m.Groups["italic"].Value
            : m.Groups["under"].Success ? m.Groups["under"].Value
            : m.Groups["code"].Success ? m.Groups["code"].Value
            : m.Groups["label"].Value);

    [GeneratedRegex(@"^(?<hashes>#{1,6})\s+(?<text>.+)$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^(?:[-*+]|(?<number>\d{1,2}[.)]))\s+(?<text>.+)$")]
    private static partial Regex BulletPattern();

    [GeneratedRegex(@"\*\*(?<bold>[^*]+)\*\*|(?<![\w*])\*(?<italic>[^*\s][^*]*)\*(?!\w)|(?<![\w_])_(?<under>[^_\s][^_]*)_(?!\w)|`(?<code>[^`]+)`|\[(?<label>[^\]]+)\]\((?<url>[^)\s]+)\)")]
    private static partial Regex InlinePattern();

    [GeneratedRegex(@"(?<![\d:])(?<time>\d{1,2}:\d{2}(?::\d{2})?)(?![\d:])")]
    private static partial Regex TimestampPattern();
}
