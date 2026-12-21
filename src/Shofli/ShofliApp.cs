using System.Reflection;
using System.Text;
using System.Threading.Channels;
using Shofli.Rendering;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli;

internal static partial class ShofliApp
{
    public static string Version { get; } = typeof(ShofliApp).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static async Task<int> RunAsync(string[] args)
    {
        AppOptions options;
        try
        {
            options = AppOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        if (options.Help)
        {
            Console.WriteLine(AppOptions.Usage);
            return 0;
        }
        if (options.Version)
        {
            Console.WriteLine($"Shofli {Version}");
            return 0;
        }
        if (options.Snapshot is { } scene)
            return Snapshot(options, scene);

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        await using var host = new CopilotHost();
        using var web = new WebMetadata(Version);
        try
        {
            if (options.Login)
                return await LoginAsync(host, cancellation.Token);
            if (options.Doctor)
                return await Doctor.RunAsync(options, host, cancellation.Token);
            if (options.ListModels)
                return await ListModelsAsync(host, cancellation.Token);
            IWatchService service = options.Demo ? new DemoWatchService() : new RealWatchService(host, web);
            var capabilities = TerminalCapabilities.Detect(options.Display);
            if (!capabilities.Interactive || capabilities.Colors == ColorMode.None || options.Plain || options.Json)
                return await RunPlainAsync(options, service, cancellation.Token);
            return await RunInteractiveAsync(options, service, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine(DisplayText.Sanitize(ex.Message));
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static async Task<int> RunInteractiveAsync(AppOptions options, IWatchService service,
        CancellationToken cancellationToken)
    {
        // A bare --demo opens the card pre-filled, so the whole show can be clicked through.
        var prefilled = options.Demo && options.Url is null;
        var ui = new ShofliUi(new UiOptions(Version)
        {
            Url = prefilled ? DemoData.Source.Original : options.Url,
            Question = prefilled ? options.Question ?? "Why does popcorn pop instead of just burning?" : options.Question,
            Model = options.Model,
            Effort = options.Effort,
            Theme = Palettes.IndexOf(options.Theme),
            AutoStart = options.Url is not null,
            Display = options.Display,
            Parameters = options
        }, service);
        int exit;
        if (Terminal.TryOpen(options.Display) is not { } session)
            return await RunPlainAsync(options, service, cancellationToken);
        using (session)
        {
            try
            {
                exit = await ui.RunAsync(session, cancellationToken);
            }
            catch (IOException)
            {
                exit = 0;
            }
        }
        if (ui.Result is { } result)
            PrintSummary(result, session.Capabilities, ui.SelectedTheme);
        return exit;
    }

    private static async Task<int> RunPlainAsync(AppOptions options, IWatchService service, CancellationToken cancellationToken)
    {
        var originalEncoding = Console.OutputEncoding;
        // Files and pipes get UTF-8 too: titles, timestamps and separators must survive redirection.
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            if (options.Job is Job.History or Job.Search or Job.Resume)
                return await LibraryCommandAsync(options, service, cancellationToken);
            if (options.Url is null && !options.Demo)
            {
                Console.Error.WriteLine("Give me a video to watch: shofli <url> [question]   (or run me in a terminal for the interactive card)");
                return 2;
            }
            if (!VideoSource.TryParse(options.Url ?? DemoData.Source.Original, out var source, out var error))
            {
                Console.Error.WriteLine(error);
                return 2;
            }
            if (service.Account is { } account) await CopilotHost.RequireSignInAsync(account, cancellationToken);
            var events = Channel.CreateUnbounded<WatchEvent>();
            var pipeline = Pipeline(service, Request(options, source, options.Question), options.Model, options.Effort);
            var run = Task.Run(() => pipeline.RunAsync(events.Writer, cancellationToken), cancellationToken);
            WatchResult? result = null;
            string? failure = null;
            string? last = null;
            var started = DateTime.UtcNow;
            await foreach (var watchEvent in events.Reader.ReadAllAsync(cancellationToken))
            {
                var stamp = $"[{(DateTime.UtcNow - started).TotalSeconds,6:0.0}s]";
                switch (watchEvent)
                {
                    case StageEvent { Status: StageStatus.Active } stage when $"{stage.Stage}{stage.Detail}" != last:
                        last = $"{stage.Stage}{stage.Detail}";
                        Console.Error.WriteLine($"{stamp} {stage.Stage,-10} {stage.Detail}");
                        break;
                    case StageEvent { Status: StageStatus.Failed } stage:
                        Console.Error.WriteLine($"{stamp} {stage.Stage,-10} failed: {stage.Detail}");
                        break;
                    case NoticeEvent notice:
                        Console.Error.WriteLine($"{stamp} note       {DisplayText.Sanitize(notice.Text)}");
                        break;
                    case QueueEvent queue:
                        Console.Error.WriteLine($"{stamp} queue      {queue.Label} · {queue.Index}/{queue.Total}");
                        break;
                    case CoverageEvent coverage:
                        Console.Error.WriteLine($"{stamp} evidence   {coverage.Stats.Line}");
                        break;
                    case AgentEvent agent when !agent.Thinking:
                        Console.Error.WriteLine($"{stamp} model      {DisplayText.Sanitize(agent.Text)}");
                        break;
                    case CompletedEvent completed:
                        result = completed.Result;
                        break;
                    case FailedEvent failed:
                        failure = failed.Hint is null ? failed.Message : $"{failed.Message}{Environment.NewLine}{failed.Hint}";
                        break;
                }
            }
            await run;
            if (result is null)
            {
                Console.Error.WriteLine(DisplayText.Sanitize(failure ?? "Something went wrong.", keepNewLines: true));
                foreach (var tip in FailedScene.Tips(failure ?? ""))
                    Console.Error.WriteLine($"  - {tip}");
                return 1;
            }
            return await PrintPlainResultAsync(result, options, service, cancellationToken);
        }
        finally
        {
            Console.OutputEncoding = originalEncoding;
        }
    }

    private static async Task<int> LoginAsync(CopilotHost host, CancellationToken token)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            Console.Error.WriteLine("Run `shofli --login` in an interactive terminal.");
            return 2;
        }
        if (!await host.IsSignedInAsync(token))
        {
            await host.SignInAsync(code => Console.Error.WriteLine(
                $"Visit {CopilotHost.DevicePage} and enter {code}. Waiting for GitHub (Ctrl+C cancels)…"), token);
        }
        Console.WriteLine("Signed in to GitHub Copilot.");
        return 0;
    }

    private static async Task<int> ListModelsAsync(CopilotHost host, CancellationToken cancellationToken)
    {
        await CopilotHost.RequireSignInAsync(host, cancellationToken);
        var models = await host.ModelsAsync(cancellationToken);
        Console.WriteLine($"{"MODEL",-28} {"NAME",-28} {"VISION",-7} REASONING EFFORTS");
        foreach (var model in models.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"{model.Id,-28} {model.Name,-28} {(model.Vision ? "yes" : "no"),-7} {string.Join(", ", model.Efforts)}");
        return 0;
    }

    private static int Snapshot(AppOptions options, string scene)
    {
        var screen = scene switch
        {
            "watching" => Screen.Watching,
            "results" or "ask" or "evidence" or "frames" or "transcript" or "revisit" => Screen.Results,
            "failed" => Screen.Failed,
            _ => Screen.Intake
        };
        var colors = options.Color switch { "256" => ColorMode.Ansi256, "16" => ColorMode.Ansi16, "none" => ColorMode.None, _ => ColorMode.TrueColor };
        var ui = new ShofliUi(new UiOptions(Version) { Parameters = options, Theme = Palettes.IndexOf(options.Theme), Model = options.Model, Effort = options.Effort },
            new DemoWatchService());
        var output = ui.Snapshot(screen, options.Width ?? 120, options.Height ?? 40, options.Time ?? 8, colors, options.Ascii);
        var original = Console.OutputEncoding;
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.Write(output);
        }
        finally { Console.OutputEncoding = original; }
        return 0;
    }

