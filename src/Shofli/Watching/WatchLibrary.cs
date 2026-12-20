using System.Text.Json;
using Shofli.Imaging;

namespace Shofli.Watching;

internal sealed record LibraryEntry(string Id, string Title, DateTimeOffset Watched, string Excerpt, double? Seconds, int SourceIndex, string? RunId = null);

// One snapshot per watch. Keep text and frame references, not decoded buffers or credentials.
internal static class WatchLibrary
{
    private static string Root => Environment.GetEnvironmentVariable("SHOFLI_LIBRARY") is { Length: > 0 } path
        ? Path.GetFullPath(path) : Path.Combine(ReplayRunner.WorkingDirectory(), "library");

    public static async Task<WatchResult> FinishAsync(WatchResult result, string? output, CancellationToken token)
    {
        var save = result.Settings.SaveHistory && Directory.Exists(result.RunDirectory);
        if (save && result.HistoryId is null) result = result with { HistoryId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24] };
        result = result with { ReportPath = await ReportWriter.SaveAsync(result, output, token) };
        if (save && result.HistoryId is { } id)
        {
            Directory.CreateDirectory(Root);
            var file = FilePath(id);
            var temp = file + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var stream = File.Create(temp)) await JsonSerializer.SerializeAsync(stream, result, cancellationToken: token);
                File.Move(temp, file, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        return result;
    }

    private static string FilePath(string id)
    {
        if (id.Length is < 1 or > 100 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("Use the ID shown in history.");
        return Path.Combine(Root, id + ".json");
    }

    private static async Task<WatchResult> LoadAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<WatchResult>(stream, cancellationToken: token) ?? throw new JsonException("Empty watch entry.");
    }

    public static async Task<WatchResult> ResumeAsync(string id, CancellationToken token)
    {
        if (id == "latest") id = (await FindAsync(null, token)).FirstOrDefault()?.Id ?? throw new ArgumentException("History is empty.");
        var path = FilePath(id);
        if (!File.Exists(path))
        {
            var entry = (await FindAsync(null, token)).FirstOrDefault(item => item.RunId == id);
            if (entry is null) throw new ArgumentException($"No watch with ID {id}. Check history.");
            id = entry.Id;
            path = FilePath(id);
        }
        var result = await LoadAsync(path, token);
        var moments = new List<KeyMoment>();
        foreach (var m in result.Moments)
            moments.Add(m with { Image = m.FramePath is null ? null : (await StbImage.LoadAsync(m.FramePath, token))?.Fit(640, 360) });
        return result with { HistoryId = id, Moments = moments };
    }

    public static async Task<IReadOnlyList<LibraryEntry>> FindAsync(string? query, CancellationToken token)
    {
        List<LibraryEntry> entries = [];
        if (!Directory.Exists(Root)) return entries;
        var terms = query?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        bool Match(string text) => terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
        foreach (var path in Directory.EnumerateFiles(Root, "*.json").OrderDescending(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            WatchResult result;
            try { result = await LoadAsync(path, token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { continue; }
            var title = result.Video.Title ?? result.Source.DisplayName;
            var id = Path.GetFileNameWithoutExtension(path);
            if (terms.Length == 0 || Match(id) || Match(result.RunId ?? ""))
            {
                entries.Add(new(id, title, result.WatchedAt, result.TlDr, null, 0, result.RunId));
                continue;
            }
            var initial = entries.Count;
            foreach (var (source, index) in result.Videos().Select((r, i) => (r, i)))
            {
                var cues = source.Evidence?.Transcript ?? [];
                var hits = cues.Where(s => Match(s.Text)).Select(s => new TimedNote(s.Start, s.Text))
                    .Concat((source.Evidence?.Ocr ?? []).Where(n => Match(n.Text)))
                    .Concat(source.Moments.Where(m => Match(m.Title + " " + m.Caption)).Select(m => new TimedNote(m.Seconds, m.Caption)));
                foreach (var hit in hits.DistinctBy(n => (int)n.Seconds).Take(5))
                    entries.Add(new(id, source.Video.Title ?? title, result.WatchedAt, hit.Text, hit.Seconds, index));
            }
            if (initial == entries.Count && Match($"{title} {result.Video.Channel} {result.Summary} {result.Question} {result.Answer} {string.Join(' ', result.Conversation.Select(c => c.Answer))}"))
                entries.Add(new(id, title, result.WatchedAt, result.TlDr, null, 0));
        }
        return entries;
    }

    public static IReadOnlyList<WatchResult> Videos(this WatchResult result) => result.Sources.Count == 0 ? [result] : result.Sources;
}
