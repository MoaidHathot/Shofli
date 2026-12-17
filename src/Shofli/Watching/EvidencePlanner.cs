using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Shofli.Watching;

internal sealed record EvidenceStats(string Transcript, int Segments, double CaptionSeconds, double Start, double? End,
    int Extracted, int Targeted, IReadOnlyList<double> Supplied, int Ocr, int Chapters, bool Audio, bool Cached, bool Partial, int Passes)
{
    public double Coverage => End > Start ? Math.Clamp(CaptionSeconds / (End.Value - Start), 0, 1) : 0;
    public string VisualSpan => Supplied.Count == 0 ? "none" : $"{Time.Stamp(Supplied[0])} - {Time.Stamp(Supplied[^1])}";
    public string Quality
    {
        get
        {
            var bins = End > Start ? Supplied.Select(t => Math.Clamp((int)((t - Start) * 6 / (End.Value - Start)), 0, 5)).Distinct().Count() : 0;
            if (!Partial && Coverage >= 0.65 && bins >= 5) return "HIGH";
            return Coverage >= 0.45 || bins >= 4 ? "FAIR" : "LIMITED";
        }
    }

    public string Line => $"{Quality}  ·  {Segments} cues  ·  {Supplied.Count}/{Extracted} frames sent  ·  {VisualSpan}";

    public static EvidenceStats Measure(Evidence e, VideoInfo video, WatchSettings settings, IEnumerable<double> supplied,
        bool cached = false, bool partial = false, int passes = 0)
    {
        var from = settings.From ?? 0;
        var end = settings.End(video.DurationSeconds ?? e.DurationSeconds);
        var cursor = from;
        var seconds = 0.0;
        foreach (var cue in e.Transcript.OrderBy(s => s.Start))
        {
            var right = Math.Min(end ?? cue.End, cue.End);
            seconds += Math.Max(0, right - Math.Max(cursor, cue.Start));
            cursor = Math.Max(cursor, right);
        }
        var transcript = e.Transcript.Count == 0 ? settings.VisualOnly ? "off" : "unavailable" :
            string.Join(" · ", new[] { e.TranscriptKind ?? "transcript", e.TranscriptSource }.Where(s => !string.IsNullOrEmpty(s)));
        return new(transcript, e.Transcript.Count, seconds, from, end, e.Frames.Count, e.Frames.Count(f => f.Reason is not null),
            [.. supplied.Distinct().Order()], e.Ocr.Count, video.Chapters.Count, e.AudioExtracted, cached, partial, passes);
    }
}

internal sealed record FocusPoint(double Seconds, string Reason);

internal static partial class EvidencePlanner
{
    // Keep both ends and choose a strong representative per time interval. A cluster
    // of scene cuts at the beginning can't crowd the rest of the video out.
    public static IReadOnlyList<FrameRecord> Overview(IReadOnlyList<FrameRecord> frames, int limit, bool adaptive = true)
    {
        if (limit <= 0 || frames.Count == 0) return [];
        var sorted = frames.OrderBy(f => f.Seconds).ToArray();
        if (sorted.Length <= limit) return sorted;
        if (limit == 1) return [sorted[sorted.Length / 2]];
        var step = (sorted[^1].Seconds - sorted[0].Seconds) / (limit - 1);
        var picks = new List<FrameRecord> { sorted[0] };
        for (var i = 1; i < limit - 1; i++)
        {
            var center = sorted[0].Seconds + step * i;
            var index = Enumerable.Range(1, sorted.Length - 2)
                .Where(j => Math.Abs(sorted[j].Seconds - center) <= step * 0.55 && sorted[j].Seconds > picks[^1].Seconds)
                .OrderByDescending(j => (adaptive ? Change(sorted[j - 1], sorted[j]) : 0) - Math.Abs(sorted[j].Seconds - center) / Math.Max(1, step))
                .FirstOrDefault();
            if (index > 0) picks.Add(sorted[index]);
        }
        picks.Add(sorted[^1]);
        return picks;
    }

