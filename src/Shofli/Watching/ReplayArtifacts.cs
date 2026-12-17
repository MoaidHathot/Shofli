using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shofli.Watching;

internal sealed record TranscriptSegment(double Start, double End, string Text, string? Speaker = null);

internal sealed record FrameRecord(string Id, string Path, double Seconds, string? Reason = null, string? Hash = null);

internal sealed record TimedNote(double Seconds, string Text);

internal sealed record ReplayWarning(string Code, string Message)
{
    public bool IsMissingTranscript => Code is "CAPTIONS_RATE_LIMITED" or "CAPTIONS_DOWNLOAD_FAILED"
        or "TRANSCRIPT_NOT_FOUND_NO_STT" or "TRANSCRIPT_NOT_FOUND";

    public override string ToString() => $"{Code}: {Message}";
}

internal sealed record ReplayRun(string RunId, string Directory, string Status, IReadOnlyList<ReplayWarning> Warnings,
    string? FailureMessage, string? FailureHint, IReadOnlyList<string> SheetPaths, string? TranscriptPath,
    string? Title, double? DurationSeconds, bool Reused = false);

internal sealed record Evidence(IReadOnlyList<TranscriptSegment> Transcript, IReadOnlyList<FrameRecord> Frames,
    IReadOnlyList<TimedNote> Ocr, IReadOnlyList<TimedNote> Vision, double? DurationSeconds)
{
    public string? TranscriptKind { get; init; }
    public string? TranscriptSource { get; init; }
    public bool AudioExtracted { get; init; }
    public Evidence Window(WatchSettings s) => this with
    {
        Transcript = s.VisualOnly ? [] : [.. Transcript.Where(c => c.End > (s.From ?? 0) && c.Start < (s.To ?? double.PositiveInfinity))
            .Select(c => c with { Start = Math.Max(s.From ?? 0, c.Start), End = Math.Min(c.End, s.To ?? double.PositiveInfinity) })],
        Frames = s.TranscriptOnly ? [] : [.. Frames.Where(f => s.Contains(f.Seconds)).OrderBy(f => f.Seconds)],
        Ocr = s.TranscriptOnly ? [] : [.. Ocr.Where(n => s.Contains(n.Seconds))],
        Vision = s.TranscriptOnly ? [] : [.. Vision.Where(n => s.Contains(n.Seconds))]
    };
}

