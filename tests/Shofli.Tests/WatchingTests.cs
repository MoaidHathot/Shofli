using System.Text.Json;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class AnalystJsonTests
{
    [Fact]
    public void FindsJsonInsideProseAndCodeFences()
    {
        var text = """
            Sure! Here are the moments:
            ```json
            {"moments":[{"timestamp":"0:31","title":"Thesis","why":"sets it up"},{"timestamp":"5:11","title":"Heat","why":"proof"}]}
            ```
            Hope that helps {not json}.
            """;
        var moments = AnalystJson.ParseMoments(text, duration: 754, maximum: 10);
        Assert.Equal([31.0, 311.0], moments.Select(m => m.Seconds));
        Assert.Equal("Thesis", moments[0].Title);
    }

    [Fact]
    public void MomentsAreSortedDedupedClampedAndCapped()
    {
        var text = """{"moments":[{"timestamp":"9:59"},{"timestamp":"0:10"},{"timestamp":"0:11"},{"timestamp":"0:30"},{"seconds":45}]}""";
        var moments = AnalystJson.ParseMoments(text, duration: 60, maximum: 3);
        Assert.Equal([10.0, 30.0, 45.0], moments.Select(m => m.Seconds));
    }

    [Fact]
    public void ParsesTheReport()
    {
        var text = """
            {"verdict":"Worth it.","rating":"8/10","tldr":"Popcorn pops.","summary":"- a (0:31)",
             "takeaways":["one","",  "two"],"answer":null,"confidence":null,
             "moments":[{"timestamp":"0:31","title":"Thesis","caption":"A kernel."}]}
            """;
        var report = AnalystJson.ParseReport(text, 754);
        Assert.NotNull(report);
        Assert.Equal(8, report.Rating);
        Assert.Equal(["one", "two"], report.Takeaways);
        Assert.Null(report.Answer);
        Assert.Equal(31, Assert.Single(report.Moments).Seconds);
    }

    [Fact]
    public void ReportWithoutSummaryIsRejected() => Assert.Null(AnalystJson.ParseReport("""{"verdict":"meh"}""", null));

    [Fact]
    public void TranscriptMergesShortCaptionsIntoBlocks()
    {
        TranscriptSegment[] segments =
        [
            new(0, 2, "Also hier"), new(2, 5, "sind wir"), new(5, 12, "vor den Elefanten."), new(25, 30, "Und das ist cool.")
        ];
        var transcript = AnalystPrompts.Transcript(segments, 10_000);
        Assert.Equal(["[0:00] Also hier sind wir vor den Elefanten.", "[0:25] Und das ist cool."],
            transcript.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public void PromptsMentionTheQuestionAndTheMomentCount()
    {
        VideoSource.TryParse("https://youtu.be/jNQXAC9IVRw", out var source, out _);
        var brief = new AnalystBrief(source, new VideoInfo { Title = "Me at the zoo", DurationSeconds = 19 }, "what animal?",
            new Evidence([new TranscriptSegment(0, 5, "elephants")], [], [], [], 19), [], 5, "run");
        var prompt = AnalystPrompts.PickMoments(brief);
        Assert.Contains("what animal?", prompt);
        Assert.Contains("Choose 5 key moments", prompt);
        Assert.Contains("[0:00] elephants", prompt);
    }
}

public sealed class ReplayArtifactsTests
{
    // The shape Zakira.Replay prints for `analyze --output-format json --sheet`.
    private const string RunJson = """
        {
          "runId": "jnqxac9ivrw-4b0f48e4", "status": "completed", "reused": true,
          "artifactDirectory": "C:\\temp\\runs\\jnqxac9ivrw-4b0f48e4",
          "transcriptPath": "C:\\temp\\runs\\jnqxac9ivrw-4b0f48e4\\transcript.md",
          "frameCount": 8, "title": "Me at the zoo", "duration": "00:19",
          "warnings": [
            { "code": "MEDIA_AUTO_DOWNLOADED", "message": "Downloaded once.", "source": "yt-dlp", "severity": "info" },
            { "code": "CAPTIONS_PARTIAL", "message": "Some captions missing.", "source": "yt-dlp", "severity": "warning" }
          ],
          "failure": null, "error": null,
          "sheet": { "sheets": [ { "index": 1, "path": "C:\\temp\\runs\\jnqxac9ivrw-4b0f48e4\\sheets\\sheet.jpg" } ] }
        }
        """;

    [Fact]
    public void ParsesTheRunEnvelope()
    {
        using var document = JsonDocument.Parse(RunJson);
        var run = ReplayArtifacts.ParseRun(document);
        Assert.NotNull(run);
        Assert.Equal("jnqxac9ivrw-4b0f48e4", run.RunId);
        Assert.True(run.Reused);
        Assert.Equal(19, run.DurationSeconds);
        Assert.Equal(new ReplayWarning("CAPTIONS_PARTIAL", "Some captions missing."), Assert.Single(run.Warnings));
        Assert.Single(run.SheetPaths);
    }

    [Fact]
    public void FindsJsonAfterNoiseOnStdout()
    {
        var result = new ReplayCommandResult(0, "Tool package downloaded.\n" + RunJson, []);
        using var json = result.TryParseJson();
        Assert.NotNull(json);
        Assert.Equal("completed", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void ParsesCapturedFrames()
    {
        using var document = JsonDocument.Parse("""
            {"runId":"r","frames":[{"id":"frame-001","path":"C:\\r\\frames\\frame-001-00-03.jpg","timestampSeconds":3},
                                   {"id":"frame-002","path":"C:\\r\\frames\\frame-002-00-09.jpg","timestampSeconds":9.5}]}
            """);
        var frames = ReplayArtifacts.ParseCapturedFrames(document);
        Assert.Equal([3.0, 9.5], frames.Select(f => f.Seconds));
    }

    [Theory]
    [InlineData("frame-001-00-22.jpg", 22)]
    [InlineData("frame-012-12-34.jpg", 754)]
    [InlineData("frame-120-01-02-03.jpg", 3723)]
    [InlineData("scene-0001-00-05-cropped.jpg", 5)]
    public void ReadsTimestampsFromFrameNames(string name, double expected)
    {
        Assert.True(ReplayArtifacts.TryParseFrameName(name, out var seconds));
        Assert.Equal(expected, seconds);
    }

    [Theory]
    [InlineData("Resolving metadata with yt-dlp...", "Probe")]
    [InlineData("Looking for existing subtitles/captions...", "Captions")]
    [InlineData("Resolving direct media URL for ffmpeg...", "Media")]
    [InlineData("Extracting audio with ffmpeg...", "Audio")]
    [InlineData("Transcribing audio chunk 3/12", "Transcribe")]
    [InlineData("Extracting 24 frame(s) with ffmpeg...", "Frames")]
    [InlineData("Rendering contact sheet 1/1 (8 frame(s), 6x2) -> sheet.jpg", "Evidence")]
    public void MapsProgressLinesToStages(string line, string stage) =>
        Assert.Equal(Enum.Parse<StageId>(stage), ReplayProgress.Classify(line)?.Stage);

    [Fact]
    public void TranscriptionChunksReportProgress() =>
        Assert.Equal(0.25, ReplayProgress.Classify("Transcribing audio chunk 3 of 12")?.Progress);

    [Fact]
    public void ReadsTheRunDirectoryLine() =>
        Assert.Equal(@"C:\temp\Zakira.Replay\runs\x", ReplayProgress.RunDirectory(@"Run directory: C:\temp\Zakira.Replay\runs\x"));

    [Fact]
    public async Task ReadsYtDlpMetadata()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """
                {"title":"Me at the zoo","channel":"jawed","channel_follower_count":5000,"view_count":451365864,"like_count":20186278,
                 "duration":19,"upload_date":"20050424","tags":["zoo"],"webpage_url":"https://www.youtube.com/watch?v=jNQXAC9IVRw",
                 "thumbnails":[{"url":"https://i.ytimg.com/vi/x/hq.webp","width":480},{"url":"https://i.ytimg.com/vi/x/hq.jpg","width":480},
                               {"url":"https://i.ytimg.com/vi/x/huge.jpg","width":3840}],
                 "formats":[{"format_id":"18"}]}
                """, TestContext.Current.CancellationToken);
            var info = await ReplayArtifacts.ReadYtDlpInfoAsync(path, TestContext.Current.CancellationToken);
            Assert.NotNull(info);
            Assert.Equal("jawed", info.Channel);
            Assert.Equal(new DateOnly(2005, 4, 24), info.Uploaded);
            Assert.Equal("https://i.ytimg.com/vi/x/hq.jpg", info.ThumbnailUrl);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LaterMetadataFillsGapsWithoutErasing()
    {
        var quick = new VideoInfo { Title = "Me at the zoo", Channel = "jawed" };
        var merged = quick.Merge(new VideoInfo { Views = 10, Channel = null, Tags = ["zoo"] });
        Assert.Equal("jawed", merged.Channel);
        Assert.Equal(10, merged.Views);
        Assert.Equal(["zoo"], merged.Tags);
    }

    [Fact]
    public void AnalyzeArgumentsAreBuiltForTheCli()
    {
        VideoSource.TryParse("https://www.youtube.com/watch?v=jNQXAC9IVRw&t=1s", out var source, out _);
        var runner = new ReplayRunner(new ReplayOptions { Frames = 30, CookiesFromBrowser = "edge", SpeechToText = true });
        var arguments = runner.AnalyzeArguments(source, "shofli-test");
        Assert.Equal("analyze", arguments[0]);
        Assert.Equal(source.Original, arguments[1]);
        Assert.Equal("0", arguments[arguments.ToList().IndexOf("--frames-per-minute") + 1]);
        Assert.Contains("--stt", arguments);
        Assert.Equal("30", arguments[arguments.ToList().IndexOf("--frames") + 1]);
        Assert.Equal("edge", arguments[arguments.ToList().IndexOf("--cookies-from-browser") + 1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fr-orig,auto")]
    public void YouTubeLeavesLanguageSelectionToReplayUnlessOverridden(string? requested)
    {
        Assert.True(VideoSource.TryParse("https://www.youtube.com/watch?v=wGzd_8Dv1ZA", out var source, out _));
        var runner = new ReplayRunner(new ReplayOptions { CaptionLanguages = requested });
        var arguments = runner.AnalyzeArguments(source, "shofli-test");
        if (requested is null)
            Assert.DoesNotContain("--caption-languages", arguments);
        else
            Assert.Equal(requested, arguments[arguments.ToList().IndexOf("--caption-languages") + 1]);
        Assert.DoesNotContain("--stt", arguments);
    }
}

public sealed class ModelResolutionTests
{
    private static readonly ModelInfo[] Models =
    [
        new("gpt-6.3-astra", "GPT-6.3 Astra", ["low", "medium", "high", "xhigh", "max"], "medium", true),
        new("gpt-6.2-astra", "GPT-6.2 Astra", ["low", "medium", "high", "xhigh", "max"], "medium", true),
        new("gemini-4-carbon", "Gemini 4 Carbon", ["low", "medium", "high"], "medium", true),
        new("auto", "Auto", [], null, false)
    ];

    [Theory]
    [InlineData("gpt-6.3-astra")]
    [InlineData("GPT-6.3 Astra")]
    [InlineData("gpt 6.3 astra")]
    public void FindsAstraByIdOrName(string requested)
    {
        var model = CopilotHost.ResolveModel(requested, Models, out var warning);
        Assert.Equal("gpt-6.3-astra", model?.Id);
        Assert.Null(warning);
    }

    [Fact]
    public void FallsBackToTheNewestAstra()
    {
        var model = CopilotHost.ResolveModel("gpt-9-nova", Models.Skip(1).ToList(), out var warning);
        Assert.Equal("gpt-6.2-astra", model?.Id);
        Assert.NotNull(warning);
    }

    [Fact]
    public void LowersAnUnsupportedEffortToTheClosestOne()
    {
        Assert.Equal("xhigh", CopilotHost.ResolveEffort("xhigh", Models[0], out var none));
        Assert.Null(none);
        Assert.Equal("high", CopilotHost.ResolveEffort("xhigh", Models[2], out var warning));
        Assert.NotNull(warning);
        Assert.Null(CopilotHost.ResolveEffort("xhigh", Models[3], out _));
    }
}
