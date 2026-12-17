using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Shofli.Imaging;

namespace Shofli.Watching;

internal sealed record WatchRequest(VideoSource Source, string? Question)
{
    public int Moments { get; init; } = 8;
    public ReplayOptions Replay { get; init; } = new();
    public WatchSettings Settings => Replay.Settings;
    public Job Job { get; init; }
    public string? Other { get; init; }
    public string? OutputPath { get; init; }
}

internal sealed record AnalystActivity(string Text, bool Thinking = false);

// One conversation with the model. Prompts and parsing live in the pipeline, so the SDK
// specific part stays small and replaceable.
internal interface IAnalyst : IAsyncDisposable
{
    string Model { get; }
    string ReasoningEffort { get; }
    bool SupportsVision => true;
    IAnalyst? Fork() => null;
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
    private readonly HashSet<string> seenFrames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<double> supplied = [];
    private int passes;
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
            var arguments = replay.AnalyzeArguments(request.Source, $"shofli-{Guid.NewGuid():N}"[..20], request.Question);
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

        current = StageId.Evidence;
        if (await ReplayArtifacts.ReadManifestInfoAsync(run.Directory, cancellationToken) is { } manifest)
            Publish(manifest);
        if (video.DurationSeconds is null && run.DurationSeconds is { } runDuration)
            Publish(new VideoInfo { DurationSeconds = runDuration });
        var settings = request.Settings;
        var evidence = (await ReplayArtifacts.ReadRunEvidenceAsync(run, cancellationToken)).Window(settings);
        if (run.Status == "partial") Emit(new NoticeEvent("Replay stopped early. Using just the artifacts it recovered."));
        if (video.DurationSeconds is null && evidence.DurationSeconds is { } evidenceDuration)
            Publish(new VideoInfo { DurationSeconds = evidenceDuration });
        if (settings.From is not null || settings.To is not null)
            video = video with { Chapters = [.. video.Chapters.Where(c => c.Start < (settings.To ?? double.PositiveInfinity) && c.End > (settings.From ?? 0))], Description = null };
        if (!settings.VisualOnly && evidence.Transcript.Count == 0)
        {
            MissingTranscript(run.Warnings.FirstOrDefault(w => w.IsMissingTranscript));
            if (settings.TranscriptOnly || settings.RequireTranscript)
            {
                current = StageId.Captions;
                throw new WatchException("This watch needs a transcript, but none was recovered in the selected range.",
                    request.Replay.SpeechToText ? "Check the audio, language and time range." : "Enable speech-to-text (--stt) or choose a different caption track.");
            }
        }
        if (settings.VisualOnly) Emit(new StageEvent(StageId.Captions, StageStatus.Skipped));
        if (settings.TranscriptOnly) Emit(new StageEvent(StageId.Frames, StageStatus.Skipped));

