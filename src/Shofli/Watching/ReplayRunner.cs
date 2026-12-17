using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Shofli.Watching;

internal sealed record ReplayOptions
{
    public string Package { get; init; } = AppOptions.DefaultReplay;
    public int Frames { get; init; }
    public WatchSettings Settings { get; init; } = new();
    public bool Fresh { get; init; }
    public bool SpeechToText { get; init; }
    public string? CaptionLanguages { get; init; }
    public string? CookiesFromBrowser { get; init; }
    public string? CookiesFile { get; init; }
}

internal sealed record ReplayCommandResult(int ExitCode, string StandardOutput, IReadOnlyList<string> ErrorTail)
{
    public JsonDocument? TryParseJson()
    {
        // The JSON document is the last thing on stdout; anything before it is noise.
        var text = StandardOutput;
        var start = text.IndexOf('{');
        while (start >= 0)
        {
            try
            {
                return JsonDocument.Parse(text[start..], new JsonDocumentOptions { AllowTrailingCommas = true });
            }
            catch (JsonException)
            {
                start = text.IndexOf('{', start + 1);
            }
        }
        return null;
    }
}

// Drives the pinned Zakira.Replay CLI through `dotnet dnx`, with an argument list and no
// shell, so characters such as & in URLs are never re-parsed.
internal class ReplayRunner(ReplayOptions options)
{
    // yt-dlp reads a yt-dlp.conf from its working directory, which Zakira.Replay inherits from
    // us. YouTube sporadically answers "Sign in to confirm you're not a bot" to some of its
    // clients; with the embedded and mobile web clients in the mix, one of them nearly always
    // gets through. Only yt-dlp runs started from Shofli's folder read this file.
    internal const string YtDlpConfig = """
        # Written by Shofli. yt-dlp reads this file when Zakira.Replay runs it from this folder.
        # Extra YouTube clients get past YouTube's sporadic "Sign in to confirm you're not a bot".
        --extractor-args "youtube:player_client=default,web_embedded,mweb"

        """;

    public ReplayOptions Options { get; } = options;

