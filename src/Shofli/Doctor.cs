using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Shofli.Rendering;
using Shofli.Terminal;
using Shofli.Watching;

namespace Shofli;

internal enum CheckStatus { Ok, Warn, Fail }

internal sealed record DoctorCheck(string Id, string Label, CheckStatus Status, string Detail, string? Hint = null);

// `shofli --doctor`: a preflight for everything a watch needs, so a live demo never finds out on stage.
internal static class Doctor
{
    // The parts of Zakira.Replay's toolchain that Shofli's analysis actually uses.
    private static readonly (string Name, string Label, CheckStatus Missing)[] Toolchain =
    [
        ("yt-dlp", "yt-dlp", CheckStatus.Fail),
        ("ffmpeg", "ffmpeg", CheckStatus.Fail),
        ("ffprobe", "ffprobe", CheckStatus.Fail),
        ("js-runtime", "JS runtime", CheckStatus.Warn)
    ];

    public static async Task<int> RunAsync(AppOptions options, CopilotHost host, CancellationToken cancellationToken)
    {
        var dotnet = DotnetAsync(cancellationToken);
        var copilot = CopilotAsync(options, host, cancellationToken);
        var replay = ReplayAsync(options, cancellationToken);
        var checks = new List<DoctorCheck>
        {
            new("shofli", "Shofli", CheckStatus.Ok,
                $"{ShofliApp.Version} on {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.RuntimeIdentifier})"),
            await dotnet
        };
        checks.AddRange(await copilot);
        checks.AddRange(await replay);
        var color = !options.Json && !Console.IsOutputRedirected && TerminalCapabilities.Detect(options.Display).Colors != ColorMode.None;
        var original = Console.OutputEncoding;
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            Console.Write(options.Json ? Json(checks) + Environment.NewLine : Render(checks, color, options.Ascii));
        }
        finally
        {
            Console.OutputEncoding = original;
        }
        return checks.Any(check => check.Status == CheckStatus.Fail) ? 1 : 0;
    }

    private static async Task<DoctorCheck> DotnetAsync(CancellationToken cancellationToken)
    {
        const string label = ".NET SDK";
        const string hint = "Shofli runs Zakira.Replay with `dotnet dnx`, which needs the .NET 10 SDK or newer: https://dot.net";
        try
        {
            // Run where Zakira.Replay runs, so the same global.json (if any) picks the SDK.
            var (exitCode, output, error) = await Within(30,
                token => CaptureAsync("dotnet", ["--version"], ReplayRunner.WorkingDirectory(), token), cancellationToken);
            var version = output.Trim();
            if (exitCode != 0 || !Version.TryParse(version.Split('-')[0], out var parsed))
                return new("dotnet", label, CheckStatus.Fail, FirstLine(error) ?? "no .NET SDK found", hint);
            return parsed.Major >= 10
                ? new("dotnet", label, CheckStatus.Ok, $"{version}, so `dotnet dnx` is ready")
                : new("dotnet", label, CheckStatus.Fail, $"{version} is too old for `dotnet dnx`", hint);
        }
        catch (Exception ex) when (Unexpected(ex, cancellationToken))
        {
            return new("dotnet", label, CheckStatus.Fail, ex is TimeoutException ? Message(ex) : "`dotnet` isn't on PATH", hint);
        }
    }

    private static async Task<IReadOnlyList<DoctorCheck>> CopilotAsync(AppOptions options, CopilotHost host, CancellationToken cancellationToken)
    {
        var checks = new List<DoctorCheck>();
        (string Id, string Label, string Hint) step = ("copilot-runtime", "Copilot runtime",
            "The runtime ships inside Shofli's package for your platform; try reinstalling, and include `shofli --version` in a bug report.");
        try
        {
            var client = await Within(90, host.ClientAsync, cancellationToken);
            var status = await Within(30, client.GetStatusAsync, cancellationToken);
            checks.Add(new(step.Id, step.Label, CheckStatus.Ok, $"{status.Version} (protocol {status.ProtocolVersion})"));

            step = ("copilot-auth", "Copilot sign-in", "Sign in once with the GitHub Copilot CLI (run `copilot`, then /login), or set GH_TOKEN.");
            var auth = await Within(30, client.GetAuthStatusAsync, cancellationToken);
            if (!auth.IsAuthenticated)
            {
                checks.Add(new(step.Id, step.Label, CheckStatus.Fail, Clean(auth.StatusMessage) ?? "not signed in", step.Hint));
                return checks;
            }
            checks.Add(new(step.Id, step.Label, CheckStatus.Ok, $"{Clean(auth.Login) ?? "signed in"} ({Clean(auth.AuthType) ?? "account"})"));

            step = ("model", "Model", "See what your account offers with `shofli --list-models`.");
            var models = await Within(60, host.ModelsAsync, cancellationToken);
            var model = CopilotHost.ResolveModel(options.Model, models, out var modelWarning);
            if (model is null)
            {
                checks.Add(new(step.Id, step.Label, CheckStatus.Fail, "your Copilot account offers no models", step.Hint));
                return checks;
            }
            var effort = CopilotHost.ResolveEffort(options.Effort, model, out var effortWarning);
            var warning = modelWarning ?? effortWarning ?? (model.Vision ? null : $"{model.Name} can't see images; pick a vision model with --model.");
            checks.Add(new(step.Id, step.Label, warning is null ? CheckStatus.Ok : CheckStatus.Warn,
                $"{model.Name} ({model.Id}), reasoning {effort ?? "default"}", warning));
        }
        catch (Exception ex) when (Unexpected(ex, cancellationToken))
        {
            checks.Add(new(step.Id, step.Label, CheckStatus.Fail, Message(ex), step.Hint));
        }
        return checks;
    }

    private static async Task<IReadOnlyList<DoctorCheck>> ReplayAsync(AppOptions options, CancellationToken cancellationToken)
    {
        const string label = "Zakira.Replay";
        var runner = new ReplayRunner(new ReplayOptions { Package = options.Replay });
        ReplayCommandResult result;
        try
        {
            // The very first run downloads Zakira.Replay itself (about 170 MB).
            result = await Within(600, token => runner.RunAsync(["doctor", "--output-format", "json"], null, token), cancellationToken);
        }
        catch (Exception ex) when (Unexpected(ex, cancellationToken))
        {
            return [new("zakira-replay", label, CheckStatus.Fail, Message(ex), $"Shofli runs `dotnet dnx {options.Replay}`; is nuget.org reachable?")];
        }
        using var json = result.TryParseJson();
        if (json is null || !json.RootElement.TryGetProperty("dependencies", out var dependencies)
            || dependencies.ValueKind != JsonValueKind.Array)
        {
            var reason = result.ErrorTail.LastOrDefault(line => line.Trim().Length > 0) ?? $"exit code {result.ExitCode}";
            return [new("zakira-replay", label, CheckStatus.Fail, DisplayText.Sanitize(reason),
                $"Shofli runs `dotnet dnx {options.Replay}`; is nuget.org reachable?")];
        }
        var checks = new List<DoctorCheck> { new("zakira-replay", label, CheckStatus.Ok, $"{options.Replay} via dotnet dnx") };
        var install = $"dotnet dnx {options.Replay} --yes -- deps install media";
        foreach (var (name, toolLabel, missing) in Toolchain)
        {
            var entry = dependencies.EnumerateArray().FirstOrDefault(item => Field(item, "name") == name);
            if (entry.ValueKind != JsonValueKind.Object)
                continue;
            var found = Flag(entry, "isFound") && Flag(entry, "isRunnable");
            if (found)
            {
                checks.Add(new(name, toolLabel, CheckStatus.Ok, Clean(Field(entry, "version") ?? Field(entry, "path")) ?? "found"));
                continue;
            }
            var hint = Field(entry, "advice") ?? (name == "js-runtime"
                ? "yt-dlp needs a JavaScript runtime for YouTube: install deno (or node)."
                : $"Install it with: {install}");
            checks.Add(new(name, toolLabel, missing, Clean(Field(entry, "runnableError") ?? Field(entry, "message")) ?? "not found", Clean(hint)));
        }
        return checks;
    }

    internal static string Render(IReadOnlyList<DoctorCheck> checks, bool color, bool ascii)
    {
        string Paint(string text, string code) => color ? $"\x1b[{code}m{text}\x1b[0m" : text;
        var builder = new StringBuilder();
        builder.AppendLine();
        builder.AppendLine($"  {Paint("SHOFLI DOCTOR", "1;36")}  {Paint("checking everything a good watch needs", "2")}");
        builder.AppendLine();
        var width = checks.Max(check => check.Label.Length) + 2;
        foreach (var check in checks)
        {
            var (glyph, code) = check.Status switch
            {
                CheckStatus.Ok => (ascii ? "+" : "✓", "32"),
                CheckStatus.Warn => ("!", "33"),
                _ => (ascii ? "x" : "✗", "31")
            };
            var detail = DisplayText.Truncate(check.Detail, 72);
            builder.AppendLine($"  {Paint(glyph, "1;" + code)} {check.Label.PadRight(width)}{(ascii ? detail.Replace("…", "...") : detail)}");
            if (check.Hint is { } hint)
                builder.AppendLine($"    {new string(' ', width)}{Paint((ascii ? "-> " : "→ ") + hint, code)}");
        }
        builder.AppendLine();
        var failed = checks.Count(check => check.Status == CheckStatus.Fail);
        builder.AppendLine(failed > 0
            ? $"  {Paint($"{failed} thing{(failed == 1 ? "" : "s")} to fix before I can watch anything.", "1;31")}"
            : checks.Any(check => check.Status == CheckStatus.Warn)
                ? $"  {Paint("Good to go, with a caveat or two.", "1;33")}"
                : $"  {Paint("All set. Go watch something.", "1;32")}");
        builder.AppendLine();
        return builder.ToString();
    }

    internal static string Json(IReadOnlyList<DoctorCheck> checks) => JsonSerializer.Serialize(new
    {
        version = ShofliApp.Version,
        ok = checks.All(check => check.Status != CheckStatus.Fail),
        checks = checks.Select(check => new
        {
            id = check.Id,
            label = check.Label,
            status = check.Status.ToString().ToLowerInvariant(),
            detail = check.Detail,
            hint = check.Hint
        })
    }, new JsonSerializerOptions { WriteIndented = true });

    // Gives up after a deadline even if the awaited work ignores its cancellation token.
    private static async Task<T> Within<T>(int seconds, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            return await action(deadline.Token).WaitAsync(TimeSpan.FromSeconds(seconds), cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new TimeoutException($"no answer within {seconds} seconds");
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> CaptureAsync(string file, IEnumerable<string> arguments,
        string workingDirectory, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Couldn't start {file}.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw;
        }
        return (process.ExitCode, await output, await error);
    }

    private static bool Unexpected(Exception ex, CancellationToken cancellationToken) =>
        ex is not OutOfMemoryException && !(ex is OperationCanceledException && cancellationToken.IsCancellationRequested);

    private static string Message(Exception ex) => FirstLine(ex.Message) ?? ex.GetType().Name;

    private static string? FirstLine(string? text) =>
        Clean(text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault());

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : DisplayText.Sanitize(text).Trim();

    private static string? Field(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