        var warnings = await warmup;
        foreach (var warning in warnings)
            Emit(new NoticeEvent(warning));
        var duration = settings.End(video.DurationSeconds);
        var vision = !settings.TranscriptOnly && analyst.SupportsVision;
        if (!analyst.SupportsVision && settings.VisualOnly)
            throw new WatchException("Visual-only mode needs a model with vision.", "Pick a vision model or allow transcripts.");
        var quickMode = settings.Mode == WatchMode.Quick;
        EvidenceStats Measure() => EvidenceStats.Measure(evidence, video, settings, supplied, cached || run.Reused, run.Status == "partial", passes);
        Emit(new CoverageEvent(Measure()));
        var focus = EvidencePlanner.Focus(evidence, video, request.Question, settings, [], settings.Mode switch
        {
            WatchMode.Quick => 2, WatchMode.Deep => 8, _ => 4
        });
        if (vision && focus.Count > 0)
            evidence = await InspectAsync(run, evidence, focus, cancellationToken);
        var overview = vision ? EvidencePlanner.Overview(evidence.Frames.Where(f => f.Reason is null).ToList(), 36,
            settings.Mode != WatchMode.Quick).Concat(evidence.Frames.Where(f => f.Reason is not null)).OrderBy(f => f.Seconds).ToList() : [];
        var sheet = await FrameAccess.SheetAsync(overview, run.Directory, "overview", cancellationToken);
        if (evidence.Transcript.Count == 0 && evidence.Ocr.Count == 0 && evidence.Vision.Count == 0 && sheet is null)
            throw new WatchException("No usable text or frames to analyze.", "Try a different time range, enable speech-to-text or use a vision model.");
        if (cached || run.Reused || !thumbnail)
            foreach (var frame in EvidencePlanner.Overview(overview, 8)) await AddFrameAsync(frame.Path, frame.Seconds, false, cancellationToken);
        var count = Math.Clamp(request.Moments, duration - (settings.From ?? 0) is < 30 ? 3 : 5, 10);
        var brief = new AnalystBrief(request.Source, video, request.Question, evidence with { Frames = sheet?.Frames ?? [] },
            sheet is null ? [] : [sheet.Path], count, run.Directory) { Settings = settings, Images = sheet is not null };
        current = StageId.Think;
        Emit(new StageEvent(current, StageStatus.Active, $"{analyst.Model} is picking the juiciest moments"));
        var digest = await TranscriptReducer.ReduceAsync(brief, analyst, Activity, cancellationToken, () => passes++);
        brief = brief with { Digest = digest };
        if (settings.Mode == WatchMode.Deep && vision && evidence.Frames.Count > 0)
        {
            List<string> notes = [];
            foreach (var group in evidence.Frames.Chunk(24))
            {
                var detail = await FrameAccess.SheetAsync(group, run.Directory, "scene", cancellationToken);
                if (detail is null) continue;
                Activity(new AnalystActivity($"Inspecting scene changes · {Time.Stamp(group[0].Seconds)} to {Time.Stamp(group[^1].Seconds)}"));
                notes.Add(await AskAsync($"Inspect these time-labelled stills. Return JSON with short timestamped visual notes and exact on-screen text relevant to {request.Question}. No speculation.", detail, cancellationToken));
                Emit(new CoverageEvent(Measure()));
            }
            brief = brief with { VisualNotes = string.Join('\n', notes) };
        }
        var picksText = await AskAsync(quickMode ? AnalystPrompts.WriteReport(brief, [], quick: true) : AnalystPrompts.PickMoments(brief), sheet, cancellationToken);
        Emit(new CoverageEvent(Measure()));
        var picks = AnalystJson.ParseMoments(picksText, duration, count).Where(p => settings.Contains(p.Seconds)).ToList();
        if (picks.Count == 0)
        {
            Emit(new NoticeEvent("The model got creative with its JSON; I picked evenly spaced moments instead."));
            picks = EvenlySpaced(evidence, duration, count, settings.From ?? 0);
        }
        Emit(new StageEvent(StageId.Think, StageStatus.Done, $"{picks.Count} moments picked"));

