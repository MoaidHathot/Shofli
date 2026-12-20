using Shofli.Imaging;

namespace Shofli.Watching;

internal sealed record FrameSheet(string Path, IReadOnlyList<FrameRecord> Frames);

internal static class FrameAccess
{
    public static async Task<FrameSheet?> SheetAsync(IEnumerable<FrameRecord> frames, string directory, string name, CancellationToken token)
    {
        var requested = frames.DistinctBy(f => f.Path).OrderBy(f => f.Seconds).ToList();
        List<FrameRecord> present = [];
        List<(RgbImage, string)> cells = [];
        var width = requested.Count switch { <= 4 => 800, <= 16 => 480, _ => 320 };
        var height = width * 9 / 16;
        foreach (var frame in requested)
        {
            token.ThrowIfCancellationRequested();
            if (await StbImage.LoadAsync(frame.Path, token) is not { } image) continue;
            present.Add(frame);
            cells.Add((image.Fit(width, height), $"#{cells.Count + 1} {Time.Stamp(frame.Seconds)}"));
        }
        if (cells.Count == 0) return null;
        var path = Path.Combine(directory, "shofli", $"{name}-{Guid.NewGuid():N}.jpg");
        ImageComposer.SaveJpeg(ImageComposer.Grid(cells, width, height), path);
        return new(path, present);
    }

    public static FrameRecord? Nearest(IEnumerable<FrameRecord> frames, double timestamp, double tolerance) => frames
        .Where(f => Math.Abs(f.Seconds - timestamp) <= tolerance && File.Exists(f.Path)).MinBy(f => Math.Abs(f.Seconds - timestamp));

    public static async Task<IReadOnlyList<FrameRecord>> CaptureAsync(ReplayRunner replay, string runId, string directory,
        IReadOnlyList<FocusPoint> points, Action<string>? log, CancellationToken token)
    {
        if (points.Count == 0) return [];
        var result = await replay.RunAsync(replay.FramesArguments(runId, points.Select(p => p.Seconds).Distinct()), log, token);
        using var doc = result.TryParseJson();
        if (doc is null) return [];
        List<FrameRecord> captured = [];
        var folder = Path.Combine(directory, "shofli", "captures");
        foreach (var frame in ReplayArtifacts.ParseCapturedFrames(doc))
        {
            var point = points.MinBy(p => Math.Abs(p.Seconds - frame.Seconds))!;
            var path = Path.GetFullPath(frame.Path, directory);
            if (Math.Abs(point.Seconds - frame.Seconds) > 1 || !File.Exists(path) || !replay.Options.Settings.Contains(frame.Seconds)) continue;
            Directory.CreateDirectory(folder);
            // `frames` reuses ordinal names. Keep proof for earlier questions stable.
            var copy = Path.Combine(folder, $"{Guid.NewGuid():N}.jpg");
            File.Copy(path, copy);
            captured.Add(frame with { Path = copy, Reason = point.Reason });
        }
        return captured;
    }
}