    // Unless configured otherwise, Zakira.Replay keeps runs under <cwd>/runs. A fixed working
    // directory keeps those runs (and their cache) in one place wherever Shofli is started, and
    // keeps a project's global.json from choosing the SDK that runs dnx.
    public static string WorkingDirectory()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        var directory = Path.Combine(string.IsNullOrEmpty(root) ? Path.GetTempPath() : root, "Shofli");
        Directory.CreateDirectory(directory);
        var config = Path.Combine(directory, "yt-dlp.conf");
        try
        {
            if (!File.Exists(config) || File.ReadAllText(config) != YtDlpConfig)
                File.WriteAllText(config, YtDlpConfig);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another Shofli may be writing the same content; the next run tries again.
        }
        return directory;
    }

    public string Describe(IEnumerable<string> arguments) =>
        $"dotnet dnx {Options.Package} --yes -- {string.Join(' ', arguments.Select(Quote))}";

    public IReadOnlyList<string> AnalyzeArguments(VideoSource source, string correlationId, string? question = null)
    {
        var settings = Options.Settings;
        settings.Validate(Options.SpeechToText);
        var arguments = new List<string>
        {
            "analyze", source.Original, "--output-format", "json", "--verbose",
            "--frames", settings.Budget(Options.Frames).ToString(System.Globalization.CultureInfo.InvariantCulture), "--frames-per-minute", "0",
            "--allow-media-download", Options.Fresh ? "--force" : "--cache", "--correlation-id", correlationId
        };
        if (settings.From is { } from) arguments.AddRange(["--from", from.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        if (settings.To is { } to) arguments.AddRange(["--to", to.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
        if (settings.VisualOnly) arguments.Add("--no-transcript");
        if (settings.UseOcr(question)) arguments.AddRange(["--ocr", "--ocr-provider", "local"]);
        if (Options.SpeechToText) arguments.AddRange(["--stt", "--llm-provider", "local-whisper"]);
        if (!string.IsNullOrWhiteSpace(Options.CaptionLanguages)) arguments.AddRange(["--caption-languages", Options.CaptionLanguages]);
        if (!string.IsNullOrWhiteSpace(Options.CookiesFromBrowser)) arguments.AddRange(["--cookies-from-browser", Options.CookiesFromBrowser]);
        if (!string.IsNullOrWhiteSpace(Options.CookiesFile)) arguments.AddRange(["--cookies", Options.CookiesFile]);
        return arguments;
    }

    public IReadOnlyList<string> FramesArguments(string runId, IEnumerable<double> seconds)
    {
        var at = string.Join(',', seconds.Select(s => s.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
        var arguments = new List<string>
        {
            "frames", "--run-id", runId, "--at", at, "--max-edge", "960", "--output-format", "json", "--verbose",
            "--allow-media-download"
        };
        if (!string.IsNullOrWhiteSpace(Options.CookiesFromBrowser)) arguments.AddRange(["--browser-auth", Options.CookiesFromBrowser]);
        if (!string.IsNullOrWhiteSpace(Options.CookiesFile)) arguments.AddRange(["--cookies", Options.CookiesFile]);
        return arguments;
    }

    public virtual Task<ReplayCommandResult> RunAsync(IReadOnlyList<string> arguments, Action<string>? onLog,
        CancellationToken cancellationToken) => ExecuteAsync("dotnet", ["dnx", Options.Package, "--yes", "--", .. arguments], onLog, cancellationToken);

    public async Task<IReadOnlyList<VideoSource>> ExpandAsync(VideoSource source, Job job, CancellationToken token)
    {
        if (source.Kind == SourceKind.LocalFile) throw new WatchException("A playlist or channel needs a web URL.");
        var url = source.Original;
        if (job == Job.Channel && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Host == "youtube.com" || uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)))
        {
            var path = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (!path.EndsWith("/videos", StringComparison.OrdinalIgnoreCase)) url = path + "/videos";
        }
        var check = await RunAsync(["doctor", "--output-format", "json"], null, token);
        using var doc = check.TryParseJson();
        var pathToTool = doc?.RootElement.GetProperty("dependencies").EnumerateArray()
            .FirstOrDefault(e => e.GetProperty("name").GetString() == "yt-dlp");
        if (pathToTool is not { ValueKind: JsonValueKind.Object } tool || !tool.TryGetProperty("path", out var file) || file.GetString() is not { } exe)
            throw new WatchException("Couldn't locate yt-dlp.", "Run shofli --doctor.");
        List<string> args = ["--flat-playlist", "--skip-download", "--yes-playlist", "--playlist-end",
            Options.Settings.Latest.ToString(System.Globalization.CultureInfo.InvariantCulture), "--dump-single-json"];
        if (!string.IsNullOrEmpty(Options.CookiesFromBrowser)) args.AddRange(["--cookies-from-browser", Options.CookiesFromBrowser]);
        if (!string.IsNullOrEmpty(Options.CookiesFile)) args.AddRange(["--cookies", Options.CookiesFile]);
        args.Add(url);
        var reply = await ExecuteAsync(exe, args, null, token);
        using var json = reply.TryParseJson();
        return json is null ? throw new WatchException("Couldn't open that collection.", reply.ErrorTail.LastOrDefault())
            : CollectionEntries(json, Options.Settings.Latest);
    }

    internal static IReadOnlyList<VideoSource> CollectionEntries(JsonDocument json, int limit)
    {
        var entries = new List<VideoSource>();
        if (json.RootElement.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                foreach (var field in new[] { "webpage_url", "url", "id" })
                {
                    if (!entry.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { } raw) continue;
                    if (raw.Length == 11 && raw.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) raw = "https://youtu.be/" + raw;
                    if (!Uri.TryCreate(raw, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http") || !VideoSource.TryParse(raw, out var item, out _)) continue;
                    if (!entries.Any(e => (e.YouTubeId ?? e.Original) == (item.YouTubeId ?? item.Original))) entries.Add(item);
                    break;
                }
                if (entries.Count >= limit) break;
            }
        return entries;
    }

    private static async Task<ReplayCommandResult> ExecuteAsync(string executable, IReadOnlyList<string> arguments,
        Action<string>? onLog, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = WorkingDirectory(),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["NO_COLOR"] = "1";

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException("Couldn't start `dotnet`. Shofli needs the .NET SDK on PATH to run Zakira.Replay through dnx.", ex);
        }
        process.StandardInput.Close();
        var tail = new Queue<string>();
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(cancellationToken) is { } line)
            {
                if (line.Length == 0)
                    continue;
                lock (tail)
                {
                    tail.Enqueue(line);
                    if (tail.Count > 40) tail.Dequeue();
                }
                onLog?.Invoke(line);
            }
        }, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw;
        }
        lock (tail)
            return new ReplayCommandResult(process.ExitCode, stdout.Result, [.. tail]);
    }

    private static string Quote(string value) => value.Contains(' ') || value.Contains('&') ? $"\"{value}\"" : value;
}
