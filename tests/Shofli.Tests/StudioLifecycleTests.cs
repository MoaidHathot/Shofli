using System.Text;
using System.Threading.Channels;
using Shofli.Imaging;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

// Drive the same turn, presentation and input boundaries as the live owner. The
// analyst is intentionally allowed to return after cancellation to test ownership.
public sealed class StudioLifecycleTests : IAsyncDisposable
{
    private const string Request = """{"answer":"Unknown","review":{"video":1,"kind":"frames","reason":"Read gauge","times":["1:30","1:30","5:01"]}}""";
    private const string Answer = """{"answer":"Got it","confidence":"high","review":null}""";
    private const string Mixed = "café 180°C 界 e\u0301 שלום مرحبا 12:34";
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("shofli-turns-");
    private readonly SemaphoreSlim posted = new(0);
    private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    private readonly Service service;
    private readonly ShofliUi ui;
    private readonly AnsiWriter writer = new();
    private double elapsed;

    public StudioLifecycleTests()
    {
        var settings = new WatchSettings { From = 60, To = 120, SaveHistory = false, Revisit = Revisit.Ask };
        var config = new AppOptions { NoMotion = true, Settings = settings };
        var watch = DemoData.Result(Mixed, TimeSpan.Zero) with
        {
            Settings = settings, RunId = "test", RunDirectory = folder.FullName,
            Video = DemoData.Video with { Title = Mixed },
            Evidence = new Evidence([new(80, 95, "the gauge is visible"), new(99, 100, Mixed)], [], [], [], 300)
        };
        service = new Service(watch);
        ui = new ShofliUi(new UiOptions("test") { Parameters = config, Display = config.Display, Url = watch.Source.Original,
            Question = "initial", AutoStart = false }, service);
        ui.Start(stop.Token, () => posted.Release());
    }

    private Canvas Show(int width = 132, bool present = true)
    {
        var c = ui.Render(width, 42, null, false);
        if (present) { writer.Render(c); ui.Presented(c); }
        return c;
    }

    private void Key(ConsoleKey key) => ui.Handle(new KeyInput(key));

    private async Task Update()
    {
        Assert.True(await posted.WaitAsync(TimeSpan.FromSeconds(10), stop.Token));
        ui.BeginTurn(elapsed += .01);
        ui.EndTurn();
    }

    private async Task OpenAsk()
    {
        Key(ConsoleKey.Enter);
        ui.BeginTurn(.29);
        ui.EndTurn();
        Assert.Equal(0, service.Watches);
        ui.BeginTurn(elapsed = .31);
        Assert.True(ui.EndTurn());
        await service.Delivered.Task.WaitAsync(TimeSpan.FromSeconds(10), stop.Token);
        Assert.True(ui.EndTurn());
        Assert.Equal(1, service.Watches);
        Assert.NotNull(ui.Result);
        Key(ConsoleKey.A);
        Assert.Contains("FOLLOW-UP", Show().ToPlainText());
    }

