using Shofli.Imaging;
using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal enum Screen { Intake, Watching, Results, Failed }

internal sealed class StageView(StageId id, string title)
{
    public StageId Id { get; } = id;
    public string Title { get; } = title;
    public StageStatus Status { get; set; }
    public string? Detail { get; set; }
    public double? Progress { get; set; }
    public double StartedAt { get; set; }
    public double EndedAt { get; set; }
}

internal sealed record FrameView(double Seconds, RgbImage Image, bool Targeted, double ArrivedAt);

internal sealed record TimedLine(double At, string Text, bool Strong = false);

// Everything the watching screen shows, updated from pipeline events on the UI thread.
internal sealed class WatchView
{
    public static StageView[] CreateStages() =>
    [
        new(StageId.Summon, "Summon"), new(StageId.Probe, "Probe"), new(StageId.Captions, "Captions"),
        new(StageId.Media, "Media"), new(StageId.Audio, "Audio"), new(StageId.Transcribe, "Transcribe"),
        new(StageId.Frames, "Frames"), new(StageId.Evidence, "Evidence"), new(StageId.Think, "Think"),
        new(StageId.Snap, "Snap"), new(StageId.Verdict, "Verdict")
    ];

    public required VideoSource Source { get; init; }
    public string? Question { get; init; }
    public VideoInfo Video { get; private set; } = new();
    public RgbImage? Thumbnail { get; private set; }
    public double ThumbnailAt { get; private set; }
    public List<FrameView> Frames { get; } = [];
    public StageView[] Stages { get; } = CreateStages();
    public List<TimedLine> Log { get; } = [];
    public List<TimedLine> Agent { get; } = [];
    public List<TimedLine> Notices { get; } = [];
    public EvidenceStats? Coverage { get; private set; }
    public int FrameCount { get; private set; }
    public string? QueueLabel { get; set; }
    public double StartedAt { get; init; }
    public double? FinishedAt { get; private set; }
    public WatchResult? Result { get; private set; }
    public (int Width, Theme Theme, List<StyledLine> Lines)? ReportLines { get; set; }
    public string? Error { get; private set; }
    public string? Hint { get; private set; }

    public StageView? Active => Stages.LastOrDefault(stage => stage.Status == StageStatus.Active);

    public double Progress
    {
        get
        {
            // Weighted by how long each stage usually takes.
            double[] weights = [1, 1, 0.6, 1, 0.6, 3, 2, 0.4, 4, 1, 4];
            double total = 0, done = 0;
            for (var i = 0; i < Stages.Length; i++)
            {
                total += weights[i];
                var stage = Stages[i];
                if (stage.Status is StageStatus.Done or StageStatus.Skipped or StageStatus.Warning) done += weights[i];
                else if (stage.Status == StageStatus.Active) done += weights[i] * (stage.Progress ?? 0.35);
            }
            return Math.Clamp(done / total, 0, 1);
        }
    }

    public void Apply(WatchEvent watchEvent, double now)
    {
        switch (watchEvent)
        {
            case StageEvent stage:
                var view = Stages.First(s => s.Id == stage.Stage);
                if (stage.Status == StageStatus.Active && view.Status != StageStatus.Active)
                    view.StartedAt = now;
                if (stage.Status is StageStatus.Done or StageStatus.Skipped or StageStatus.Failed && view.Status != stage.Status)
                {
                    if (view.Status == StageStatus.Pending) view.StartedAt = now;
                    view.EndedAt = now;
                }
                view.Status = stage.Status;
                if (stage.Detail is not null) view.Detail = DisplayText.RedactHome(DisplayText.Sanitize(stage.Detail));
                view.Progress = stage.Progress;
                break;
            case LogEvent log:
                Add(Log, new TimedLine(now, DisplayText.RedactHome(DisplayText.Sanitize(log.Text))), 60);
                break;
            case VideoInfoEvent info:
                Video = Clean(info.Info);
                break;
            case ThumbnailEvent thumbnail:
                Thumbnail = thumbnail.Image;
                ThumbnailAt = now;
                break;
            case FrameEvent frame:
                FrameCount++;
                Frames.Add(new FrameView(frame.Seconds, frame.Image, frame.Targeted, now));
                if (Frames.Count > 12) Frames.RemoveAt(0);
                break;
            case CoverageEvent coverage:
                Coverage = coverage.Stats;
                break;
            case AgentEvent agent:
                Add(Agent, new TimedLine(now, DisplayText.Sanitize(agent.Text), !agent.Thinking), 40);
                break;
            case NoticeEvent notice:
                Add(Notices, new TimedLine(now, DisplayText.RedactHome(DisplayText.Sanitize(notice.Text))), 12);
                break;
            case CompletedEvent completed:
                Result = completed.Result;
                ReportLines = null;
                Coverage = completed.Result.Stats;
                FinishedAt = now;
                break;
            case FailedEvent failed:
                Error = DisplayText.RedactHome(DisplayText.Sanitize(failed.Message));
                Hint = failed.Hint is null ? null : DisplayText.RedactHome(DisplayText.Sanitize(failed.Hint, keepNewLines: true));
                FinishedAt = now;
                foreach (var stage in Stages.Where(s => s.Status == StageStatus.Active))
                    stage.Status = StageStatus.Failed;
                break;
        }
    }

