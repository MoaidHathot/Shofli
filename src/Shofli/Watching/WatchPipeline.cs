using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Shofli.Imaging;

namespace Shofli.Watching;

internal sealed record WatchRequest(VideoSource Source, string? Question)
{
    public int Moments { get; init; } = 8;
    public ReplayOptions Replay { get; init; } = new();
    public string? OutputPath { get; init; }
}

internal sealed record AnalystActivity(string Text, bool Thinking = false);

// One conversation with the model. Prompts and parsing live in the pipeline, so the SDK
// specific part stays small and replaceable.
internal interface IAnalyst : IAsyncDisposable
{
    string Model { get; }
    string ReasoningEffort { get; }
    Task<IReadOnlyList<string>> StartAsync(CancellationToken cancellationToken);
    Task<string> AskAsync(string prompt, IReadOnlyList<string> images, Action<AnalystActivity> activity,
        CancellationToken cancellationToken);
}

internal interface IWatchPipeline
{
    Task RunAsync(ChannelWriter<WatchEvent> events, CancellationToken cancellationToken);
}

internal sealed class WatchPipeline(WatchRequest request, ReplayRunner replay, IAnalyst analyst, WebMetadata web)
    : IWatchPipeline
{
    private static readonly StageId[] AnalysisStages =
        [StageId.Summon, StageId.Probe, StageId.Captions, StageId.Media, StageId.Audio, StageId.Transcribe, StageId.Frames, StageId.Evidence];
    internal const int BotCheckAttempts = 3;
    private readonly Dictionary<string, RgbImage> images = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> seenFrames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();
    private ChannelWriter<WatchEvent> writer = null!;
    private VideoInfo video = new();
    private StageId current = StageId.Summon;
    private volatile bool thumbnail;
    private volatile bool cached;

    // The wait before a retry grows with each attempt.
    internal TimeSpan RetryPause { get; init; } = TimeSpan.FromSeconds(2);

    public async Task RunAsync(ChannelWriter<WatchEvent> events, CancellationToken cancellationToken)
    {
        writer = events;
        var clock = Stopwatch.StartNew();
        try
        {
            await RunCoreAsync(clock, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Emit(new FailedEvent("Cancelled. I stopped watching."));
        }
        catch (WatchException ex)
        {
            Emit(new StageEvent(current, StageStatus.Failed, ex.Message));
            Emit(new FailedEvent(ex.Message, ex.Hint));
        }
        catch (Exception ex)
        {
            Emit(new StageEvent(current, StageStatus.Failed, ex.Message));
            Emit(new FailedEvent(ex.Message, ex.InnerException?.Message));
        }
        finally
        {
            events.TryComplete();
        }
    }

    private async Task RunCoreAsync(Stopwatch clock, CancellationToken cancellationToken)
    {
        using var watchers = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            await WatchAsync(clock, watchers, cancellationToken);
        }
        finally
        {
            // However the watch ended, nothing keeps polling its run folder afterwards.
            await watchers.CancelAsync();
        }
    }

    private async Task WatchAsync(Stopwatch clock, CancellationTokenSource watchers, CancellationToken cancellationToken)
    {
        // If Copilot can't start (sign-in, model), stop the video analysis right away.
        using var analysis = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var quick = QuickMetadataAsync(watchers.Token);
        var warmup = WarmUpAnalystAsync(cancellationToken);
        _ = warmup.ContinueWith(_ => analysis.Cancel(), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        var startedAt = DateTime.UtcNow;
        Task? folderWatch = null;

        Emit(new StageEvent(StageId.Summon, StageStatus.Active, "waking up Zakira.Replay"));
        void OnReplayLine(string line)
        {
            Emit(new LogEvent(line));
            if (line.Contains("Reusing cached run", StringComparison.OrdinalIgnoreCase))
                cached = true;
            if (ReplayProgress.RunDirectory(line) is { } directory)
            {
                lock (gate)
                    folderWatch ??= WatchRunFolderAsync(directory, startedAt, watchers.Token);
                Advance(StageId.Probe, "asking yt-dlp what this is", null);
            }
            else if (ReplayProgress.Classify(line) is { } step)
                Advance(step.Stage, step.Detail, step.Progress);
        }

        ReplayRun run;
        for (var attempt = 1; ; attempt++)
        {
            var arguments = replay.AnalyzeArguments(request.Source, $"shofli-{Guid.NewGuid():N}"[..20]);
            Emit(new LogEvent(replay.Describe(arguments)));
            ReplayCommandResult result;
            try
            {
                result = await replay.RunAsync(arguments, OnReplayLine, analysis.Token);
            }
            catch (OperationCanceledException) when (warmup.IsFaulted && !cancellationToken.IsCancellationRequested)
            {
                await watchers.CancelAsync();
                await warmup;
                throw;
            }
            using (var json = result.TryParseJson())
            {
                var parsed = json is null ? null : ReplayArtifacts.ParseRun(json);
                if (parsed is not null && (result.ExitCode == 0 || parsed.Status == "partial") && parsed.Status != "failed")
                {
                    run = parsed;
                    break;
                }
                var failure = ReplayFailure.From(parsed?.FailureMessage, parsed?.FailureHint, result.ErrorTail);
                // YouTube's bot check is sporadic, so a second (or third) knock usually gets in.
                if (!failure.BotCheck || attempt >= BotCheckAttempts)
                    throw new WatchException(failure.Message, failure.Details);
            }
            Emit(new NoticeEvent($"YouTube thinks I'm a bot. Rude. Knocking again ({attempt + 1} of {BotCheckAttempts})..."));
            Emit(new StageEvent(current, StageStatus.Active, "YouTube wants proof I'm human; trying again"));
            await Task.Delay(RetryPause * attempt, analysis.Token);
        }
        foreach (var warning in run.Warnings.Where(w => !w.IsMissingTranscript))
            Emit(new NoticeEvent(warning.ToString()));
        await watchers.CancelAsync();
        if (folderWatch is not null)
            await Swallow(folderWatch);
        await Swallow(quick);
        foreach (var stage in AnalysisStages)
            Advance(stage, run.Reused || cached ? "from cache" : null, null, final: true, cached: run.Reused || cached);

        if (await ReplayArtifacts.ReadManifestInfoAsync(run.Directory, cancellationToken) is { } manifest)
            Publish(manifest);
        if (video.DurationSeconds is null && run.DurationSeconds is { } runDuration)
            Publish(new VideoInfo { DurationSeconds = runDuration });
        var evidence = await ReplayArtifacts.ReadEvidenceAsync(run.Directory, cancellationToken);
        if (video.DurationSeconds is null && evidence.DurationSeconds is { } evidenceDuration)
            Publish(new VideoInfo { DurationSeconds = evidenceDuration });
        foreach (var frame in evidence.Frames)
            await AddFrameAsync(frame.Path, frame.Seconds, false, cancellationToken);
        if (!thumbnail && evidence.Frames.Count > 0 && images.TryGetValue(evidence.Frames[evidence.Frames.Count / 3].Path, out var still))
        {
            thumbnail = true;
            Emit(new ThumbnailEvent(still));
        }
        if (evidence.Transcript.Count == 0)
            MissingTranscript(run.Warnings.FirstOrDefault(w => w.IsMissingTranscript));

        // The model: pick moments, snap exact frames, then write the verdict.
        var warnings = await warmup;
        foreach (var warning in warnings)
            Emit(new NoticeEvent(warning));
        var duration = video.DurationSeconds;
        var count = Math.Clamp(request.Moments, duration is < 30 ? 3 : 5, 10);
        var brief = new AnalystBrief(request.Source, video, request.Question, evidence, run.SheetPaths, count, run.Directory);
        Emit(new StageEvent(StageId.Think, StageStatus.Active, $"{analyst.Model} is picking the juiciest moments"));
        var picksText = await analyst.AskAsync(AnalystPrompts.PickMoments(brief), [.. run.SheetPaths.Take(1)], Activity, cancellationToken);
        var picks = AnalystJson.ParseMoments(picksText, duration, count);
        if (picks.Count == 0)
        {
            Emit(new NoticeEvent("The model got creative with its JSON; I picked evenly spaced moments instead."));
            picks = EvenlySpaced(evidence, duration, count);
        }
        Emit(new StageEvent(StageId.Think, StageStatus.Done, $"{picks.Count} moments picked"));

        Emit(new StageEvent(StageId.Snap, StageStatus.Active, $"snapping {picks.Count} frames"));
        var snapped = await SnapAsync(run.RunId, picks, evidence, cancellationToken);
        Emit(new StageEvent(StageId.Snap, StageStatus.Done, $"{snapped.Count(m => m.Frame is not null)} frames in the can"));

        Emit(new StageEvent(StageId.Verdict, StageStatus.Active, "writing the verdict"));
        var sheet = ComposeMoments(run.Directory, snapped);
        var reportText = await analyst.AskAsync(AnalystPrompts.WriteReport(brief, snapped), sheet is null ? [] : [sheet],
            Activity, cancellationToken);
        var report = AnalystJson.ParseReport(reportText, duration);
        if (report is null)
        {
            Emit(new AgentEvent("That wasn't valid JSON. Asking again, nicely."));
            reportText = await analyst.AskAsync("Your last reply was not a valid JSON object. Reply again with ONLY the JSON object, nothing else.",
                [], Activity, cancellationToken);
            report = AnalystJson.ParseReport(reportText, duration)
                ?? new AnalystReport("I watched it, but my notes came out messy.", 0, "", reportText.Trim(), [], null, null, []);
        }
        Emit(new StageEvent(StageId.Verdict, StageStatus.Done, $"rated {report.Rating:0.#}/10"));

        var moments = BuildMoments(report, snapped);
        var watchResult = new WatchResult
        {
            Verdict = report.Verdict,
            Rating = report.Rating,
            TlDr = report.TlDr,
            Summary = report.Summary,
            Takeaways = report.Takeaways,
            Question = request.Question,
            Answer = request.Question is null ? null : report.Answer,
            Confidence = request.Question is null ? null : report.Confidence,
            Moments = moments,
            Video = video,
            Source = request.Source,
            RunDirectory = run.Directory,
            Model = analyst.Model,
            ReasoningEffort = analyst.ReasoningEffort,
            Elapsed = clock.Elapsed,
            Warnings = [.. run.Warnings.Select(w => w.ToString())]
        };
        watchResult = watchResult with { ReportPath = await ReportWriter.SaveAsync(watchResult, request.OutputPath, cancellationToken) };
        Emit(new CompletedEvent(watchResult));
    }

    // A completed caption search doesn't mean Replay found any speech. Show one explanation
    // in the activity log, and leave the short reason visible after the log scrolls away.
    private void MissingTranscript(ReplayWarning? warning)
    {
        var (label, reason) = warning?.Code switch
        {
            "CAPTIONS_RATE_LIMITED" => ("HTTP 429", "Captions rate-limited (HTTP 429)."),
            "CAPTIONS_DOWNLOAD_FAILED" => ("failed", ReplayFailure.FirstSentence(warning.Message) ?? "Caption download failed."),
            _ => ("none", "No usable transcript.")
        };
        var hint = request.Replay.SpeechToText ? "" : " Try --stt.";
        Emit(new StageEvent(StageId.Captions, StageStatus.Warning, label));
        Emit(new NoticeEvent($"{reason}{hint} I'll use the frames and metadata."));
    }

    private async Task<IReadOnlyList<string>> WarmUpAnalystAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await analyst.StartAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new WatchException("Couldn't start the Copilot session.", ex.Message);
        }
    }

    private void Activity(AnalystActivity activity) => Emit(new AgentEvent(activity.Text, activity.Thinking));

    private async Task<List<SnappedMoment>> SnapAsync(string runId, IReadOnlyList<MomentPick> picks, Evidence evidence,
        CancellationToken cancellationToken)
    {
        var captured = new List<FrameRecord>();
        try
        {
            var result = await replay.RunAsync(replay.FramesArguments(runId, picks.Select(p => p.Seconds)),
                line => Emit(new LogEvent(line)), cancellationToken);
            using var json = result.TryParseJson();
            if (json is not null)
                captured.AddRange(ReplayArtifacts.ParseCapturedFrames(json));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Emit(new NoticeEvent($"Couldn't capture exact frames ({ex.Message}); using the closest ones I already have."));
        }
        foreach (var frame in captured)
            await AddFrameAsync(frame.Path, frame.Seconds, true, cancellationToken);
        // Exact captures first, then the nearest baseline frame within a few seconds.
        var pool = captured.Concat(evidence.Frames).Where(frame => images.ContainsKey(frame.Path)).ToList();
        return [.. picks.Select(pick => new SnappedMoment(pick, pool
            .Where(frame => Math.Abs(frame.Seconds - pick.Seconds) <= 4)
            .OrderBy(frame => Math.Abs(frame.Seconds - pick.Seconds))
            .FirstOrDefault()))];
    }

    // Models may accept a single image per prompt: tile the moments into one labeled sheet.
    private string? ComposeMoments(string runDirectory, IReadOnlyList<SnappedMoment> snapped)
    {
        var cells = snapped.Select((moment, index) => (moment, index))
            .Where(item => item.moment.Frame is not null && images.ContainsKey(item.moment.Frame.Path))
            .Select(item => (images[item.moment.Frame!.Path], $"#{item.index + 1} {Time.Stamp(item.moment.Pick.Seconds)}"))
            .ToList();
        if (cells.Count == 0)
            return null;
        try
        {
            var path = Path.Combine(runDirectory, "shofli", $"moments-{DateTime.Now:yyyyMMdd-HHmmss}.jpg");
            ImageComposer.SaveJpeg(ImageComposer.Grid(cells), path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Emit(new NoticeEvent($"Couldn't write the moments sheet ({ex.Message}); the model will go by the transcript."));
            return null;
        }
    }

    private List<KeyMoment> BuildMoments(AnalystReport report, IReadOnlyList<SnappedMoment> snapped)
    {
        var drafts = report.Moments.Count > 0
            ? report.Moments
            : [.. snapped.Select(moment => new MomentDraft(moment.Pick.Seconds, moment.Pick.Title, moment.Pick.Why))];
        var moments = new List<KeyMoment>();
        foreach (var draft in drafts)
        {
            var frame = snapped.Where(moment => moment.Frame is not null)
                .OrderBy(moment => Math.Abs(moment.Pick.Seconds - draft.Seconds))
                .Select(moment => moment.Frame)
                .FirstOrDefault(candidate => Math.Abs(candidate!.Seconds - draft.Seconds) <= 6);
            moments.Add(new KeyMoment(draft.Seconds, draft.Title, draft.Caption)
            {
                FramePath = frame?.Path,
                Image = frame is not null && images.TryGetValue(frame.Path, out var image) ? image : null
            });
        }
        return moments;
    }

    private static List<MomentPick> EvenlySpaced(Evidence evidence, double? duration, int count)
    {
        var length = duration ?? evidence.Frames.LastOrDefault()?.Seconds ?? 60;
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            var seconds = length * (i + 0.5) / count;
            var words = evidence.Transcript.FirstOrDefault(s => s.End >= seconds)?.Text ?? "";
            return new MomentPick(seconds, words.Length > 0 ? string.Join(' ', words.Split(' ').Take(5)) : $"Moment {i + 1}", words);
        })];
    }

    private async Task QuickMetadataAsync(CancellationToken cancellationToken)
    {
        if (request.Source.Kind != SourceKind.YouTube)
            return;
        var info = web.YouTubeAsync(request.Source, cancellationToken);
        var image = web.ImageAsync(WebMetadata.YouTubeThumbnails(request.Source.YouTubeId!), cancellationToken);
        if (await info is { } quickInfo)
            Publish(quickInfo);
        if (await image is { } picture)
        {
            thumbnail = true;
            Emit(new ThumbnailEvent(picture));
        }
    }

    // While Zakira.Replay works, new frames and the yt-dlp dump show up in the run folder.
    private async Task WatchRunFolderAsync(string directory, DateTime startedAt, CancellationToken cancellationToken)
    {
        var infoRead = false;
        var frames = Path.Combine(directory, "frames");
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(350, cancellationToken);
                var infoPath = Path.Combine(directory, "yt-dlp.info.json");
                if (!infoRead && File.Exists(infoPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(infoPath) > TimeSpan.FromMilliseconds(400))
                {
                    infoRead = true;
                    if (await ReplayArtifacts.ReadYtDlpInfoAsync(infoPath, cancellationToken) is { } info)
                    {
                        Publish(info);
                        if (!thumbnail && info.ThumbnailUrl is { } url && await web.ImageAsync([url], cancellationToken) is { } picture)
                        {
                            thumbnail = true;
                            Emit(new ThumbnailEvent(picture));
                        }
                    }
                }
                if (!Directory.Exists(frames))
                    continue;
                foreach (var file in new DirectoryInfo(frames).EnumerateFiles("*.jpg").OrderBy(f => f.Name))
                {
                    if (file.LastWriteTimeUtc < startedAt.AddSeconds(-2) || DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromMilliseconds(250))
                        continue;
                    if (ReplayArtifacts.TryParseFrameName(file.Name, out var seconds))
                        await AddFrameAsync(file.FullName, seconds, false, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // The folder is being written to; try again on the next tick.
            }
        }
    }

    private async Task AddFrameAsync(string path, double seconds, bool targeted, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!seenFrames.Add(path))
                return;
        }
        if (await RgbImage.LoadAsync(path, cancellationToken) is not { } image)
        {
            lock (gate) seenFrames.Remove(path);
            return;
        }
        lock (gate) images[path] = image;
        Emit(new FrameEvent(seconds, path, image, targeted));
    }

    private void Publish(VideoInfo info)
    {
        lock (gate) video = video.Merge(info);
        Emit(new VideoInfoEvent(video));
    }

    private void Advance(StageId stage, string? detail, double? progress, bool final = false, bool cached = false)
    {
        lock (gate)
        {
            if (final)
            {
                // At the end, stages that never started were simply not needed (or came from cache).
                if (stage == current || (cached && stage > current))
                    Emit(new StageEvent(stage, StageStatus.Done, detail));
                else if (stage > current)
                    Emit(new StageEvent(stage, StageStatus.Skipped));
                return;
            }
            if (stage < current)
                return;
            if (stage == current)
            {
                Emit(new StageEvent(stage, StageStatus.Active, detail, progress));
                return;
            }
            Emit(new StageEvent(current, StageStatus.Done));
            foreach (var skipped in AnalysisStages.Where(s => s > current && s < stage))
                Emit(cached ? new StageEvent(skipped, StageStatus.Done, "from cache") : new StageEvent(skipped, StageStatus.Skipped));
            current = stage;
            Emit(new StageEvent(stage, StageStatus.Active, detail, progress));
        }
    }

    private void Emit(WatchEvent watchEvent) => writer.TryWrite(watchEvent);

    private static async Task Swallow(Task task)
    {
        try { await task; }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or JsonException) { }
    }
}

internal sealed class WatchException(string message, string? hint = null) : Exception(message)
{
    public string? Hint { get; } = hint;
}
