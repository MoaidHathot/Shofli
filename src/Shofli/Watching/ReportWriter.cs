using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Shofli.Watching;

internal static class ReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    // Saves report.md and report.json next to the Zakira.Replay run, and to --output when given.
    public static async Task<string?> SaveAsync(WatchResult result, string? outputPath, CancellationToken cancellationToken)
    {
        string? primary = null;
        var markdown = Markdown(result);
        if (result.RunDirectory is { } run && Directory.Exists(run))
        {
            var directory = Path.Combine(run, "shofli");
            Directory.CreateDirectory(directory);
            primary = Path.Combine(directory, "report.md");
            await File.WriteAllTextAsync(primary, markdown, cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), Json(result), cancellationToken);
        }
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var target = Path.GetFullPath(outputPath);
            if (Directory.Exists(target))
                target = Path.Combine(target, "shofli-report.md");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var json = target.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            await File.WriteAllTextAsync(target, json ? Json(result) : markdown, cancellationToken);
            primary = target;
        }
        return primary;
    }

    public static string Markdown(WatchResult result)
    {
        var video = result.Video;
        var builder = new StringBuilder();
        builder.AppendLine($"# {video.Title ?? result.Source.DisplayName}").AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture, $"> {result.Verdict} **{result.Rating:0.#}/10**").AppendLine();
        if (!string.IsNullOrWhiteSpace(result.TlDr))
            builder.AppendLine($"**TL;DW:** {result.TlDr}").AppendLine();
        var facts = new List<string> { $"[Watch]({video.WebpageUrl ?? result.Source.Original})" };
        if (video.Channel is { } channel) facts.Add(channel);
        if (video.DurationSeconds is { } duration) facts.Add(Time.Stamp(duration));
        if (video.Views is not null) facts.Add($"{Time.Count(video.Views)} views");
        facts.Add($"watched by Shofli with {result.Model} ({result.ReasoningEffort}) in {Time.Elapsed(result.Elapsed)}");
        builder.AppendLine(string.Join(" · ", facts)).AppendLine();
        if (result.Question is { } question)
        {
            builder.AppendLine("## You asked").AppendLine();
            builder.AppendLine($"> {question}").AppendLine();
            builder.AppendLine(result.Answer ?? "_No answer came back._").AppendLine();
            if (result.Confidence is { } confidence)
                builder.AppendLine($"_Confidence: {confidence}_").AppendLine();
        }
        builder.AppendLine("## Summary").AppendLine();
        builder.AppendLine(result.Summary.Trim()).AppendLine();
        if (result.Takeaways.Count > 0)
        {
            builder.AppendLine("## Takeaways").AppendLine();
            foreach (var takeaway in result.Takeaways)
                builder.AppendLine($"- {takeaway}");
            builder.AppendLine();
        }
        if (result.Moments.Count > 0)
        {
            builder.AppendLine("## Key moments").AppendLine();
            foreach (var moment in result.Moments)
            {
                builder.AppendLine($"### [{Time.Stamp(moment.Seconds)}]({result.Source.DeepLink(moment.Seconds, video.WebpageUrl)}) {moment.Title}").AppendLine();
                if (moment.FramePath is { } frame)
                    builder.AppendLine($"![{moment.Title}]({new Uri(frame).AbsoluteUri})").AppendLine();
                if (!string.IsNullOrWhiteSpace(moment.Caption))
                    builder.AppendLine(moment.Caption).AppendLine();
            }
        }
        return builder.ToString();
    }

    public static string Json(WatchResult result) => JsonSerializer.Serialize(new
    {
        source = result.Source.Original,
        title = result.Video.Title,
        channel = result.Video.Channel,
        durationSeconds = result.Video.DurationSeconds,
        verdict = result.Verdict,
        rating = result.Rating,
        tldr = result.TlDr,
        summary = result.Summary,
        takeaways = result.Takeaways,
        question = result.Question,
        answer = result.Answer,
        confidence = result.Confidence,
        moments = result.Moments.Select(moment => new
        {
            seconds = moment.Seconds,
            timestamp = Time.Stamp(moment.Seconds),
            title = moment.Title,
            caption = moment.Caption,
            frame = moment.FramePath,
            link = result.Source.DeepLink(moment.Seconds, result.Video.WebpageUrl)
        }),
        model = result.Model,
        reasoningEffort = result.ReasoningEffort,
        elapsedSeconds = Math.Round(result.Elapsed.TotalSeconds, 1),
        runDirectory = result.RunDirectory,
        warnings = result.Warnings
    }, JsonOptions);
}