    internal static WatchRequest Request(AppOptions options, VideoSource source, string? question) => new(source, question)
    {
        Job = options.Job,
        Other = options.Other,
        Moments = options.Moments,
        OutputPath = options.Output,
        Replay = new ReplayOptions
        {
            Package = options.Replay,
            Settings = options.Settings,
            Frames = options.Frames,
            Fresh = options.Fresh,
            SpeechToText = options.SpeechToText,
            CaptionLanguages = options.Captions,
            CookiesFromBrowser = options.CookiesFromBrowser,
            // Zakira.Replay runs from its own working directory, so relative paths must be resolved here.
            CookiesFile = options.Cookies is null ? null : Path.GetFullPath(options.Cookies)
        }
    };

    // After the full-screen show, the verdict stays in your scrollback.
    private static void PrintSummary(WatchResult result, TerminalCapabilities display, Theme theme)
    {
        var original = Console.OutputEncoding;
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            WriteSummary(Console.Out, result, display, theme, Console.IsOutputRedirected);
        }
        finally { Console.OutputEncoding = original; }
    }

    internal static void WriteSummary(TextWriter output, WatchResult result, TerminalCapabilities display, Theme theme, bool redirected)
    {
        var ansi = new AnsiText(display, redirected);
        string Paint(string text, Rgb rgb, bool bold = false) => ansi.Style(text, rgb, bold ? CellStyle.Bold : CellStyle.None);
        int count = Math.Clamp((int)Math.Round(result.Rating / 2), 0, 5);
        var stars = new string(display.Ascii ? '*' : '★', count) + new string(display.Ascii ? '.' : '☆', 5 - count);
        var badge = ansi.Colors == ColorMode.None ? "[SHOFLI]" : ansi.Style(" SHOFLI ", theme.Background, CellStyle.Bold, theme.Primary);
        output.WriteLine();
        output.WriteLine($"{badge} {Paint("TL;DW", theme.Primary, true)}  {Paint(stars, theme.Warning)} {Paint($"{result.Rating:0.#}/10", theme.Warning, true)}");
        var verdict = DisplayText.Sanitize(result.Verdict);
        output.WriteLine(Paint(display.Ascii ? $"\"{verdict}\"" : $"\u201C{verdict}\u201D", theme.Text, true));
        var video = result.Video;
        output.WriteLine(Paint(string.Join(display.Ascii ? " | " : "  ·  ", new[] { video.Title, video.Channel, video.DurationSeconds is { } d ? Time.Stamp(d) : null }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => DisplayText.Sanitize(s))), theme.Muted));
        output.WriteLine();
        if (!string.IsNullOrWhiteSpace(result.TlDr))
            output.WriteLine(Paint(DisplayText.Sanitize(result.TlDr), theme.Text));
        if (result.Question is { } question)
        {
            output.WriteLine();
            output.WriteLine($"{Paint("Q:", theme.Accent, true)} {DisplayText.Sanitize(question)}");
            output.WriteLine($"{Paint("A:", theme.Primary, true)} {DisplayText.Sanitize(Markdown.Plain(result.Answer ?? "(no answer)"), keepNewLines: true).Trim()}");
        }
        if (result.Moments.Count > 0)
        {
            output.WriteLine();
            output.WriteLine(Paint("Key moments", theme.Secondary, true));
            foreach (var moment in result.Moments)
                output.WriteLine($"  {Paint(Time.Stamp(moment.Seconds).PadLeft(7), theme.Accent, true)}  {DisplayText.Sanitize(moment.Title)}  {Paint(result.Link(moment), theme.Muted)}");
        }
        if (result.Stats is { } stats) output.WriteLine(Paint(Ui.Widgets.Chrome(display.Ascii, stats.Line), theme.Muted));
        if (result.HistoryId is { } id) output.WriteLine($"Resume: shofli resume {DisplayText.Sanitize(id)}");
        if (result.ReportPath is { } path)
        {
            output.WriteLine();
            output.WriteLine($"{Paint("Full report:", theme.Muted)} {DisplayText.Sanitize(path)}");
        }
        output.WriteLine();
    }
}