internal static partial class ReplayArtifacts
{
    public static ReplayRun? ParseRun(JsonDocument document)
    {
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        var directory = String(root, "artifactDirectory");
        var runId = String(root, "runId");
        if (directory is null || runId is null)
            return null;
        var warnings = new List<ReplayWarning>();
        if (root.TryGetProperty("warnings", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var warning in list.EnumerateArray())
                if (String(warning, "severity") is not "info" && String(warning, "message") is { } message)
                    warnings.Add(new ReplayWarning(String(warning, "code") ?? "", message));
        string? failure = null, hint = null;
        if (root.TryGetProperty("failure", out var failed) && failed.ValueKind == JsonValueKind.Object)
        {
            failure = String(failed, "message");
            hint = String(failed, "hint");
        }
        failure ??= root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString() : null;
        var sheets = new List<string>();
        if (root.TryGetProperty("sheet", out var sheet) && sheet.ValueKind == JsonValueKind.Object
            && sheet.TryGetProperty("sheets", out var tiles) && tiles.ValueKind == JsonValueKind.Array)
            foreach (var tile in tiles.EnumerateArray())
                if (String(tile, "path") is { } path)
                    sheets.Add(path);
        return new ReplayRun(runId, directory, String(root, "status") ?? "completed", warnings, failure, hint, sheets,
            String(root, "transcriptPath"), String(root, "title"),
            Time.TryParse(String(root, "duration"), out var duration) ? duration : null,
            root.TryGetProperty("reused", out var reused) && reused.ValueKind == JsonValueKind.True);
    }

    public static IReadOnlyList<FrameRecord> ParseCapturedFrames(JsonDocument document)
    {
        var frames = new List<FrameRecord>();
        if (document.RootElement.TryGetProperty("frames", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var frame in list.EnumerateArray())
                if (String(frame, "path") is { } path)
                    frames.Add(new FrameRecord(String(frame, "id") ?? "", path, Number(frame, "timestampSeconds") ?? 0));
        return frames;
    }

    public static async Task<Evidence> ReadRunEvidenceAsync(ReplayRun run, CancellationToken cancellationToken)
    {
        // Only the current manifest is authoritative after a partial run; an older
        // evidence.json might still be sitting in this directory.
        var evidence = run.Status == "partial" ? new Evidence([], [], [], [], run.DurationSeconds)
            : await ReadEvidenceAsync(run.Directory, cancellationToken);
        var manifestPath = Path.Combine(run.Directory, "manifest.json");
        var transcript = run.TranscriptPath;
        if (File.Exists(manifestPath))
        {
            await using var stream = File.OpenRead(manifestPath);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;
            transcript ??= String(root, "transcriptPath");
            evidence = evidence with
            {
                TranscriptKind = String(root, "transcriptKind"), TranscriptSource = String(root, "transcriptSource"),
                AudioExtracted = String(root, "audioPath") is not null,
                Frames = evidence.Frames.Count == 0 ? Frames(root, run.Directory) : evidence.Frames
            };
        }
        if (transcript is null || evidence.Transcript.Count > 0) return evidence;
        var path = Resolve(run.Directory, transcript);
        if (!File.Exists(path) || Path.GetRelativePath(run.Directory, path).StartsWith("..", StringComparison.Ordinal)) return evidence;
        var segments = new List<TranscriptSegment>();
        await foreach (var line in File.ReadLinesAsync(path, cancellationToken))
        {
            var cue = MarkdownCue().Match(line);
            if (!cue.Success || !Time.TryParse(cue.Groups[1].Value, out var start)) continue;
            var end = Time.TryParse(cue.Groups[2].Value, out var until) ? until : start + 1;
            segments.Add(new TranscriptSegment(start, Math.Max(start + 0.1, end), cue.Groups[3].Value.Trim()));
        }
        return evidence with { Transcript = segments };
    }

    [GeneratedRegex(@"^\s*\*{0,2}\[([\d:.]+)(?:\s*-\s*([\d:.]+))?\]\*{0,2}\s+(\S.*)$")]
    private static partial Regex MarkdownCue();

    public static async Task<Evidence> ReadEvidenceAsync(string runDirectory, CancellationToken cancellationToken)
    {
        var path = Path.Combine(runDirectory, "evidence.json");
        var transcript = new List<TranscriptSegment>();
        var frames = new List<FrameRecord>();
        var ocr = new List<TimedNote>();
        var vision = new List<TimedNote>();
        double? duration = null;
        if (!File.Exists(path))
            return new Evidence(transcript, frames, ocr, vision, duration);
        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        duration = Number(root, "durationSeconds");
        if (root.TryGetProperty("transcript", out var segments) && segments.ValueKind == JsonValueKind.Array)
            foreach (var segment in segments.EnumerateArray())
            {
                var text = String(segment, "text");
                if (string.IsNullOrWhiteSpace(text))
                    continue;
                transcript.Add(new TranscriptSegment(Number(segment, "startSeconds") ?? 0, Number(segment, "endSeconds") ?? 0,
                    text.Trim(), String(segment, "speakerDisplayName") ?? String(segment, "speakerId")));
            }
        frames.AddRange(Frames(root, runDirectory));
        Notes(root, "ocr", "text", ocr);
        Notes(root, "vision", "description", vision);
        return new Evidence(transcript, frames, ocr, vision, duration);
    }

    private static List<FrameRecord> Frames(JsonElement root, string directory)
    {
        List<FrameRecord> frames = [];
        if (root.TryGetProperty("frames", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var frame in list.EnumerateArray())
                if (String(frame, "path") is { } relative)
                    frames.Add(new FrameRecord(String(frame, "id") ?? "", Resolve(directory, relative),
                        Number(frame, "timestampSeconds") ?? 0, Hash: String(frame, "perceptualHash")));
        return frames;
    }

    // yt-dlp's dump can be over 10 MB (every format of every stream); only a handful of
    // top-level properties matter for the card.
    public static async Task<VideoInfo?> ReadYtDlpInfoAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            DateOnly? uploaded = DateOnly.TryParseExact(String(root, "upload_date"), "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) ? date : null;
            var chapters = new List<Chapter>();
            if (root.TryGetProperty("chapters", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var chapter in list.EnumerateArray())
                    if (String(chapter, "title") is { } title)
                        chapters.Add(new Chapter(title, Number(chapter, "start_time") ?? 0, Number(chapter, "end_time")));
            return new VideoInfo
            {
                Title = String(root, "title"),
                Channel = String(root, "channel") ?? String(root, "uploader"),
                Followers = Long(root, "channel_follower_count"),
                Views = Long(root, "view_count"),
                Likes = Long(root, "like_count"),
                Comments = Long(root, "comment_count"),
                DurationSeconds = Number(root, "duration"),
                Uploaded = uploaded,
                Description = String(root, "description"),
                Tags = Strings(root, "tags"),
                Categories = Strings(root, "categories"),
                Chapters = chapters,
                ThumbnailUrl = BestJpegThumbnail(root) ?? String(root, "thumbnail"),
                WebpageUrl = String(root, "webpage_url"),
                Platform = String(root, "extractor_key"),
                IsLive = root.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<VideoInfo?> ReadManifestInfoAsync(string runDirectory, CancellationToken cancellationToken)
    {
        var path = Path.Combine(runDirectory, "manifest.json");
        if (!File.Exists(path))
            return null;
        try
        {
            await using var stream = File.OpenRead(path);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            var info = new VideoInfo
            {
                Title = String(root, "title"),
                WebpageUrl = String(root, "webpageUrl"),
                DurationSeconds = Time.TryParse(String(root, "duration"), out var duration) ? duration : null
            };
            if (!root.TryGetProperty("sourceDetails", out var details) || details.ValueKind != JsonValueKind.Object)
                return info;
            var chapters = new List<Chapter>();
            if (details.TryGetProperty("chapters", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var chapter in list.EnumerateArray())
                    if (String(chapter, "title") is { } title)
                        chapters.Add(new Chapter(title, Number(chapter, "startSeconds") ?? 0, Number(chapter, "endSeconds")));
            return info with
            {
                Channel = String(details, "channel") ?? String(details, "uploader"),
                Description = String(details, "description"),
                Views = Long(details, "viewCount"),
                Likes = Long(details, "likeCount"),
                Comments = Long(details, "commentCount"),
                Uploaded = DateOnly.TryParse(String(details, "uploadDate"), CultureInfo.InvariantCulture, out var date) ? date : null,
                Tags = Strings(details, "tags"),
                Categories = Strings(details, "categories"),
                Chapters = chapters
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // frame-001-00-22.jpg (mm-ss) or frame-012-01-02-03.jpg (hh-mm-ss).
    public static bool TryParseFrameName(string fileName, out double seconds)
    {
        seconds = 0;
        var match = FrameName().Match(fileName);
        if (!match.Success)
            return false;
        var parts = match.Groups["time"].Value.Split('-').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        seconds = parts.Length == 3 ? parts[0] * 3600 + parts[1] * 60 + parts[2] : parts[0] * 60 + parts[1];
        return true;
    }

    private static string Resolve(string runDirectory, string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(runDirectory, path.Replace('/', Path.DirectorySeparatorChar)));

    private static void Notes(JsonElement root, string name, string field, List<TimedNote> notes)
    {
        if (!root.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array)
            return;
        foreach (var item in list.EnumerateArray())
            if (String(item, field) is { } text && !string.IsNullOrWhiteSpace(text))
                notes.Add(new TimedNote(Number(item, "timestampSeconds") ?? 0, text.Trim()));
    }

    private static string? BestJpegThumbnail(JsonElement root)
    {
        if (!root.TryGetProperty("thumbnails", out var list) || list.ValueKind != JsonValueKind.Array)
            return null;
        string? best = null;
        var bestWidth = 0L;
        foreach (var thumbnail in list.EnumerateArray())
        {
            var url = String(thumbnail, "url");
            if (url is null || !url.Split('?')[0].EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                continue;
            var width = Long(thumbnail, "width") ?? 0;
            if (width <= 1280 && width >= bestWidth)
            {
                best = url;
                bestWidth = width;
            }
        }
        return best;
    }

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble() : null;

    private static long? Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var number) ? number : null;

    private static IReadOnlyList<string> Strings(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        return [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)];
    }

    [GeneratedRegex(@"^(?:frame|scene)-\d+-(?<time>\d{2}-\d{2}(?:-\d{2})?)(?:-cropped)?\.(?:jpe?g|png)$", RegexOptions.IgnoreCase)]
    private static partial Regex FrameName();
}

// Maps Zakira.Replay's human-readable progress lines to pipeline stages.
internal static partial class ReplayProgress
{
    public static string? RunDirectory(string line)
    {
        const string prefix = "Run directory:";
        var index = line.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        return index >= 0 ? line[(index + prefix.Length)..].Trim() : null;
    }

    public static (StageId Stage, string? Detail, double? Progress)? Classify(string line)
    {
        if (Contains(line, "Resolving metadata")) return (StageId.Probe, "asking yt-dlp what this is", null);
        if (Contains(line, "subtitles/captions") || Contains(line, "sidecar subtitles")) return (StageId.Captions, "looking for captions", null);
        if (Contains(line, "advertises no captions")) return (StageId.Captions, "no captions - I'll use my eyes", null);
        if (Contains(line, "Resolving direct media URL")) return (StageId.Media, "finding the actual video stream", null);
        if (Contains(line, "downloading it once")) return (StageId.Media, "downloading it once for local processing", null);
        if (Contains(line, "Extracting audio")) return (StageId.Audio, "pulling the audio track", null);
        if (Contains(line, "Whisper model missing")) return (StageId.Transcribe, "downloading the Whisper model (one time)", null);
        if (ChunkPattern().Match(line) is { Success: true } chunk)
        {
            var done = double.Parse(chunk.Groups["done"].Value, CultureInfo.InvariantCulture);
            var total = Math.Max(1, double.Parse(chunk.Groups["total"].Value, CultureInfo.InvariantCulture));
            return (StageId.Transcribe, $"transcribing chunk {done:0}/{total:0}", done / total);
        }
        if (Contains(line, "Transcribing")) return (StageId.Transcribe, "listening very carefully", null);
        if (FramesPattern().Match(line) is { Success: true } frames)
            return (StageId.Frames, $"grabbing {frames.Groups["count"].Value} frames", null);
        if (Contains(line, "perceptual hashes")) return (StageId.Frames, "spotting the duplicates", null);
        if (Contains(line, "Running OCR")) return (StageId.Frames, "reading the slides", null);
        if (Contains(line, "Analyzing slide")) return (StageId.Frames, "squinting at slides", null);
        if (Contains(line, "contact sheet")) return (StageId.Evidence, "laying out the contact sheet", null);
        if (Contains(line, "Wrote manifest")) return (StageId.Evidence, "filing the evidence", null);
        return null;
    }

    private static bool Contains(string line, string value) => line.Contains(value, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"chunk\s+(?<done>\d+)\s*(?:/|of)\s*(?<total>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ChunkPattern();

    [GeneratedRegex(@"Extracting\s+(?<count>\d+)\s+frame", RegexOptions.IgnoreCase)]
    private static partial Regex FramesPattern();
}