    private async Task<Analyst> Submit(string? draft = null)
    {
        if (draft != null) ui.Handle(new PasteInput(draft));
        Key(ConsoleKey.Enter);
        return await service.Started.Reader.ReadAsync(stop.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), stop.Token);
    }

    [Fact]
    public async Task AsciiToggleRetainsMixedResultTranscriptSearchAndLogicalClipboard()
    {
        await OpenAsk();
        Key(ConsoleKey.Escape);
        foreach (var ascii in new[] { true, false })
        {
            Key(ConsoleKey.F5);
            Key(ConsoleKey.Tab); Key(ConsoleKey.Tab); Key(ConsoleKey.Tab);
            Key(ConsoleKey.DownArrow); Key(ConsoleKey.DownArrow); Key(ConsoleKey.RightArrow);
            Key(ConsoleKey.F5);
            var verdict = ui.Render(132, 42, ImageProtocol.Sixel, false, new(9, 21));
            Assert.Equal(ascii, verdict.Ascii);
            Assert.Equal(ascii, verdict.Images.Count == 0);
            Assert.Contains(Bidi.ForTerminal(Mixed), verdict.ToPlainText());
            Key(ConsoleKey.V);
            ui.Handle(new PasteInput("שלום مرحبا"));
            var transcript = Show().ToPlainText();
            Assert.Contains("1 cues", transcript);
            Assert.Contains(Bidi.ForTerminal(Mixed), transcript);
            Assert.DoesNotContain("the gauge is visible", transcript);
            Key(ConsoleKey.Escape);
            Key(ConsoleKey.A);
            ui.Handle(new PasteInput(Mixed));
            Assert.Contains(Bidi.ForTerminal(Mixed), Show().ToPlainText());
            Key(ConsoleKey.Escape);
        }
        var packet = Desktop.Osc52(ReportWriter.Markdown(ui.Result!));
        var clipboard = Encoding.UTF8.GetString(Convert.FromBase64String(packet["\x1b]52;c;".Length..^1]));
        Assert.Contains(Mixed, clipboard, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelFailureAndLateReplyPreserveTheOwningDraft()
    {
        await OpenAsk();
        const string draft = "  gauge at 1:30  ";
        var old = await Submit(draft);
        var waiting = Show().ToPlainText();
        Assert.Equal(1, waiting.Split("gauge at 1:30").Length - 1);
        Key(ConsoleKey.Escape);
        Assert.True(old.Token.IsCancellationRequested);
        Assert.Contains(draft, Show().ToPlainText());
        var retry = await Submit();
        old.Reply.SetResult(Request);
        await Update();
        Assert.DoesNotContain("ONE MORE LOOK?", Show().ToPlainText());
        retry.Reply.SetException(new IOException("analyst unavailable"));
        await Update();
        var failed = Show().ToPlainText();
        Assert.Contains(draft, failed);
        Assert.Contains("analyst unavailable", failed);
        var final = await Submit();
        final.Reply.SetResult(Answer);
        await Update();
        Assert.Equal("gauge at 1:30", Assert.Single(ui.Result!.Conversation).Question);
        Assert.Equal(3, service.Questions);
        Assert.Equal(0, service.Captures);
        Assert.Contains("What did I miss?", Show().ToPlainText());
    }

    [Theory]
    [InlineData("Y", true)]
    [InlineData("click", true)]
    [InlineData("N", false)]
    [InlineData("Escape", false)]
    [InlineData("Enter", false)]
    [InlineData("deny-click", false)]
    public async Task OnlyExplicitPresentedChoicesGrantOneBoundedVisit(string choice, bool allow)
    {
        await OpenAsk();
        var model = await Submit("Read the gauge");
        model.Reply.SetResult(Request);
        await Update();
        // The proposal exists, but the UI has not written it to the terminal yet.
        Key(ConsoleKey.Y);
        var proposal = Show(present: false);
        Assert.Contains("ONE MORE LOOK?", proposal.ToPlainText());
        var initial = Assert.Single(proposal.Hotspots, h => h.Id == "yes").Area;
        var click = new MouseInput(MouseKind.Press, 0, initial.X, initial.Y);
        ui.Handle(click);
        Assert.Contains("ONE MORE LOOK?", Show().ToPlainText());
        ui.InvalidateTargets();
        ui.Handle(click);
        Key(ConsoleKey.Y);
        var resized = Show(96);
        Assert.Contains("ONE MORE LOOK?", resized.ToPlainText());
        var yes = Assert.Single(resized.Hotspots, h => h.Id == "yes").Area;
        var no = Assert.Single(resized.Hotspots, h => h.Id == "no").Area;
        click = new(MouseKind.Press, 0, yes.X, yes.Y);
        ui.Handle(new PasteInput("Y"));
        ui.Handle(new KeyInput(ConsoleKey.Y) { Kind = KeyEventKind.Repeat });
        ui.Handle(new KeyInput(ConsoleKey.Y) { Kind = KeyEventKind.Release });
        ui.Handle(new KeyInput(ConsoleKey.Y, Modifiers: ConsoleModifiers.Control));
        ui.Handle(new KeyInput(ConsoleKey.Y) { Flags = KeyFlags.Super });
        ui.Handle(click with { Kind = MouseKind.Release });
        ui.Handle(click with { Modifiers = ConsoleModifiers.Control });
        ui.Handle(click with { Button = 1 });
        Key(ConsoleKey.Tab); Key(ConsoleKey.RightArrow); Key(ConsoleKey.Spacebar);
        Assert.Contains("ONE MORE LOOK?", Show(96).ToPlainText());
        if (choice == "click") ui.Handle(click);
        else if (choice == "deny-click") ui.Handle(new MouseInput(MouseKind.Press, 0, no.X, no.Y));
        else Key(Enum.Parse<ConsoleKey>(choice));
        ui.Handle(click);
        Key(ConsoleKey.Y);
        // A visit posts progress before completion. Consume both notifications.
        if (allow) await Update();
        await Update();
        var turn = Assert.Single(ui.Result!.Conversation);
        Assert.Equal(allow ? 1 : 0, service.Captures);
        Assert.Equal(allow ? 1 : 0, turn.Captures.Count);
        if (allow) Assert.Equal(90, Assert.Single(turn.Captures).Seconds);
        Assert.Equal(1, service.Questions);
        Assert.DoesNotContain("ONE MORE LOOK?", Show().ToPlainText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuitOrCancellationReleasesTheDecisionWithoutAVisit(bool external)
    {
        await OpenAsk();
        var model = await Submit("Read the gauge");
        model.Reply.SetResult(Request);
        await Update();
        Assert.Contains("ONE MORE LOOK?", Show().ToPlainText());
        if (external) await stop.CancelAsync();
        else ui.Handle(new KeyInput(ConsoleKey.C, Modifiers: ConsoleModifiers.Control));
        Key(ConsoleKey.Y);
        await model.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(model.Token.IsCancellationRequested);
        Assert.Equal(0, service.Captures);
        Assert.Empty(ui.Result!.Conversation);
    }

    public async ValueTask DisposeAsync()
    {
        service.Finish();
        await ui.DisposeAsync();
        stop.Dispose();
        posted.Dispose();
        folder.Delete(true);
    }

    private sealed class Service(WatchResult result) : IWatchService, IWatchPipeline
    {
        public bool IsDemo => false;
        public int Watches, Captures, Questions;
        public TaskCompletionSource Delivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<Analyst> Started { get; } = Channel.CreateUnbounded<Analyst>();
        private readonly List<Analyst> analysts = [];
        public Task<IReadOnlyList<ModelInfo>> ModelsAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public IWatchPipeline Create(WatchRequest request, string model, string effort) { Watches++; return this; }
        public Task RunAsync(ChannelWriter<WatchEvent> events, CancellationToken token)
        {
            events.TryWrite(new CompletedEvent(result));
            events.TryComplete();
            Delivered.TrySetResult();
            return Task.CompletedTask;
        }
        public IAnalyst Analyst(string model, string effort)
        {
            var analyst = new Analyst(this);
            lock (analysts) analysts.Add(analyst);
            return analyst;
        }
        public ReplayRunner Replay(ReplayOptions options) => new RecordingRunner(options, this, result.RunDirectory!);
        public void Finish()
        {
            lock (analysts) foreach (var analyst in analysts) analyst.Reply.TrySetCanceled();
        }
    }

    private sealed class Analyst(Service service) : IAnalyst
    {
        public string Model => "fixture";
        public string ReasoningEffort => "low";
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource<string> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<string>> StartAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string> AskAsync(string prompt, IReadOnlyList<string> images, Action<AnalystActivity> activity, CancellationToken token)
        {
            if (prompt.StartsWith("Recheck video", StringComparison.Ordinal)) return Task.FromResult(Answer);
            Token = token;
            Interlocked.Increment(ref service.Questions);
            service.Started.Writer.TryWrite(this);
            return Reply.Task;
        }
        public ValueTask DisposeAsync() { Disposed.TrySetResult(); return ValueTask.CompletedTask; }
    }

    private sealed class RecordingRunner(ReplayOptions options, Service service, string directory) : ReplayRunner(options)
    {
        public override Task<ReplayCommandResult> RunAsync(IReadOnlyList<string> args, Action<string>? log, CancellationToken token)
        {
            Interlocked.Increment(ref service.Captures);
            Assert.Equal("90", args[args.ToList().IndexOf("--at") + 1]);
            ImageComposer.SaveJpeg(DemoData.Paint(1, 90), Path.Combine(directory, "still.jpg"));
            return Task.FromResult(new ReplayCommandResult(0, """{"frames":[{"id":"f","path":"still.jpg","timestampSeconds":90}]}""", []));
        }
    }
}
