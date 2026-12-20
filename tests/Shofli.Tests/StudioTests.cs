using System.Text.Json;
using System.Threading.Channels;
using Shofli.Imaging;
using Shofli.Rendering;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class StudioTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("shofli-test-");
    private CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void MultipleSheetsFeedAnOverviewSpanningTheEnding()
    {
        var frames = Enumerable.Range(1, 247).Select(i => new FrameRecord(i.ToString(), $"{i}.jpg", 1231.0 * i / 248)).ToList();
        var selected = EvidencePlanner.Overview(frames, 36);
        Assert.Equal(36, selected.Count);
        Assert.Same(frames[0], selected[0]);
        Assert.Same(frames[^1], selected[^1]);
        Assert.All(Enumerable.Range(0, 6), bin => Assert.Contains(selected, f => (int)(f.Seconds * 6 / 1231) == bin));
    }

    [Fact]
    public void FocusHonorsTheWindowAndFindsAnUnsampledAnswer()
    {
        var evidence = new Evidence([new(4, 8, "graph"), new(250, 252, "calibration graph"), new(270, 273, "final calibration graph")],
            [new("1", "a", 271.5)], [], [], 300);
        var points = EvidencePlanner.Focus(evidence, new VideoInfo(), "What does the calibration graph show at 0:04?",
            new WatchSettings { From = 200 }, [], 5);
        Assert.Equal(251, Assert.Single(points).Seconds);
    }

    [Fact]
    public void CoverageMeasuresUnionNotDuplicatedRollingCues()
    {
        var settings = new WatchSettings { From = 10, To = 30 };
        var e = new Evidence([new(4, 15, "start"), new(13, 20, "overlap"), new(26, 40, "end")], [], [], [], 40).Window(settings);
        var stats = EvidenceStats.Measure(e, new VideoInfo(), settings, []);
        Assert.Equal(14, stats.CaptionSeconds);
        Assert.Equal(.7, stats.Coverage, 2);
        Assert.Empty(e.Window(settings with { VisualOnly = true }).Transcript);
    }

    [Fact]
    public async Task PartialRunNeverPicksUpAnOldEvidenceFile()
    {
        await File.WriteAllTextAsync(Path.Combine(temp.FullName, "manifest.json"), """{"transcriptPath":"transcript.md","frames":[{"path":"last.jpg","timestampSeconds":999}]}""", Token);
        await File.WriteAllTextAsync(Path.Combine(temp.FullName, "evidence.json"), """{"transcript":[{"text":"Stale!"}]}""", Token);
        await File.WriteAllTextAsync(Path.Combine(temp.FullName, "transcript.md"), "**[01:00:02 - 01:00:05]** Big finish", Token);
        var run = new ReplayRun("r", temp.FullName, "partial", [], null, null, [], null, null, 4000);
        var e = await ReplayArtifacts.ReadRunEvidenceAsync(run, Token);
        Assert.Equal(3602, Assert.Single(e.Transcript).Start);
        Assert.Equal("Big finish", e.Transcript[0].Text);
        Assert.Equal(999, Assert.Single(e.Frames).Seconds);
    }

    [Theory]
    [InlineData("--quick", 12)]
    [InlineData("--balanced", 36)]
    [InlineData("--deep", 96)]
    public void CliAndCardUseTheSameBoundedReplayContract(string mode, int expected)
    {
        var options = AppOptions.Parse([mode, "--from", "1:10", "--to", "4:00", "--visual-only", "--language", "ar"], _ => null);
        var request = ShofliApp.Request(options, DemoData.Source, "Read this chart");
        var args = new ReplayRunner(request.Replay).AnalyzeArguments(request.Source, "test", request.Question).ToList();
        Assert.Equal(expected.ToString(), args[args.IndexOf("--frames") + 1]);
        Assert.Contains("--no-transcript", args);
        Assert.Equal("70", args[args.IndexOf("--from") + 1]);
        Assert.Equal("240", args[args.IndexOf("--to") + 1]);
        Assert.DoesNotContain("--stt", args);
        Assert.Equal(mode != "--quick", args.Contains("--ocr"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TranscriptOnlyRequiresActualSpeechAndNeverSeeksFrames(bool speech)
    {
        var options = new ReplayOptions { Settings = new WatchSettings { Mode = WatchMode.Quick, TranscriptOnly = true, SaveHistory = false } };
        var replay = new TranscriptReplay(options, temp.FullName);
        await File.WriteAllTextAsync(Path.Combine(temp.FullName, "evidence.json"), speech
            ? """{"durationSeconds":30,"transcript":[{"startSeconds":1,"endSeconds":28,"text":"The only spoken evidence."}]}"""
            : """{"durationSeconds":30,"transcript":[]}""", Token);
        using var web = new WebMetadata("test");
        var source = new VideoSource("https://example.com/talk", SourceKind.Web, null, null);
        await using var analyst = new TestAnalyst(_ => """{"summary":"ok","moments":[{"timestamp":"0:10","title":"Point"}]}""");
        var pipeline = new WatchPipeline(new WatchRequest(source, null) { Replay = options }, replay, analyst, web);
        var channel = Channel.CreateUnbounded<WatchEvent>();
        await pipeline.RunAsync(channel.Writer, Token);
        List<WatchEvent> events = [];
        await foreach (var item in channel.Reader.ReadAllAsync(Token)) events.Add(item);
        Assert.Equal(1, replay.Calls);
        if (speech)
        {
            Assert.Contains("only spoken evidence", Assert.Single(analyst.Prompts));
            Assert.Empty(Assert.Single(events.OfType<CompletedEvent>()).Result.Stats!.Supplied);
        }
        else
        {
            Assert.Empty(analyst.Prompts);
            Assert.Contains("needs a transcript", Assert.Single(events.OfType<FailedEvent>()).Message);
        }
    }

    // Optional local-media test: exercises the packaged Replay CLI, ffmpeg, evidence
    // ingestion, contact sheet, thumbnails and exports with a deterministic analyst.
    [Fact]
    public async Task LocalClipKeepsFrameEvidenceThroughHtmlExport()
    {
        var path = Environment.GetEnvironmentVariable("SHOFLI_TEST_CLIP");
        if (string.IsNullOrWhiteSpace(path)) Assert.Skip("Set SHOFLI_TEST_CLIP to an approved local MP4 of at least four seconds.");
        Assert.True(File.Exists(path));
        Assert.True(VideoSource.TryParse(Path.GetFullPath(path), out var source, out _));
        var options = new ReplayOptions { Fresh = true, Frames = 4, Settings = new WatchSettings
            { Mode = WatchMode.Quick, VisualOnly = true, Ocr = "off", SaveHistory = false } };
        using var web = new WebMetadata("test");
        await using var analyst = new TestAnalyst(_ => """{"summary":"Test pattern","moments":[{"timestamp":"0:02","title":"Middle"}]}""");
        var pipeline = new WatchPipeline(new WatchRequest(source, null) { Replay = options }, new ReplayRunner(options), analyst, web);
        var channel = Channel.CreateUnbounded<WatchEvent>();
        await pipeline.RunAsync(channel.Writer, Token);
        var events = new List<WatchEvent>();
        await foreach (var e in channel.Reader.ReadAllAsync(Token)) events.Add(e);
        Assert.DoesNotContain(events, e => e is FailedEvent);
        var result = Assert.Single(events.OfType<CompletedEvent>()).Result;
        Assert.NotEmpty(result.Stats!.Supplied);
        var moment = Assert.Single(result.Moments);
        Assert.True(File.Exists(moment.FramePath));
        Assert.NotNull(moment.Image);
        Assert.Contains("data:image/jpeg;base64,", await HtmlReport.RenderAsync(result, Token));
    }

    private sealed class TranscriptReplay(ReplayOptions options, string path) : ReplayRunner(options)
    {
        public int Calls { get; private set; }
        public override Task<ReplayCommandResult> RunAsync(IReadOnlyList<string> arguments, Action<string>? onLog, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("analyze", arguments[0]);
            Assert.Equal("0", arguments[arguments.ToList().IndexOf("--frames") + 1]);
            return Task.FromResult(new ReplayCommandResult(0, JsonSerializer.Serialize(new { runId = "r", artifactDirectory = path }), []));
        }
    }

    [Fact]
    public async Task LongTranscriptsIncludeFinalChapterInTheReduction()
    {
        var cues = Enumerable.Range(0, 2500).Select(i => new TranscriptSegment(i, i + 1, new string('x', 96) + (i == 2499 ? "FINAL ANSWER" : ""))).ToList();
        var brief = new AnalystBrief(DemoData.Source, DemoData.Video, "what was the ending?", new Evidence(cues, [], [], [], 2500), [], 6, temp.FullName);
        await using var model = new TestAnalyst(prompt => prompt.Contains("FINAL ANSWER") ? "retained ending" : "some notes");
        var digest = await TranscriptReducer.ReduceAsync(brief, model, _ => { }, Token);
        Assert.Contains("retained ending", digest);
        Assert.True(model.Prompts.Count >= 4);
    }

    [Theory]
    [InlineData("ask", false, 1, 0)]
    [InlineData("ask", true, 1, 1)]
    [InlineData("auto", false, 0, 1)]
    [InlineData("never", true, 0, 0)]
    public async Task RevisitPermissionControlsOneBoundedCapture(string policy, bool allow, int expectedQuestions, int expectedVisits)
    {
        var settings = new WatchSettings { Revisit = Enum.Parse<Revisit>(policy, true), From = 60, To = 120 };
        var replay = new RecordingReplay(temp.FullName, settings);
        var watch = DemoData.Result(null, TimeSpan.Zero) with
        {
            Settings = settings, RunId = "r", RunDirectory = temp.FullName, Stats = null,
            Evidence = new Evidence([new(80, 95, "the gauge is visible")], [], [], [], 300)
        };
        var prompts = 0;
        await using var model = new TestAnalyst(_ => """
            {"answer":"not enough","review":{"video":1,"kind":"frames","reason":"Read the gauge","times":["0:01","1:30","1:30","3:21"]}}
            """);
        var result = await FollowUp.AskAsync(watch, "Gauge?", replay, model, (plan, ct) =>
        {
            prompts++;
            Assert.Equal(90, Assert.Single(plan.Seconds));
            return Task.FromResult(allow);
        }, _ => { }, Token);
        Assert.Equal(expectedQuestions, prompts);
        Assert.Equal(expectedVisits, replay.Calls);
        Assert.Equal(expectedVisits, Assert.Single(result.Conversation).Captures.Count);
        Assert.Contains("the gauge is visible", model.Prompts[0]);
        if (allow && expectedVisits > 0)
        {
            await FollowUp.AskAsync(result, "Check it again", replay, model, (_, _) => throw new InvalidOperationException("already have this frame"), _ => { }, Token);
            Assert.Equal(1, replay.Calls);
        }
    }

    [Fact]
    public async Task HtmlKeepsLocalImagesAndSearchWithoutTreatingTheTranscriptAsMarkup()
    {
        var watch = DemoData.Result(null, TimeSpan.Zero) with { Evidence = new Evidence([new(4, 5, "</script><b>not markup</b>")], [], [], [], 7) };
        var html = await HtmlReport.RenderAsync(watch, Token);
        Assert.Contains("data:image/jpeg;base64,", html);
        Assert.Contains("&lt;b&gt;not markup", html);
        Assert.DoesNotContain("<b>not markup", html);
        Assert.Contains("type=search", html);
        Assert.Contains("&amp;t=4s", html);
    }

    [Fact]
    public void FlatPlaylistDeduplicatesVideosAndLimitsTheQueue()
    {
        using var doc = JsonDocument.Parse("""{"entries":[{"id":"wGzd_8Dv1ZA"},{"url":"https://www.youtube.com/watch?v=wGzd_8Dv1ZA"},null,{"url":"file:///tmp/no"},{"url":"https://example.com/b"},{"url":"https://example.com/c"}]}""");
        var list = ReplayRunner.CollectionEntries(doc, 2);
        Assert.Equal(["wGzd_8Dv1ZA", "example.com/b"], list.Select(s => s.YouTubeId ?? s.DisplayName));
    }

    [Theory]
    [InlineData("settings", "CONTROL ROOM")]
    [InlineData("history", "THE LIBRARY")]
    [InlineData("ask", "ASK SHOFLI")]
    [InlineData("transcript", "THE TRANSCRIPT")]
    [InlineData("frames", "FRAME BY FRAME")]
    [InlineData("revisit", "ONE MORE LOOK?")]
    [InlineData("evidence", "EVIDENCE")]
    public void StudioPanelsFitCompactAndFullScreens(string name, string label)
    {
        foreach (var (w, h) in new[] { (40, 16), (80, 24), (132, 42) })
        {
            var ui = new ShofliUi(new UiOptions("test") { Parameters = new AppOptions { Snapshot = name } }, new DemoWatchService());
            var output = ui.Snapshot(name is "settings" or "history" ? Screen.Intake : Screen.Results, w, h, 10, ColorMode.None, false);
            Assert.Contains(label, output);
        }
    }

    [Fact]
    public void RtlVisualRunsPreserveNumbers()
    {
        Assert.True(Bidi.RightToLeft("שלב 12"));
        Assert.Contains("12:34", Bidi.Visual("مرحبا 12:34"));
        Assert.Contains("12:34", Bidi.Visual("עברית 12:34"));
    }

    private sealed class TestAnalyst(Func<string, string> reply) : IAnalyst
    {
        public string Model => "fixture";
        public string ReasoningEffort => "low";
        public List<string> Prompts { get; } = [];
        public Task<IReadOnlyList<string>> StartAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string> AskAsync(string prompt, IReadOnlyList<string> images, Action<AnalystActivity> activity, CancellationToken cancellationToken)
        {
            Prompts.Add(prompt);
            return Task.FromResult(reply(prompt));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingReplay(string dir, WatchSettings settings) : ReplayRunner(new ReplayOptions { Settings = settings })
    {
        public int Calls { get; private set; }
        public override Task<ReplayCommandResult> RunAsync(IReadOnlyList<string> arguments, Action<string>? onLog, CancellationToken cancellationToken)
        {
            Assert.Equal("frames", arguments[0]);
            Assert.Equal("90", arguments[arguments.ToList().IndexOf("--at") + 1]);
            Calls++;
            ImageComposer.SaveJpeg(DemoData.Paint(1, 90), Path.Combine(dir, "still.jpg"));
            return Task.FromResult(new ReplayCommandResult(0, """{"frames":[{"id":"f","path":"still.jpg","timestampSeconds":90}]}""", []));
        }
    }

    public void Dispose() => temp.Delete(recursive: true);
}
