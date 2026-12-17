using Shofli.Imaging;

namespace Shofli.Watching;

internal sealed record Chapter(string Title, double Start, double? End);

internal sealed record VideoInfo
{
    public string? Title { get; init; }
    public string? Channel { get; init; }
    public long? Followers { get; init; }
    public long? Views { get; init; }
    public long? Likes { get; init; }
    public long? Comments { get; init; }
    public double? DurationSeconds { get; init; }
    public DateOnly? Uploaded { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<Chapter> Chapters { get; init; } = [];
    public string? ThumbnailUrl { get; init; }
    public string? WebpageUrl { get; init; }
    public string? Platform { get; init; }
    public bool IsLive { get; init; }

    // Later sources fill gaps; they never erase what an earlier one already knew.
    public VideoInfo Merge(VideoInfo newer) => new()
    {
        Title = newer.Title ?? Title,
        Channel = newer.Channel ?? Channel,
        Followers = newer.Followers ?? Followers,
        Views = newer.Views ?? Views,
        Likes = newer.Likes ?? Likes,
        Comments = newer.Comments ?? Comments,
        DurationSeconds = newer.DurationSeconds ?? DurationSeconds,
        Uploaded = newer.Uploaded ?? Uploaded,
        Description = string.IsNullOrWhiteSpace(newer.Description) ? Description : newer.Description,
        Tags = newer.Tags.Count > 0 ? newer.Tags : Tags,
        Categories = newer.Categories.Count > 0 ? newer.Categories : Categories,
        Chapters = newer.Chapters.Count > 0 ? newer.Chapters : Chapters,
        ThumbnailUrl = newer.ThumbnailUrl ?? ThumbnailUrl,
        WebpageUrl = newer.WebpageUrl ?? WebpageUrl,
        Platform = newer.Platform ?? Platform,
        IsLive = newer.IsLive || IsLive
    };
}

internal enum StageId { Summon, Probe, Captions, Media, Audio, Transcribe, Frames, Evidence, Think, Snap, Verdict }

internal enum StageStatus { Pending, Active, Done, Skipped, Warning, Failed }

internal abstract record WatchEvent;
internal sealed record StageEvent(StageId Stage, StageStatus Status, string? Detail = null, double? Progress = null) : WatchEvent;
internal sealed record LogEvent(string Text) : WatchEvent;
internal sealed record VideoInfoEvent(VideoInfo Info) : WatchEvent;
internal sealed record ThumbnailEvent(RgbImage Image) : WatchEvent;
internal sealed record FrameEvent(double Seconds, string Path, RgbImage Image, bool Targeted) : WatchEvent;
internal sealed record AgentEvent(string Text, bool Thinking = false) : WatchEvent;
internal sealed record NoticeEvent(string Text) : WatchEvent;
internal sealed record CoverageEvent(EvidenceStats Stats) : WatchEvent;
internal sealed record QueueEvent(string Label, int Index, int Total, VideoSource Source) : WatchEvent;
internal sealed record CompletedEvent(WatchResult Result) : WatchEvent;
internal sealed record FailedEvent(string Message, string? Hint = null) : WatchEvent;

internal sealed record KeyMoment(double Seconds, string Title, string Caption)
{
    public string? FramePath { get; init; }
    public int SourceIndex { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public RgbImage? Image { get; init; }
}

internal sealed record WatchResult
{
    public required string Verdict { get; init; }
    public double Rating { get; init; }
    public required string TlDr { get; init; }
    public required string Summary { get; init; }
    public IReadOnlyList<string> Takeaways { get; init; } = [];
    public string? Question { get; init; }
    public string? Answer { get; init; }
    public string? Confidence { get; init; }
    public IReadOnlyList<KeyMoment> Moments { get; init; } = [];
    public VideoInfo Video { get; init; } = new();
    public required VideoSource Source { get; init; }
    public string? RunDirectory { get; init; }
    public string? ReportPath { get; init; }
    public string Model { get; init; } = "";
    public string ReasoningEffort { get; init; } = "";
    public TimeSpan Elapsed { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public string? RunId { get; init; }
    public Job Job { get; init; }
    public string? HistoryId { get; init; }
    public DateTimeOffset WatchedAt { get; init; } = DateTimeOffset.Now;
    public WatchSettings Settings { get; init; } = new();
    public Evidence? Evidence { get; init; }
    public EvidenceStats? Stats { get; init; }
    public IReadOnlyList<ConversationTurn> Conversation { get; init; } = [];
    public IReadOnlyList<WatchResult> Sources { get; init; } = [];
    public WatchResult ForMoment(KeyMoment moment) => Sources.Count > moment.SourceIndex ? Sources[moment.SourceIndex] : this;
    public string Link(KeyMoment moment) => ForMoment(moment).Source.DeepLink(moment.Seconds, ForMoment(moment).Video.WebpageUrl);
}

internal sealed record ConversationTurn(string Question, string Answer, string Confidence, IReadOnlyList<FrameRecord> Captures, int SourceIndex = 0,
    string Basis = "saved evidence");
