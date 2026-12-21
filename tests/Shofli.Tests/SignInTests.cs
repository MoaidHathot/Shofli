using System.Threading.Channels;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class SignInTests
{
    private static ShofliUi Start(Service service)
    {
        var options = new AppOptions { NoMotion = true };
        var ui = new ShofliUi(new UiOptions("test")
        {
            Url = DemoData.Source.Original, Question = "What happened?", AutoStart = true,
            Parameters = options, Display = options.Display
        }, service);
        ui.Start(TestContext.Current.CancellationToken, () => service.Posts.Release());
        ui.EndTurn();
        return ui;
    }

    [Fact]
    public async Task SignedOutWatchWaitsForAnExplicitSignInThenResumesOnce()
    {
        var service = new Service();
        await using var ui = Start(service);
        var prompt = ui.Render(80, 24, null, false);
        Assert.Contains("Y Sign in", prompt.ToPlainText());
        ui.Handle(new PasteInput("Y"));
        ui.Handle(new KeyInput(ConsoleKey.Y) { Kind = KeyEventKind.Release });
        Assert.Equal(0, service.Logins);
        Assert.Equal(0, service.Watches);
        var button = prompt.Hotspots.Single(h => h.Id == "sign-in").Area;
        ui.Handle(new MouseInput(MouseKind.Press, 0, button.X, button.Y));
        await service.Update(ui);
        var code = ui.Render(32, 16, null, false);
        Assert.Contains("github.com/login/device", code.ToPlainText());
        Assert.Contains(code.Cells, c => c.Link == CopilotHost.DevicePage);
        Assert.Contains("FAKE-CODE", code.ToPlainText());
        Assert.Equal(0, service.Watches);
        ui.Handle(new KeyInput(ConsoleKey.Y));
        service.Grant.SetResult();
        await service.Update(ui);
        Assert.Equal(1, service.Logins);
        Assert.Equal(1, service.Watches);
        Assert.Equal("What happened?", service.Question);
        Assert.Equal(1, service.ModelLists);
        Assert.DoesNotContain("FAKE-CODE", ui.Render(80, 24, null, false).ToPlainText());
    }

    [Fact]
    public async Task CancellingSignInRestoresTheFollowUpWithoutStartingWork()
    {
        var service = new Service();
        await using var ui = Start(service);
        ui.Handle(new KeyInput(ConsoleKey.Escape));
        ui.Snapshot(Screen.Results, 132, 42, 9, ColorMode.TrueColor, false);
        ui.Handle(new KeyInput(ConsoleKey.A));
        ui.Handle(new PasteInput("My draft at 1:30"));
        ui.Handle(new KeyInput(ConsoleKey.Enter));
        ui.EndTurn();
        Assert.Contains("GITHUB COPILOT", ui.Render(132, 42, null, false).ToPlainText());
        ui.Handle(new KeyInput(ConsoleKey.Y));
        await service.Update(ui);
        ui.Handle(new KeyInput(ConsoleKey.Escape));
        Assert.True(service.Token.IsCancellationRequested);
        var text = ui.Render(132, 42, null, false).ToPlainText();
        Assert.Contains("ASK SHOFLI", text);
        Assert.Contains("My draft at 1:30", text);
        Assert.DoesNotContain("FAKE-CODE", text);
        Assert.Equal(0, service.Watches);
    }

    [Fact]
    public async Task RuntimeFailureIsNotALogoutAndRecheckCanContinue()
    {
        var service = new Service { Available = null };
        await using var ui = Start(service);
        var text = ui.Render(80, 24, null, false).ToPlainText();
        Assert.Contains("--doctor", text);
        Assert.DoesNotContain("Y Sign in", text);
        ui.Handle(new KeyInput(ConsoleKey.Y));
        service.Available = true;
        ui.Handle(new KeyInput(ConsoleKey.R));
        ui.EndTurn();
        Assert.Equal(0, service.Logins);
        Assert.Equal(1, service.Watches);
    }

    [Fact]
    public async Task ExistingSignInStartsImmediately()
    {
        var service = new Service { Available = true };
        await using var ui = Start(service);
        Assert.Equal(1, service.Watches);
        Assert.Equal(0, service.Logins);
        Assert.Equal(1, service.ModelLists);
        Assert.Equal(1, service.Checks);
    }

    private sealed class Service : IWatchService, ICopilotAccount, IWatchPipeline
    {
        public bool IsDemo => false;
        public ICopilotAccount Account => this;
        public bool? Available = false;
        public int Watches, Logins, ModelLists, Checks;
        public string? Question;
        public CancellationToken Token;
        public SemaphoreSlim Posts { get; } = new(0);
        public TaskCompletionSource Grant { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task Update(ShofliUi ui)
        {
            Assert.True(await Posts.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            ui.BeginTurn(1);
            ui.EndTurn();
        }

        public Task<bool> IsSignedInAsync(CancellationToken token)
        {
            Checks++;
            return Task.FromResult(Available ?? throw new IOException("Runtime unavailable"));
        }

        public async Task SignInAsync(Action<string> showCode, CancellationToken token)
        {
            Logins++;
            Token = token;
            showCode("FAKE-CODE");
            await Grant.Task.WaitAsync(token);
            Available = true;
        }

        public Task<IReadOnlyList<ModelInfo>> ModelsAsync(CancellationToken cancellationToken)
        {
            ModelLists++;
            return Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        }

        public IWatchPipeline Create(WatchRequest request, string model, string effort)
        {
            Watches++;
            Question = request.Question;
            return this;
        }

        public Task RunAsync(ChannelWriter<WatchEvent> events, CancellationToken cancellationToken)
        {
            events.TryComplete();
            return Task.CompletedTask;
        }
    }
}