    private static void Add(List<TimedLine> list, TimedLine line, int limit)
    {
        if (line.Text.Length == 0)
            return;
        list.Add(line);
        if (list.Count > limit) list.RemoveAt(0);
    }

    // Remote metadata is untrusted: strip every control character before it reaches the screen.
    private static VideoInfo Clean(VideoInfo info) => info with
    {
        Title = info.Title is null ? null : DisplayText.Sanitize(info.Title),
        Channel = info.Channel is null ? null : DisplayText.Sanitize(info.Channel),
        Description = info.Description is null ? null : DisplayText.Sanitize(info.Description, keepNewLines: true),
        Tags = [.. info.Tags.Select(tag => DisplayText.Sanitize(tag)).Where(tag => tag.Length > 0)]
    };
}

internal sealed class UiState
{
    private Theme? previousTheme;
    private double themeChangedAt;

    public Screen Screen { get; private set; } = Screen.Intake;
    public double ScreenSince { get; private set; }
    public double Time { get; set; } = 2;
    public int ThemeIndex { get; set; }
    public bool Paused
    {
        get;
        set { field = value; if (value) previousTheme = null; }
    }
    public bool Help { get; set; }
    public bool Quit { get; set; }
    public AppOptions Options { get; set; } = new();
    public string? Notice { get; private set; }
    public double NoticeUntil { get; private set; }

    public Editor UrlEditor { get; } = new();
    public Editor QuestionEditor { get; } = new(1000);
    public TextField Url => UrlEditor.Input;
    public TextField Question => QuestionEditor.Input;
    public int Focus { get; set; }
    public string Model { get; set; } = "";
    public string Effort { get; set; } = "";
    public IReadOnlyList<ModelChoice> Models { get; set; } = [];
    public string? IntakeError { get; set; }
    public double IntakeErrorAt { get; set; }
    public double PressedAt { get; set; } = double.NegativeInfinity;

    public WatchView? Watch { get; set; }
    public int SelectedMoment { get; set; }
    public double MomentChangedAt { get; set; }
    public int Scroll { get; set; }
    public int MaxScroll { get; set; }
    public (int Width, int Height) TextSize { get; set; }
    public int PageRows => Math.Max(1, TextSize.Height - 1);
    public bool MomentsFocused { get; set; } = true;

    public string? HoverId { get; set; }
    public int HoverIndex { get; set; } = -1;
    public bool MotionActive => !Paused && !Help;

    public Theme Palette(bool snapshot = false)
    {
        var target = Palettes.All[ThemeIndex];
        if (snapshot || Paused || previousTheme is null)
            return target;
        var amount = Math.Clamp((Time - themeChangedAt) / 0.55, 0, 1);
        amount = amount * amount * (3 - 2 * amount);
        return amount >= 1 ? target : Theme.Blend(previousTheme, target, amount);
    }

    public void NextTheme()
    {
        previousTheme = MotionActive ? Palette() : null;
        ThemeIndex = (ThemeIndex + 1) % Palettes.All.Length;
        themeChangedAt = Time;
    }

    public void Go(Screen screen, double delay = 0)
    {
        Screen = screen;
        ScreenSince = Time + delay;
        Scroll = 0;
        HoverId = null;
    }

    public void Say(string text, double seconds = 4)
    {
        Notice = DisplayText.Sanitize(text);
        NoticeUntil = Time + seconds;
    }

    public bool ExpireMessages()
    {
        bool changed = false;
        if (Notice is not null && Time >= NoticeUntil)
        {
            Notice = null;
            changed = true;
        }
        if (IntakeError is not null && Time >= IntakeErrorAt + 6)
        {
            IntakeError = null;
            changed = true;
        }
        return changed;
    }
}

internal sealed record ModelChoice(string Id, string Name, IReadOnlyList<string> Efforts);
