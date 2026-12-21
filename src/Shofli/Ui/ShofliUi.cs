using System.Diagnostics;
using System.Threading.Channels;
using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal interface IWatchService
{
    bool IsDemo { get; }
    ICopilotAccount? Account => null;
    IAnalyst Analyst(string model, string effort) => throw new InvalidOperationException("The demo uses scripted answers.");
    ReplayRunner Replay(ReplayOptions options) => new(options);
    IWatchPipeline Create(WatchRequest request, string model, string effort);
    Task<IReadOnlyList<ModelInfo>> ModelsAsync(CancellationToken cancellationToken);
}

internal sealed record UiOptions(string Version)
{
    public string? Url { get; init; }
    public string? Question { get; init; }
    public string Model { get; init; } = "gpt-6.3-astra";
    public string Effort { get; init; } = "xhigh";
    public int Theme { get; init; }
    public bool AutoStart { get; init; }
    public DisplayOptions Display { get; init; } = new();
    public AppOptions Parameters { get; init; } = new();
}

internal sealed partial class ShofliUi : IAsyncDisposable
{
    private readonly UiOptions options;
    private readonly IWatchService service;
    private readonly UiState state = new();
    private readonly Dictionary<Screen, Avatar> avatars = new()
    {
        [Screen.Intake] = new(), [Screen.Watching] = new(), [Screen.Results] = new(), [Screen.Failed] = new()
    };
    private readonly Confetti confetti = new();
    private readonly ModalBackdrop backdrop = new();
    private double? backdropTime;
    private readonly SceneContext context;
    private Channel<WatchEvent>? channel;
    private UiOperation? watchOperation;
    private readonly List<Task> pending = [];
    private Transition? transition;
    private Canvas? lastCanvas;
    private Canvas? screenBuffer, transitionFrom, transitionTo;
    private Task<IReadOnlyList<ModelInfo>>? models;
    private string? pendingOutput;
    private double startAt = -1;
    private bool ascii;
    private char Separator => ascii ? '.' : '·';
    private CancellationTokenSource? scope;
    private CancellationToken lifetime;

    // The owner retires operations synchronously. Their producers can finish
    // asynchronously, but cannot publish into a new watch or question.
    private sealed class UiOperation(CancellationToken lifetime, string? draft = null)
    {
        public CancellationTokenSource Source { get; } = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        public string? Draft { get; } = draft;
        public Task Completion { get; set; } = Task.CompletedTask;

        public async Task StopAsync()
        {
            try
            {
                await Source.CancelAsync();
                await Completion;
            }
            catch (OperationCanceledException) when (Source.IsCancellationRequested) { }
            finally { Source.Dispose(); }
        }
    }

    private sealed record Transition(Screen From, Screen To, double Start, double Duration, bool Curtains)
    {
        public bool Burst { get; set; }
    }

    public ShofliUi(UiOptions options, IWatchService service)
    {
        this.options = options;
        this.service = service;
        state.ThemeIndex = options.Theme;
        state.Options = options.Parameters;
        ascii = options.Display.Ascii;
        state.Paused = options.Display.NoMotion;
        state.Model = options.Model;
        state.Effort = options.Effort;
        state.Url.Set(options.Url);
        state.Question.Set(options.Question);
        context = new SceneContext
        {
            State = state, Avatar = avatars[Screen.Intake], Confetti = confetti, Version = options.Version,
            Mouse = !options.Display.NoMouse
        };
    }

    public WatchResult? Result => state.Watch?.Result;
    public Theme SelectedTheme => Palettes.All[state.ThemeIndex];