    private static double Change(FrameRecord a, FrameRecord b)
    {
        static bool Parse(string? s, out ulong n) => ulong.TryParse(s?.Replace("0x", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n);
        return Parse(a.Hash, out var x) && Parse(b.Hash, out var y) ? BitOperations.PopCount(x ^ y) / 32.0 : 0;
    }

    [GeneratedRegex(@"[\p{L}\p{Nd}]{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
    [GeneratedRegex(@"\b(?:notice|watch|look|compare|results?|chart|graph|demo|demonstrate|example|finally|conclusion|important|difference|screen|slide|here's|shows?|price|before|after)\b|\d+(?:\.\d+)?\s*(?:%|ms|Hz|°|GB|fps)|[$€£]\d", RegexOptions.IgnoreCase)]
    private static partial Regex Signal();
    [GeneratedRegex(@"\b(?:\d{1,3}:)?\d{1,3}:[0-5]\d\b")]
    private static partial Regex Timecode();

    public static string[] Terms(string? question) => [.. Words().Matches(question ?? "").Select(m => m.Value.ToLowerInvariant())
        .Where(w => w is not ("what" or "where" or "the" or "with" or "does" or "how" or "and" or "that" or "this" or "are" or "when" or "which"))
        .Distinct().Take(24)];

    public static IEnumerable<double> Timestamps(string? text)
    {
        foreach (Match m in Timecode().Matches(text ?? ""))
            if (Time.TryParse(m.Value, out var seconds)) yield return seconds;
    }

    public static IReadOnlyList<FocusPoint> Focus(Evidence evidence, VideoInfo video, string? question, WatchSettings settings,
        IReadOnlyList<MomentPick> picks, int limit)
    {
        if (limit == 0 || settings.TranscriptOnly || !settings.SmartFrames) return [];
        var terms = Terms(question);
        var candidates = new List<(double At, double Score, string Reason)>();
        foreach (var at in Timestamps(question)) candidates.Add((at, 100, "question timestamp"));
        foreach (var cue in evidence.Transcript)
        {
            var matches = terms.Count(t => cue.Text.Contains(t, StringComparison.OrdinalIgnoreCase));
            var signals = Signal().Matches(cue.Text).Count;
            if (matches + signals > 0)
                candidates.Add((cue.Start + Math.Clamp((cue.End - cue.Start) / 2, 0, 3), 5 * matches + Math.Min(4, signals),
                    matches > 0 ? "question match" : "transcript cue"));
        }
        foreach (var chapter in video.Chapters)
            candidates.Add((chapter.Start + 1, 1 + 5 * terms.Count(t => chapter.Title.Contains(t, StringComparison.OrdinalIgnoreCase)), "chapter: " + chapter.Title));
        for (var i = 1; i < evidence.Frames.Count; i++)
        {
            var a = evidence.Frames[i - 1];
            var b = evidence.Frames[i];
            var change = Change(a, b);
            if (change >= 0.48) candidates.Add(((a.Seconds + b.Seconds) / 2, change * 2, "scene change"));
        }
        var taken = picks.Select(p => p.Seconds).Concat(evidence.Frames.Select(f => f.Seconds)).ToList();
        var points = new List<FocusPoint>();
        var end = settings.End(video.DurationSeconds ?? evidence.DurationSeconds) ?? double.PositiveInfinity;
        foreach (var item in candidates.OrderByDescending(c => c.Score))
        {
            if (!settings.Contains(item.At) || item.At >= end || taken.Any(at => Math.Abs(at - item.At) < 1.1)
                || points.Any(p => Math.Abs(p.Seconds - item.At) < 6)) continue;
            points.Add(new FocusPoint(item.At, item.Reason));
            if (points.Count >= limit) break;
        }
        return points;
    }
}
