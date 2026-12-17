using System.Threading.Channels;
using Shofli.Rendering;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class BotCheckTests
{
    // The shape Zakira.Replay returns when YouTube answers with its bot check.
    private const string BotCheckRun = """
        {"runId":"r","status":"failed","artifactDirectory":"C:\\runs\\r","failure":{"stage":"probe",
         "message":"yt-dlp could not resolve metadata for 'https://www.youtube.com/shorts/0VAKfyHn2H0'. Original yt-dlp error: Process failed with exit code 1: C:\\Users\\someone\\AppData\\Local\\Zakira.Replay\\portable\\yt-dlp\\yt-dlp.exe ERROR: [youtube] 0VAKfyHn2H0: Sign in to confirm you’re not a bot. This helps protect our community. Use --cookies-from-browser or --cookies for the authentication. See  https://github.com/yt-dlp/yt-dlp/wiki/FAQ#how-do-i-pass-cookies-to-yt-dlp  for how to manually pass cookies.",
         "hint":"YouTube served a bot check. Update Replay's portable yt-dlp (`zakira-replay deps install yt-dlp --force`)."}}
        """;

    private const string MissingRun = """
        {"runId":"r","status":"failed","artifactDirectory":"C:\\runs\\r","failure":{"stage":"media-url",
         "message":"Media download declined. The source has no direct URL.","hint":"Pass --allow-media-download."}}
        """;

    private const string GoodRun = """{"runId":"r","status":"completed","artifactDirectory":"C:\\no-such-run\\r","warnings":[]}""";

    [Fact]
    public void TheBotCheckBecomesOnePlainSentence()
    {
        using var json = System.Text.Json.JsonDocument.Parse(BotCheckRun);
        var run = ReplayArtifacts.ParseRun(json)!;
        var failure = ReplayFailure.From(run.FailureMessage, run.FailureHint, []);
        Assert.True(failure.BotCheck);
        Assert.Equal("YouTube asked me to prove I'm not a bot.", failure.Message);
        Assert.Equal("Sign in to confirm you’re not a bot. This helps protect our community.", failure.Details);
    }

    [Fact]
    public void OtherFailuresKeepZakirasSentenceAndHint()
    {
        var failure = ReplayFailure.From("Media download declined. The source has no direct URL.", "Pass --allow-media-download.", []);
        Assert.False(failure.BotCheck);
        Assert.Equal("Media download declined.", failure.Message);
        Assert.Equal("Pass --allow-media-download.", failure.Details);
    }

    [Theory]
    [InlineData("ERROR: [youtube] x: Sign in to confirm your age. This video may be inappropriate.", "This video is age-restricted.")]
    [InlineData("ERROR: [youtube] x: Private video. Sign in if you've been granted access.", "This video is private.")]
    [InlineData("ERROR: [youtube] x: Video unavailable", "YouTube says this video is unavailable.")]
    [InlineData("ERROR: Unable to download webpage: HTTP Error 429: Too Many Requests", "YouTube is rate limiting me.")]
    public void KnownYouTubeRefusalsAreNamed(string message, string expected)
    {
        var failure = ReplayFailure.From(message, null, []);
        Assert.Equal(expected, failure.Message);
        Assert.False(failure.BotCheck);
    }

    [Fact]
    public void MisdecodedApostrophesAreRepaired() =>
        Assert.Equal("Sign in to confirm you're not a bot.", ReplayFailure.Reason("ERROR: [youtube] x: Sign in to confirm you\uFFFDre not a bot."));

    [Fact]
    public void WithoutAMessageTheErrorTailIsUsed() =>
        Assert.Equal("dnx exploded.", ReplayFailure.From(null, null, ["warming up", "dnx exploded."]).Message);

    [Fact]
    public void TheHomeFolderIsShownAsATilde()
    {
        const string home = @"C:\Users\someone";
        Assert.Equal(@"~\AppData\Local\yt-dlp.exe failed", DisplayText.RedactHome(@"c:\users\SOMEONE\AppData\Local\yt-dlp.exe failed", home));
        Assert.Equal("~/runs/x", DisplayText.RedactHome("C:/Users/someone/runs/x", home));
        Assert.Equal("/home/someone/x", DisplayText.RedactHome("/home/someone/x", @"C:\"));
    }

    [Fact]
    public void ShofliGivesYtDlpTheExtraYouTubeClients()
    {
        var config = File.ReadAllText(Path.Combine(ReplayRunner.WorkingDirectory(), "yt-dlp.conf"));
        Assert.Equal(ReplayRunner.YtDlpConfig, config);
        Assert.Contains("player_client=default,web_embedded,mweb", config);
    }

    [Fact]
    public void TheAdviceNamesABrowserItCanReadWhileOpen()
    {
        var tips = FailedScene.Tips("YouTube asked me to prove I'm not a bot. Sign in to confirm you're not a bot.").ToList();
        Assert.Contains(tips, tip => tip.Contains("--cookies-from-browser firefox", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheBotCheckIsRetriedThenExplained()
    {
        var replay = new FakeReplay(BotCheckRun);
        var events = await WatchAsync(replay);
        Assert.Equal(3, replay.Analyses);
        Assert.Equal(2, events.OfType<NoticeEvent>().Count(notice => notice.Text.Contains("YouTube thinks I'm a bot", StringComparison.Ordinal)));
        var failed = Assert.Single(events.OfType<FailedEvent>());
        Assert.Equal("YouTube asked me to prove I'm not a bot.", failed.Message);
        Assert.DoesNotContain("someone", failed.Hint ?? "");
    }

    [Fact]
    public async Task AWatchRecoversWhenALaterKnockGetsIn()
    {
        var replay = new FakeReplay(BotCheckRun, BotCheckRun, GoodRun);
        var events = await WatchAsync(replay);
        Assert.Equal(3, replay.Analyses);
        Assert.Empty(events.OfType<FailedEvent>());
        var completed = Assert.Single(events.OfType<CompletedEvent>());
        Assert.Equal("Coffee, explained.", completed.Result.TlDr);
    }

    [Fact]
    public async Task OtherFailuresAreNotRetried()
    {
        var replay = new FakeReplay(MissingRun);
        var events = await WatchAsync(replay);
        Assert.Equal(1, replay.Analyses);
        Assert.Equal("Media download declined.", Assert.Single(events.OfType<FailedEvent>()).Message);
    }

    [Theory]
    [InlineData("CAPTIONS_RATE_LIMITED", "The source rate-limited caption downloads (HTTP 429).", "HTTP 429", "HTTP 429")]
    [InlineData("CAPTIONS_DOWNLOAD_FAILED", "The source refused the request (HTTP 403).", "failed", "HTTP 403")]
    [InlineData("TRANSCRIPT_NOT_FOUND_NO_STT", "No captions/subtitles were extracted.", "none", "No usable transcript")]
    public async Task MissingCaptionsProduceOneNoticeAndAFramesBasedVerdict(string code, string message, string label, string reason)
    {
        var replay = new FakeReplay($$"""
            {"runId":"r","status":"completed","artifactDirectory":"C:\\no-such-run\\r",
             "warnings":[{"code":"{{code}}","message":"{{message}} Use --stt to request audio transcription fallback.","severity":"warning"}]}
            """);
        var events = await WatchAsync(replay);
        Assert.Equal(1, replay.Analyses);
        var notice = Assert.Single(events.OfType<NoticeEvent>());
        Assert.Contains(reason, notice.Text);
        Assert.Contains("--stt", notice.Text);
        var captions = events.OfType<StageEvent>().Last(e => e.Stage == StageId.Captions);
        Assert.Equal(StageStatus.Warning, captions.Status);
        Assert.Equal(label, captions.Detail);
        var completed = Assert.Single(events.OfType<CompletedEvent>());
        Assert.StartsWith(code + ": ", Assert.Single(completed.Result.Warnings));
    }

    private static async Task<List<WatchEvent>> WatchAsync(FakeReplay replay)
    {
        Assert.True(VideoSource.TryParse("https://example.com/talk", out var source, out _));
        using var web = new WebMetadata("test");
        var pipeline = new WatchPipeline(new WatchRequest(source, null)
        {
            Replay = new ReplayOptions { Settings = new WatchSettings { SaveHistory = false } }
        }, replay, new FakeAnalyst(), web) { RetryPause = TimeSpan.Zero };
        var channel = Channel.CreateUnbounded<WatchEvent>();
        var directory = Directory.CreateTempSubdirectory("watch-test-");
        try
        {
            replay.Directory = directory.FullName;
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "evidence.json"),
                """{"ocr":[{"timestampSeconds":5,"text":"Coffee"}]}""", TestContext.Current.CancellationToken);
            await pipeline.RunAsync(channel.Writer, TestContext.Current.CancellationToken);
        }
        finally { directory.Delete(true); }
        var events = new List<WatchEvent>();
        await foreach (var watchEvent in channel.Reader.ReadAllAsync(TestContext.Current.CancellationToken))
            events.Add(watchEvent);
        return events;
    }

    // Answers `analyze` with the given replies in order (repeating the last), and `frames` with none.
    private sealed class FakeReplay(params string[] analyses) : ReplayRunner(new ReplayOptions())
    {
        public int Analyses { get; private set; }
        public string Directory { get; set; } = "";

        public override Task<ReplayCommandResult> RunAsync(IReadOnlyList<string> arguments, Action<string>? onLog,
            CancellationToken cancellationToken)
        {
            if (arguments[0] != "analyze")
                return Task.FromResult(new ReplayCommandResult(0, """{"frames":[]}""", []));
            var reply = analyses[Math.Min(Analyses, analyses.Length - 1)].Replace(@"C:\\no-such-run\\r", Directory.Replace('\\', '/'));
            Analyses++;
            return Task.FromResult(new ReplayCommandResult(reply.Contains("\"failed\"", StringComparison.Ordinal) ? 1 : 0, reply, []));
        }
    }

    private sealed class FakeAnalyst : IAnalyst
    {
        private readonly Queue<string> replies = new(
        [
            """{"moments":[{"timestamp":"0:05","title":"The pour","why":"It's the point."}]}""",
            """{"verdict":"Worth it.","rating":8,"tldr":"Coffee, explained.","summary":"- It pours (0:05)","takeaways":["Pour slowly."],"answer":null,"confidence":null,"moments":[{"timestamp":"0:05","title":"The pour","caption":"Coffee."}]}"""
        ]);

        public string Model => "fake-model";
        public string ReasoningEffort => "low";
        public Task<IReadOnlyList<string>> StartAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string> AskAsync(string prompt, IReadOnlyList<string> images, Action<AnalystActivity> activity,
            CancellationToken cancellationToken) => Task.FromResult(replies.Dequeue());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