    public async Task<int> RunAsync(Terminal terminal, CancellationToken cancellationToken)
    {
        using var wait = new FrameWait();
        try { return await RunLoopAsync(terminal, wait, cancellationToken); }
        finally { await DisposeAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        lock (updates) wake = null;
        CancelWork();
        StopWatching();
        if (scope is not null) pending.Add(scope.CancelAsync());
        if (models is not null) pending.Add(models);
        if (checkingAccount is not null) pending.Add(checkingAccount);
        if (loading is not null) pending.Add(loading);
        try
        {
            if (pending.Count != 0) await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException) { }
        catch (OperationCanceledException) { }
        finally { scope?.Dispose(); scope = null; }
    }

    internal void Start(CancellationToken cancellationToken, Action? notify = null)
    {
        wake = notify;
        scope = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lifetime = scope.Token;
        state.Time = 2;
        if (service.Account is null) models = LoadModelsAsync(lifetime);
        else if (state.Options.Job is not (Job.History or Job.Search or Job.Resume))
            checkingAccount = CheckAccountAsync(service.Account);
        startupQuestion = state.Options.FollowUp;
        if (state.Options.Job is Job.History or Job.Search or Job.Resume)
        {
            var action = state.Options.Job;
            var query = state.Options.Other;
            state.Options = state.Options with { Job = Job.Watch, Other = null };
            state.Url.Set(null);
            state.Go(Screen.Intake);
            if (action == Job.Resume)
            {
                panel = Panel.History;
                startupQuestion ??= options.Question;
                Resume(options.Url!, export: startupQuestion is null ? state.Options.Output : null);
            }
            else Open(Panel.History, query);
        }
        else if (options.AutoStart && VideoSource.TryParse(options.Url, out var source, out _))
            StartWatching(source, NullIfEmpty(options.Question), animate: false);
        else
            state.Go(Screen.Intake);
    }

    // The owner always applies queued work before input, then drains the watch
    // events and UI deadlines. Elapsed time advances even if animation is off.
    internal bool BeginTurn(double elapsed)
    {
        state.Time = 2 + elapsed;
        bool dirty = false;
        while (updates.TryDequeue(out var update)) { update(); dirty = true; }
        pending.RemoveAll(static t => t.IsCompleted);
        if (loading is { IsCompleted: true } loaded)
        {
            still = loaded.IsCompletedSuccessfully ? loaded.Result : null;
            loading = null;
            dirty = true;
        }
        return dirty;
    }

    internal bool EndTurn()
    {
        if (state.Quit || lifetime.IsCancellationRequested) return false;
        bool dirty = state.ExpireMessages();
        dirty |= FinishAccountCheck();
        while (channel is not null && channel.Reader.TryRead(out var watchEvent))
        {
            OnWatchEvent(watchEvent);
            dirty = true;
        }
        if (startAt > 0 && state.Time >= startAt)
        {
            startAt = -1;
            if (VideoSource.TryParse(state.Url.Text, out var chosen, out _))
                StartWatching(chosen, NullIfEmpty(state.Question.Text), animate: true);
            dirty = true;
        }
        if (models is { IsCompleted: true } loadedModels)
        {
            models = null;
            if (loadedModels.IsCompletedSuccessfully && loadedModels.Result.Count > 0)
            {
                state.Models = [.. loadedModels.Result.Select(m => new ModelChoice(m.Id, m.Name, m.Efforts))];
                dirty = true;
            }
        }
        return dirty;
    }

    internal void InvalidateTargets()
    {
        lastCanvas = null;
        presentedPermission = null;
        state.HoverId = null;
    }

    internal void Presented(Canvas canvas)
    {
        presentedPermission = panel == Panel.Revisit && permission != null && ReferenceEquals(lastCanvas, canvas) &&
            canvas.Hotspots.Exists(h => h.Id == "yes" && !h.Area.IsEmpty)
            ? permission : null;
    }

    private async Task<int> RunLoopAsync(Terminal terminal, FrameWait wait, CancellationToken cancellationToken)
    {
        ascii = terminal.Capabilities.Ascii;
        state.Paused = terminal.Capabilities.ReducedMotion;
        var clock = Stopwatch.StartNew();
        var display = options.Display;
        var pacer = new FramePacer(display.Fps);
        var dirty = true;
        Start(cancellationToken, wait.Wake);
        var applied = state.Options;

        while (!state.Quit && !cancellationToken.IsCancellationRequested)
        {
            var now = clock.Elapsed.TotalSeconds;
            dirty |= BeginTurn(now);
            var previousSize = terminal.Size;
            dirty |= terminal.Poll(now);
            if (previousSize != terminal.Size) InvalidateTargets();
            while (!state.Quit && !cancellationToken.IsCancellationRequested && terminal.Input.TryRead(out var received))
            {
                Handle(received);
                dirty = true;
            }
            if (state.Quit || cancellationToken.IsCancellationRequested) break;
            dirty |= EndTurn();
            if (!ReferenceEquals(applied, state.Options))
            {
                applied = state.Options;
                var next = applied.Display;
                if (display != next)
                {
                    if (display.Fps != next.Fps) pacer = new FramePacer(next.Fps);
                    display = next;
                    dirty |= terminal.Reconfigure(display, now);
                    ascii = terminal.Capabilities.Ascii;
                    context.Mouse = !display.NoMouse;
                }
            }
            var size = terminal.Size;
            var animating = state.MotionActive || !state.Paused && (transition is not null || confetti.Active(state.Time) || Busy);
            if (dirty || (animating && pacer.IsDue(now)))
            {
                var canvas = Render(size.Width, size.Height, terminal.ActiveImageProtocol, snapshot: false, terminal.Writer.ImagePixels);
                terminal.Present(canvas);
                Presented(canvas);
                if (pendingOutput is not null)
                {
                    Console.Write(pendingOutput);
                    pendingOutput = null;
                }
                dirty = false;
                pacer.Presented(clock.Elapsed.TotalSeconds);
            }
            await wait.WaitAsync(pacer, clock.Elapsed.TotalSeconds, animating, cancellationToken);
        }
        return cancellationToken.IsCancellationRequested ? 130 : 0;
    }

    // One frame of a scene with demo data, for previews, docs and tests.
    public string Snapshot(Screen screen, int width, int height, double time, ColorMode colors, bool asciiArt)
    {
        ascii = asciiArt;
        state.Time = time;
        var question = "Why does popcorn pop instead of just burning?";
        state.Url.Set(screen == Screen.Intake ? "https://youtu.be/Sh0fl1Demo0" : DemoData.Source.Original);
        state.Question.Set(question);
        state.Focus = 0;
        if (screen != Screen.Intake)
        {
            var watch = new WatchView { Source = DemoData.Source, Question = question, StartedAt = time - 74 };
            watch.Apply(new VideoInfoEvent(DemoData.Video), time - 70);
            watch.Apply(new ThumbnailEvent(DemoData.Thumbnail()), time - 70);
            foreach (var (seconds, image) in DemoData.BaselineFrames())
                watch.Apply(new FrameEvent(seconds, "", image, false), time - 40);
            var done = screen == Screen.Watching ? StageId.Snap : StageId.Verdict;
            foreach (var stage in watch.Stages.Where(s => s.Id <= done))
            {
                watch.Apply(new StageEvent(stage.Id, StageStatus.Active), time - 74 + (int)stage.Id * 6);
                if (stage.Id < done || screen == Screen.Results)
                    watch.Apply(new StageEvent(stage.Id, stage.Id is StageId.Audio or StageId.Transcribe ? StageStatus.Skipped : StageStatus.Done),
                        time - 70 + (int)stage.Id * 6);
            }
            foreach (var line in new[] { "Resolving metadata with yt-dlp...", "Looking for existing subtitles/captions...", "Extracting 12 frame(s) with ffmpeg..." })
                watch.Apply(new LogEvent(line), time - 30);
            watch.Apply(new AgentEvent("The thermal camera shot at 5:11 is the clearest visual proof", true), time - 8);
            watch.Apply(new AgentEvent("gpt-6.3-astra: 18,204 tokens in, 412 out (1,880 reasoning)"), time - 4);
            foreach (var moment in DemoData.KeyMoments.Take(3))
                watch.Apply(new FrameEvent(moment.Seconds, "", DemoData.Paint(moment.Scene, moment.Seconds), true), time - 2);
            if (screen == Screen.Results)
                watch.Apply(new CompletedEvent(DemoData.Result(question, TimeSpan.FromSeconds(74))), time - 10);
            if (screen == Screen.Failed)
                watch.Apply(new FailedEvent("YouTube asked me to prove I'm not a bot.",
                    "Sign in to confirm you're not a bot. This helps protect our community."), time - 1);
            state.Watch = watch;
        }
        state.Go(screen);
        SnapshotStudio(options.Parameters.Snapshot);
        var canvas = Render(width, height, protocol: null, snapshot: true);
        return new AnsiWriter(colors).Snapshot(canvas);
    }

    private async Task<IReadOnlyList<ModelInfo>> LoadModelsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await service.ModelsAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    internal Canvas Render(int width, int height, ImageProtocol? protocol, bool snapshot, CellPixels? imagePixels = null)
    {
        if (ascii) protocol = null;
        context.ImagePixels = imagePixels ?? new CellPixels(10, 20);
        context.SidebarLimit = Avatar.SidebarLimit(protocol, context.ImagePixels);
        var behindPanel = panel != Panel.Closed || state.Help;
        if (!behindPanel)
        {
            backdrop.Clear();
            backdropTime = null;
        }
        var theme = state.Palette(snapshot || behindPanel);
        context.Theme = theme;
        context.Time = behindPanel && state.Screen != Screen.Watching ? (backdropTime ??= state.Time) : state.Time;
        context.Snapshot = snapshot || state.Paused || behindPanel;
        Canvas Acquire(ref Canvas? buffer)
        {
            if (buffer?.Width != width || buffer.Height != height)
                buffer = new Canvas(width, height) { TextTransform = Bidi.ForTerminal, AsciiDecorationsOnly = true };
            buffer.Ascii = ascii;
            buffer.NativeImages = false;
            return buffer;
        }
        var canvas = Acquire(ref screenBuffer);
        if (width < 32 || height < 16)
        {
            // Minimized or mid-resize: keep the session alive and discard stale hit targets.
            canvas.Clear(theme.Background);
            Widgets.Center(canvas, canvas.Bounds, canvas.Height / 2, "Resize to 32 x 16", theme.Primary);
            lastCanvas = canvas;
            return canvas;
        }
        if (state.Paused) transition = null;
        if (transition is { } t)
        {
            var progress = (state.Time - t.Start) / t.Duration;
            if (t.Curtains && !t.Burst && progress >= 0.55)
            {
                confetti.Burst(state.Time, width, height, 170);
                t.Burst = true;
            }
            if (progress < 1)
            {
                context.Protocol = null;
                canvas.Clear(theme.Background);
                var from = Acquire(ref transitionFrom);
                var to = Acquire(ref transitionTo);
                RenderScreen(from, t.From);
                RenderScreen(to, t.To);
                if (t.Curtains)
                    Transitions.Curtains(canvas, from, to, progress, theme, state.Time);
                else
                    Transitions.Wipe(canvas, from, to, progress, theme);
                lastCanvas = to;
                return canvas;
            }
            transition = null;
        }
        context.Protocol = protocol;
        RenderScreen(canvas, state.Screen);
        if (state.Screen != Screen.Intake && !behindPanel && state.Notice is { } notice)
            Toast(canvas, theme, notice);
        lastCanvas = canvas;
        if (state.Help)
            Help(canvas, theme);
        if (panel != Panel.Closed) StudioRender(canvas, theme, protocol);
        return canvas;
    }

    private void RenderScreen(Canvas canvas, Screen screen)
    {
        context.Avatar = avatars[screen];
        switch (screen)
        {
            case Screen.Watching when state.Watch is not null: WatchScene.Render(canvas, context); break;
            case Screen.Results when state.Watch?.Result is not null: ResultScene.Render(canvas, context); break;
            case Screen.Failed when state.Watch is not null: FailedScene.Render(canvas, context); break;
            default: IntakeScene.Render(canvas, context); break;
        }
    }

    private void Toast(Canvas c, Theme theme, string text)
    {
        var width = Math.Min(c.Width - 4, DisplayText.Width(text) + 4);
        var area = new Rect(c.Width - width - 2, Math.Max(0, c.Height - 5), width, 3);
        c.Occlude(area);
        c.Box(area, theme.Warning, Rgb.Lerp(theme.Surface, theme.Background, 0.2));
        c.Text(area.X + 2, area.Y + 1, text, theme.Text, maxWidth: width - 4);
    }

    private void Help(Canvas c, Theme theme)
    {
        var lines = new List<(string Key, string Text)>
        {
            ("F5 / F6", "control room / watching mode"),
            ("F7 / F8", "library and search / all actions"),
            ("A / V / F / D", "ask, transcript, frames, evidence"),
            ("S / R", "export report / retry with current settings"),
            ("Tab / Shift+Tab", "move between the link, the question, GO and the chips"),
            ("Enter", "go watch it (or open the selected moment)"),
            ("Ctrl+V / paste", "paste a link; newlines become spaces"),
            ("F2 / F3", "next model / next reasoning effort"),
            ("F4 or T", "next theme (Matinee, Popcorn, Synthwave, Noir)"),
            ("Left / Right", "previous / next key moment"),
            ("Up / Down, PgUp / PgDn", "scroll the answer and summary"),
            ("O", "open the video; Enter opens it at the moment"),
            ("C", "copy the report (Markdown) to the clipboard"),
            ("N", "watch something new"),
            ("Esc", "stop watching / go back / quit"),
            ("Space", "pause the animation"),
            ("Mouse", "click fields, GO, chips, moments; wheel scrolls"),
            ("F1 or ?", "this help (? types normally in the text fields)")
        };
        var width = Math.Min(c.Width - 4, 76);
        var height = Math.Min(c.Height - 2, lines.Count + 6);
        var area = new Rect((c.Width - width) / 2, (c.Height - height) / 2, width, height);
        backdrop.Apply(c, area, context.ImagePixels);
        c.Box(area, theme.Primary, theme.Surface, BoxStyle.Double);
        c.Text(area.X + 2, area.Y, " THE LITTLE DETAILS ", theme.Primary, CellStyle.Bold);
        for (var i = 0; i < lines.Count && i < height - 5; i++)
        {
            c.Text(area.X + 3, area.Y + 2 + i, lines[i].Key, theme.Accent, CellStyle.Bold, maxWidth: 24);
            c.Text(area.X + 28, area.Y + 2 + i, lines[i].Text, theme.Text, maxWidth: width - 31);
        }
        c.Text(area.X + 3, area.Bottom - 2, $"Model {state.Model} {Separator} reasoning {state.Effort} {Separator} Zakira.Replay + Copilot SDK",
            theme.Muted, CellStyle.Italic, maxWidth: width - 6);
    }

    internal void Handle(InputEvent input)
    {
        if (state.Quit || lifetime.IsCancellationRequested || input is KeyInput { Kind: KeyEventKind.Release }) return;
        if (input is KeyInput { Key: ConsoleKey.C, Control: true })
        {
            state.Quit = true;
            CancelWork();
            return;
        }
        if (panel != Panel.Closed) { StudioInput(input); return; }
        if (state.Help)
        {
            if (input is KeyInput or MouseInput { Kind: MouseKind.Press })
                state.Help = false;
            return;
        }
        switch (input)
        {
            case MouseInput mouse:
                HandleMouse(mouse);
                break;
            case PasteInput paste:
                Paste(paste.Text);
                break;
            case KeyInput key:
                if (state.Screen != Screen.Watching && startAt < 0)
                {
                    if (key.Key == ConsoleKey.F5) { Open(Panel.Settings); return; }
                    if (key.Key == ConsoleKey.F6) { ChangeMode(1); state.Say($"{state.Options.Settings.Mode} {Separator} next watch"); return; }
                    if (key.Key == ConsoleKey.F7) { Open(Panel.History); return; }
                    if (key.Key == ConsoleKey.F8) { Open(Panel.Actions); return; }
                }
                if (state.Screen == Screen.Watching && key.Key == ConsoleKey.D) { Open(Panel.Evidence); return; }
                // F1 works everywhere; '?' is also text, so on the card it only helps outside the fields.
                if (key.Key == ConsoleKey.F1 || (key.Char == '?' && !(state.Screen == Screen.Intake && state.Focus <= 1)))
                {
                    state.Help = true;
                    return;
                }
                switch (state.Screen)
                {
                    case Screen.Intake: IntakeKey(key); break;
                    case Screen.Watching: WatchingKey(key); break;
                    case Screen.Results: ResultsKey(key); break;
                    case Screen.Failed: FailedKey(key); break;
                }
                break;
        }
    }

    private void HandleMouse(MouseInput mouse)
    {
        if (state.Options.NoMouse || lastCanvas is null)
            return;
        var id = lastCanvas.HitTest(mouse.X, mouse.Y, out var index);
        if (mouse.Kind == MouseKind.Move)
        {
            state.HoverId = id;
            state.HoverIndex = index;
            return;
        }
        if (mouse.Kind is MouseKind.WheelUp or MouseKind.WheelDown)
        {
            var delta = mouse.Kind == MouseKind.WheelUp ? -3 : 3;
            if (state.Screen == Screen.Results)
            {
                if (id is "frame" or "moment")
                    SelectMoment(state.SelectedMoment + Math.Sign(delta));
                else
                    state.Scroll = Math.Clamp(state.Scroll + delta, 0, state.MaxScroll);
            }
            return;
        }
        if (mouse.Kind != MouseKind.Press || mouse.Button != 0 || id is null)
            return;
        switch (state.Screen, id)
        {
            case (Screen.Intake, "settings"): Open(Panel.Settings); break;
            case (Screen.Intake, "library"): Open(Panel.History); break;
            case (Screen.Intake, "mode"):
                state.Options = state.Options with { Settings = state.Options.Settings with { Mode = (WatchMode)index } }; break;
            case (Screen.Results, "actions"): Open(Panel.Actions); break;
            case (Screen.Results, "ask"): Open(Panel.Ask); break;
            case (Screen.Results or Screen.Watching, "evidence"): Open(Panel.Evidence); break;
            case (Screen.Intake, "url"):
                state.Focus = 0;
                state.UrlEditor.PlaceCursor(mouse.X);
                break;
            case (Screen.Intake, "question"):
                state.Focus = 1;
                state.QuestionEditor.PlaceCursor(mouse.X);
                break;
            case (Screen.Intake, "go"):
                state.Focus = 2;
                Go();
                break;
            case (Screen.Intake, "model"):
                state.Focus = 3;
                NextModel();
                break;
            case (Screen.Intake, "effort"):
                state.Focus = 4;
                NextEffort();
                break;
            case (Screen.Results, "moment"):
                state.MomentsFocused = true;
                SelectMoment(index);
                break;
            case (Screen.Results, "frame"):
                OpenMoment();
                break;
            case (Screen.Results, "text"):
                state.MomentsFocused = false;
                break;
            case (Screen.Results, "tab-text"):
                state.MomentsFocused = false;
                break;
            case (Screen.Results, "tab-moments"):
                state.MomentsFocused = true;
                break;
        }
    }

    private void Paste(string text)
    {
        if (state.Screen != Screen.Intake)
            return;
        if (state.Focus > 1)
            state.Focus = state.Url.IsEmpty ? 0 : 1;
        (state.Focus == 0 ? state.Url : state.Question).Insert(text.Trim(), state.Time);
        state.IntakeError = null;
    }

    private void IntakeKey(KeyInput key)
    {
        switch (key.Key)
        {
            case ConsoleKey.Escape:
                state.Quit = true;
                return;
            case ConsoleKey.Tab:
                state.Focus = (state.Focus + (key.Shift ? 4 : 1)) % 5;
                return;
            case ConsoleKey.UpArrow:
                state.Focus = Math.Max(0, state.Focus - 1);
                return;
            case ConsoleKey.DownArrow:
                state.Focus = Math.Min(4, state.Focus + 1);
                return;
            case ConsoleKey.F2:
                NextModel();
                return;
            case ConsoleKey.F3:
                NextEffort();
                return;
            case ConsoleKey.F4:
            case ConsoleKey.T when key.Control:
                state.NextTheme();
                return;
            case ConsoleKey.V when key.Control:
                if (Desktop.ReadClipboard() is { } clip)
                    Paste(clip);
                return;
            case ConsoleKey.Enter:
                switch (state.Focus)
                {
                    case 0 when state.Question.IsEmpty && VideoSource.TryParse(state.Url.Text, out _, out _):
                        state.Focus = 1;
                        break;
                    case 3: NextModel(); break;
                    case 4: NextEffort(); break;
                    default: Go(); break;
                }
                return;
        }
        if (state.Focus >= 2 && key.IsText)
            state.Focus = state.Url.IsEmpty ? 0 : 1;
        var field = state.Focus == 0 ? state.Url : state.Focus == 1 ? state.Question : null;
        if (field is not null && field.Handle(key, state.Time))
            state.IntakeError = null;
    }

    private void Go()
    {
        if (startAt > 0)
            return;
        if (!ValidSettings()) return;
        if (!VideoSource.TryParse(state.Url.Text, out _, out var error))
        {
            state.IntakeError = error;
            state.IntakeErrorAt = state.Time;
            state.Focus = 0;
            return;
        }
        state.PressedAt = state.Time;
        avatars[Screen.Intake].Jump(state.Time);
        startAt = state.Time + 0.3;
    }

    private void NextModel()
    {
        if (NeedsSignIn(() => state.Say("Signed in. Use F2 to cycle models."))) return;
        if (state.Models.Count == 0)
        {
            state.Say(models is { IsCompleted: false } ? "Still asking Copilot which models you have..." : "Couldn't list Copilot models; use --model <id>.");
            return;
        }
        var index = state.Models.ToList().FindIndex(m => m.Id.Equals(state.Model, StringComparison.OrdinalIgnoreCase));
        var next = state.Models[(index + 1) % state.Models.Count];
        state.Model = next.Id;
        if (next.Efforts.Count > 0 && !next.Efforts.Contains(state.Effort))
            state.Effort = next.Efforts.Contains("xhigh") ? "xhigh" : next.Efforts[^1];
    }

    private void NextEffort()
    {
        var efforts = state.Models.FirstOrDefault(m => m.Id.Equals(state.Model, StringComparison.OrdinalIgnoreCase))?.Efforts is { Count: > 0 } supported
            ? supported : ["low", "medium", "high", "xhigh", "max"];
        var index = efforts.ToList().IndexOf(state.Effort);
        state.Effort = efforts[(index + 1) % efforts.Count];
    }

    private void WatchingKey(KeyInput key)
    {
        switch (key.Key)
        {
            case ConsoleKey.Escape:
                StopWatching();
                transition = null;
                state.Go(Screen.Intake);
                state.Focus = 2;
                state.Say("Stopped watching. Your link is still here.");
                break;
            case ConsoleKey.Spacebar:
                state.Paused = !state.Paused;
                break;
            case ConsoleKey.T:
                state.NextTheme();
                break;
            case ConsoleKey.Q:
                state.Quit = true;
                break;
        }
    }

    private void ResultsKey(KeyInput key)
    {
        var result = state.Watch!.Result!;
        switch (key.Key)
        {
            case ConsoleKey.A: Open(Panel.Ask); break;
            case ConsoleKey.V: Open(Panel.Transcript); break;
            case ConsoleKey.H: Open(Panel.History); break;
            case ConsoleKey.F: Open(Panel.Frames); break;
            case ConsoleKey.D: Open(Panel.Evidence); break;
            case ConsoleKey.S: Open(Panel.Export); break;
            case ConsoleKey.R: Retry(); break;
            case ConsoleKey.None when key.Char == '/': Open(Panel.Transcript); break;
            case ConsoleKey.LeftArrow:
                state.MomentsFocused = true;
                SelectMoment(state.SelectedMoment - 1);
                break;
            case ConsoleKey.RightArrow or ConsoleKey.L:
                state.MomentsFocused = true;
                SelectMoment(state.SelectedMoment + 1);
                break;
            case ConsoleKey.UpArrow or ConsoleKey.K:
                state.MomentsFocused = false;
                state.Scroll = Math.Max(0, state.Scroll - 1);
                break;
            case ConsoleKey.DownArrow or ConsoleKey.J:
                state.MomentsFocused = false;
                state.Scroll = Math.Min(state.MaxScroll, state.Scroll + 1);
                break;
            case ConsoleKey.PageUp:
                state.MomentsFocused = false;
                state.Scroll = Math.Max(0, state.Scroll - state.PageRows);
                break;
            case ConsoleKey.PageDown or ConsoleKey.Spacebar:
                state.MomentsFocused = false;
                state.Scroll = Math.Min(state.MaxScroll, state.Scroll + state.PageRows);
                break;
            case ConsoleKey.Home:
                state.Scroll = 0;
                break;
            case ConsoleKey.End:
                state.Scroll = state.MaxScroll;
                break;
            case ConsoleKey.Tab:
                state.MomentsFocused = !state.MomentsFocused;
                break;
            case ConsoleKey.Enter:
                OpenMoment();
                break;
            case ConsoleKey.O:
                state.Say(service.IsDemo ? "It's the demo: nothing to open. Try a real link!" : Desktop.Open(result.Video.WebpageUrl ?? result.Source.Original));
                break;
            case ConsoleKey.C:
                var markdown = ReportWriter.Markdown(result);
                var copied = Desktop.TryCopy(markdown);
                pendingOutput = Desktop.Osc52(markdown);
                state.Say(copied ? "Copied the report to your clipboard." : "Sent the report to your clipboard (OSC 52).");
                break;
            case ConsoleKey.N:
                Restart(clear: true);
                break;
            case ConsoleKey.T:
                state.NextTheme();
                break;
            case ConsoleKey.Q or ConsoleKey.Escape:
                state.Quit = true;
                break;
        }
    }

    private void FailedKey(KeyInput key)
    {
        switch (key.Key)
        {
            case ConsoleKey.R when state.Watch is not null:
                Retry();
                break;
            case ConsoleKey.N:
                Restart(clear: true);
                break;
            case ConsoleKey.Escape:
                Restart(clear: false);
                break;
            case ConsoleKey.Q:
                state.Quit = true;
                break;
        }
    }

    private void Restart(bool clear)
    {
        StopWatching();
        if (clear)
        {
            state.Url.Set("");
            state.Question.Set("");
        }
        state.Focus = 0;
        state.SelectedMoment = 0;
        transition = new Transition(state.Screen, Screen.Intake, state.Time, 0.7, false);
        state.Go(Screen.Intake);
    }

    private void SelectMoment(int index)
    {
        var count = state.Watch?.Result?.Moments.Count ?? 0;
        if (count == 0)
            return;
        var next = (index % count + count) % count;
        if (next != state.SelectedMoment)
            state.MomentChangedAt = state.Time;
        state.SelectedMoment = next;
    }

    private void OpenMoment()
    {
        var result = state.Watch?.Result;
        if (result is null || result.Moments.Count == 0)
            return;
        if (service.IsDemo)
        {
            state.Say("It's the demo: nothing to open. Try a real link!");
            return;
        }
        var moment = result.Moments[Math.Clamp(state.SelectedMoment, 0, result.Moments.Count - 1)];
        state.Say(Desktop.Open(result.Link(moment)));
    }

    private void StartWatching(VideoSource source, string? question, bool animate)
    {
        if (NeedsSignIn(() => StartWatching(source, question, animate))) return;
        StopWatching();
        var request = ShofliApp.Request(state.Options, source, question);
        sourceIndex = 0;
        state.Watch = new WatchView { Source = source, Question = question, StartedAt = state.Time };
        state.SelectedMoment = 0;
        state.Scroll = 0;
        var events = Channel.CreateUnbounded<WatchEvent>(new UnboundedChannelOptions { SingleReader = true });
        channel = events;
        var operation = watchOperation = new UiOperation(lifetime);
        var token = operation.Source.Token;
        var pipeline = ShofliApp.Pipeline(service, request, state.Model, state.Effort);
        operation.Completion = Task.Run(() => pipeline.RunAsync(events.Writer, token));
        if (animate)
            transition = new Transition(state.Screen, Screen.Watching, state.Time, 0.75, false);
        state.Go(Screen.Watching);
    }

    private void StopWatching()
    {
        channel = null;
        if (watchOperation is not { } old) return;
        watchOperation = null;
        pending.Add(old.StopAsync());
    }

    private void OnWatchEvent(WatchEvent watchEvent)
    {
        var watch = state.Watch;
        if (watch is null)
            return;
        if (watchEvent is QueueEvent item)
        {
            state.Watch = new WatchView { Source = item.Source, StartedAt = state.Time, Question = watch.Question, QueueLabel = $"{item.Label} {Separator} {item.Index}/{item.Total}" };
            return;
        }
        watch.Apply(watchEvent, state.Time);
        switch (watchEvent)
        {
            case CompletedEvent when state.Screen == Screen.Watching:
                transition = new Transition(Screen.Watching, Screen.Results, state.Time, 1.7, true);
                state.Go(Screen.Results, delay: 1.7 * 0.55);
                state.MomentsFocused = true;
                if (startupQuestion is not null) Ask(startupQuestion);
                break;
            case FailedEvent when state.Screen == Screen.Watching:
                transition = new Transition(Screen.Watching, Screen.Failed, state.Time, 0.6, false);
                state.Go(Screen.Failed);
                break;
        }
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