internal sealed class RealWatchService(CopilotHost host, WebMetadata web) : IWatchService
{
    public bool IsDemo => false;
    public ICopilotAccount Account => host;
    public IAnalyst Analyst(string model, string effort) => new CopilotAnalyst(host, model, effort);

    public IWatchPipeline Create(WatchRequest request, string model, string effort)
    {
        var analyst = new CopilotAnalyst(host, model, effort);
        return new OwnedPipeline(new WatchPipeline(request, new ReplayRunner(request.Replay), analyst, web), analyst);
    }

    public Task<IReadOnlyList<ModelInfo>> ModelsAsync(CancellationToken cancellationToken) => host.ModelsAsync(cancellationToken);
}

internal sealed class DemoWatchService : IWatchService
{
    public bool IsDemo => true;

    public IWatchPipeline Create(WatchRequest request, string model, string effort) => new DemoPipeline(request);

    public Task<IReadOnlyList<ModelInfo>> ModelsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ModelInfo>>(
    [
        new("gpt-6.3-astra", "GPT-6.3 Astra", ["low", "medium", "high", "xhigh", "max"], "medium", true),
        new("claude-opus-5.5", "Claude Opus 5.5", ["low", "medium", "high", "xhigh", "max"], "medium", true),
        new("gpt-6-luna", "GPT-6 Luna", ["none", "low", "medium", "high", "xhigh", "max"], "medium", true)
    ]);
}

// Runs a pipeline and then releases what it owned (the model session).
internal sealed class OwnedPipeline(IWatchPipeline inner, IAsyncDisposable owned) : IWatchPipeline
{
    public async Task RunAsync(ChannelWriter<WatchEvent> events, CancellationToken cancellationToken)
    {
        try
        {
            await inner.RunAsync(events, cancellationToken);
        }
        finally
        {
            await owned.DisposeAsync();
        }
    }
}