        current = StageId.Snap;
        if (!settings.TranscriptOnly)
        {
            Emit(new StageEvent(current, StageStatus.Active, "checking the exact moments"));
            var targets = picks.Select(p => new FocusPoint(p.Seconds, p.Title)).ToList();
            if (vision && settings.SmartFrames && !quickMode)
                targets.AddRange(AnalystJson.ParseMoments(picksText, duration, 3, "inspect").Where(p => settings.Contains(p.Seconds))
                    .Select(p => new FocusPoint(p.Seconds, p.Why)));
            var needed = targets.Where(t => FrameAccess.Nearest(evidence.Frames, t.Seconds, 0.75) is null).DistinctBy(t => Math.Round(t.Seconds)).ToList();
            evidence = await InspectAsync(run, evidence, needed, cancellationToken);
            Emit(new StageEvent(current, StageStatus.Done));
        }
        else Emit(new StageEvent(current, StageStatus.Skipped));
        var snapped = picks.Select(p => new SnappedMoment(p, FrameAccess.Nearest(evidence.Frames, p.Seconds, 4))).ToList();
        current = StageId.Verdict;
        Emit(new StageEvent(current, StageStatus.Active, "writing the verdict"));
        var proof = !vision || quickMode ? null : await FrameAccess.SheetAsync(snapped.Select(s => s.Frame).OfType<FrameRecord>()
            .Concat(evidence.Frames.Where(f => f.Reason is not null && !supplied.Contains(f.Seconds))), run.Directory, "moments", cancellationToken);
        var reportText = quickMode ? picksText : await AskAsync(AnalystPrompts.WriteReport(brief with { Images = proof is not null }, snapped), proof, cancellationToken);
        var report = AnalystJson.ParseReport(reportText, duration);
        if (report is null)
        {
            Emit(new AgentEvent("That wasn't valid JSON. Asking again, nicely."));
            reportText = await AskAsync("Your last reply was not a valid JSON object. Reply again with ONLY the JSON object, nothing else.", null, cancellationToken);
            report = AnalystJson.ParseReport(reportText, duration)
                ?? new AnalystReport("I watched it, but my notes came out messy.", 0, "", reportText.Trim(), [], null, null, []);
        }
        // A verification pass can promote a discovery that wasn't in the first list.
        if (!settings.TranscriptOnly && settings.SmartFrames && !quickMode)
        {
            var additions = report.Moments.Where(m => settings.Contains(m.Seconds) && FrameAccess.Nearest(evidence.Frames, m.Seconds, 2) is null)
                .Where(m => !picks.Any(p => Math.Abs(m.Seconds - p.Seconds) < 1))
                .Take(count).Select(m => new FocusPoint(m.Seconds, m.Title)).ToList();
            evidence = await InspectAsync(run, evidence, additions, cancellationToken);
        }
        var moments = await BuildMomentsAsync(report, snapped, evidence, count, cancellationToken);
        Emit(new StageEvent(StageId.Verdict, StageStatus.Done, $"rated {report.Rating:0.#}/10"));
        var stats = Measure();
        Emit(new CoverageEvent(stats));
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
            RunId = run.RunId,
            Settings = settings,
            Evidence = evidence,
            Stats = stats,
            Model = analyst.Model,
            ReasoningEffort = analyst.ReasoningEffort,
            Elapsed = clock.Elapsed,
            Warnings = [.. run.Warnings.Select(w => w.ToString())]
        };
        watchResult = await WatchLibrary.FinishAsync(watchResult, request.OutputPath, cancellationToken);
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

    private async Task<string> AskAsync(string prompt, FrameSheet? sheet, CancellationToken token)
    {
        var reply = await analyst.AskAsync(prompt, sheet is null ? [] : [sheet.Path], Activity, token);
        if (sheet is not null) supplied.UnionWith(sheet.Frames.Select(f => f.Seconds));
        passes++;
        return reply;
    }

    private async Task<Evidence> InspectAsync(ReplayRun run, Evidence evidence, IReadOnlyList<FocusPoint> points, CancellationToken token)
    {
        if (points.Count == 0) return evidence;
        foreach (var point in points) Emit(new LogEvent($"Zooming in at {Time.Stamp(point.Seconds)} · {point.Reason}"));
        try
        {
            var captured = await FrameAccess.CaptureAsync(replay, run.RunId, run.Directory, points, line => Emit(new LogEvent(line)), token);
            foreach (var frame in captured) await AddFrameAsync(frame.Path, frame.Seconds, true, token);
            if (captured.Count < points.Count) Emit(new LogEvent($"Recovered {captured.Count}/{points.Count} close-ups; keeping the nearest available frames."));
            return evidence with { Frames = [.. evidence.Frames.Concat(captured).OrderBy(f => f.Seconds)] };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Emit(new NoticeEvent($"Couldn't capture exact frames ({ex.Message}); using the closest ones I already have."));
            return evidence;
        }
    }

    private async Task<List<KeyMoment>> BuildMomentsAsync(AnalystReport report, IReadOnlyList<SnappedMoment> snapped,
        Evidence evidence, int count, CancellationToken token)
    {
        var valid = report.Moments.Where(m => request.Settings.Contains(m.Seconds)).Take(count).ToList();
        var drafts = valid.Count > 0
            ? valid
            : [.. snapped.Select(moment => new MomentDraft(moment.Pick.Seconds, moment.Pick.Title, moment.Pick.Why))];
        var moments = new List<KeyMoment>();
        foreach (var draft in drafts)
        {
            var frame = FrameAccess.Nearest(evidence.Frames, draft.Seconds, 4);
            moments.Add(new KeyMoment(draft.Seconds, draft.Title, draft.Caption)
            {
                FramePath = frame?.Path,
                Image = frame is not null ? (await RgbImage.LoadAsync(frame.Path, token))?.Fit(640, 360) : null
            });
        }
        return moments;
    }

    private static List<MomentPick> EvenlySpaced(Evidence evidence, double? duration, int count, double start)
    {
        var length = duration ?? evidence.Frames.LastOrDefault()?.Seconds ?? evidence.Transcript.LastOrDefault()?.End ?? start + 60;
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            var seconds = start + (length - start) * (i + 0.5) / count;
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
                    if (!request.Settings.TranscriptOnly && ReplayArtifacts.TryParseFrameName(file.Name, out var seconds) && request.Settings.Contains(seconds))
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
        var preview = image.Fit(320, 180);
        if (!thumbnail)
        {
            thumbnail = true;
            Emit(new ThumbnailEvent(preview));
        }
        Emit(new FrameEvent(seconds, path, preview, targeted));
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
