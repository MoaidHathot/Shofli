using System.Globalization;
using Shofli.Watching;

namespace Shofli;

internal sealed record AppOptions
{
    public const string DefaultModel = "gpt-6.3-astra";
    public const string DefaultEffort = "xhigh";
    public const string DefaultReplay = "Zakira.Replay@0.17.6";

    public string? Url { get; init; }
    public string? Question { get; init; }
    public string Model { get; init; } = DefaultModel;
    public string Effort { get; init; } = DefaultEffort;
    public int Moments { get; init; } = 8;
    public int Frames { get; init; }
    public WatchSettings Settings { get; init; } = new();
    public Job Job { get; init; }
    public string? Other { get; init; }
    public string? FollowUp { get; init; }
    public bool SpeechToText { get; init; }
    public string? Captions { get; init; }
    public string? CookiesFromBrowser { get; init; }
    public string? Cookies { get; init; }
    public bool Fresh { get; init; }
    public string Replay { get; init; } = DefaultReplay;
    public string? Output { get; init; }
    public bool Json { get; init; }
    public bool Plain { get; init; }
    public string? Theme { get; init; }
    public string Image { get; init; } = "auto";
    public string Color { get; init; } = "auto";
    public bool Ascii { get; init; }
    public bool NoMotion { get; init; }
    public bool NoMouse { get; init; }
    public CellPixels? CellSize { get; init; }
    public int Fps { get; init; } = 30;
    public bool ListModels { get; init; }
    public bool Login { get; init; }
    public bool Doctor { get; init; }
    public bool Demo { get; init; }
    public bool Version { get; init; }
    public bool Help { get; init; }
    public string? Snapshot { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? Time { get; init; }

    private static readonly Viewport LiveViewport = new(262_144);
    public DisplayOptions Display => new(Color, Image, Ascii, NoMotion, Plain || Json, NoMouse, CellSize, Fps)
        { Viewport = LiveViewport, AsciiDecorationsOnly = true, AutomaticImages = ImageProtocols.Sixel };

    public static AppOptions Parse(string[] args) => Parse(args, Environment.GetEnvironmentVariable);

    internal static AppOptions Parse(string[] args, Func<string, string?> environment)
    {
        var options = new AppOptions
        {
            Model = NonEmpty(environment("SHOFLI_MODEL")) ?? DefaultModel,
            Effort = NonEmpty(environment("SHOFLI_REASONING")) ?? DefaultEffort,
            Replay = NonEmpty(environment("SHOFLI_REPLAY")) ?? DefaultReplay
        };
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string Value()
            {
                if (i + 1 >= args.Length || (args[i + 1].StartsWith("--", StringComparison.Ordinal) && args[i + 1].Length > 2))
                    throw new ArgumentException($"{arg} needs a value. Try --help.");
                return args[++i];
            }
            int Number(int min, int max)
            {
                var text = Value();
                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
                    throw new ArgumentException($"{arg} must be a number between {min} and {max}.");
                return value;
            }
            string OneOf(params string[] allowed)
            {
                var text = Value().ToLowerInvariant();
                if (!allowed.Contains(text))
                    throw new ArgumentException($"{arg} must be one of: {string.Join(", ", allowed)}.");
                return text;
            }
            options = arg switch
            {
                "-h" or "--help" or "-?" or "/?" => options with { Help = true },
                "-v" or "--version" => options with { Version = true },
                "-q" or "--question" or "--ask" => options with { Question = Value() },
                "-m" or "--model" => options with { Model = Value() },
                "-r" or "--reasoning" or "--effort" => options with { Effort = OneOf("none", "low", "medium", "high", "xhigh", "max") },
                "--moments" => options with { Moments = Number(5, 10) },
                "--frames" => options with { Frames = Number(4, 120) },
                "--quick" or "--deep" or "--balanced" or "--mode" => options with
                {
                    Settings = options.Settings with { Mode = Enum.Parse<WatchMode>(arg == "--mode" ? OneOf("quick", "balanced", "deep") : arg[2..], true) }
                },
                "--transcript-only" => options with { Settings = options.Settings with { TranscriptOnly = true } },
                "--require-transcript" => options with { Settings = options.Settings with { RequireTranscript = true } },
                "--visual-only" => options with { Settings = options.Settings with { VisualOnly = true } },
                "--no-smart-frames" => options with { Settings = options.Settings with { SmartFrames = false } },
                "--no-history" => options with { Settings = options.Settings with { SaveHistory = false } },
                "--ocr" => options with { Settings = options.Settings with { Ocr = OneOf(WatchSettings.OcrChoices) } },
                "--style" => options with { Settings = options.Settings with { Style = OneOf(WatchSettings.Styles) } },
                "--language" or "--lang" => options with { Settings = options.Settings with { Language = Value().Trim() } },
                "--from" => options with { Settings = options.Settings with { From = WatchSettings.ParseTime(Value()) } },
                "--to" => options with { Settings = options.Settings with { To = WatchSettings.ParseTime(Value()) } },
                "--latest" => options with { Settings = options.Settings with { Latest = Number(1, 50) } },
                "--revisit" => options with { Settings = options.Settings with { Revisit = Enum.Parse<Revisit>(OneOf("ask", "never", "auto"), true) } },
                "--follow-up" => options with { FollowUp = Value() },
                "--stt" or "--transcribe" => options with { SpeechToText = true },
                "--captions" => options with { Captions = Value() },
                "--cookies-from-browser" or "--browser-auth" => options with { CookiesFromBrowser = Value() },
                "--cookies" => options with { Cookies = Value() },
                "--fresh" or "--no-cache" => options with { Fresh = true },
                "--replay" => options with { Replay = Value() },
                "-o" or "--output" => options with { Output = Value() },
                "--json" => options with { Json = true },
                "--plain" => options with { Plain = true },
                "--theme" => options with { Theme = OneOf(Rendering.Palettes.All.Select(t => t.Name.ToLowerInvariant()).ToArray()) },
                "--image" => options with { Image = OneOf("auto", "sixel", "blocks") },
                "--color" => options with { Color = OneOf("auto", "truecolor", "256", "16", "none") },
                "--ascii" => options with { Ascii = true },
                "--no-motion" => options with { NoMotion = true },
                "--no-mouse" => options with { NoMouse = true },
                "--cell-size" => CellPixels.TryParse(Value(), out var size) ? options with { CellSize = size }
                    : throw new ArgumentException("--cell-size must look like 10x20."),
                "--fps" => options with { Fps = Number(1, 60) },
                "--list-models" or "--models" => options with { ListModels = true },
                "--login" => options with { Login = true },
                "--doctor" => options with { Doctor = true },
                "--demo" => options with { Demo = true },
                "--snapshot" => options with { Snapshot = OneOf("intake", "watching", "results", "failed", "settings", "ask", "transcript", "frames", "evidence", "history", "revisit") },
                "--width" => options with { Width = Number(20, 400) },
                "--height" => options with { Height = Number(8, 200) },
                "--time" => options with { Time = Number(0, 3600) },
                "--" => options,
                _ when arg.StartsWith('-') && arg.Length > 1 && !File.Exists(arg) => throw new ArgumentException($"Unknown option {arg}. Try --help."),
                _ => Add(positional, arg, options)
            };
        }
        if (options.Login && args.Length != 1) throw new ArgumentException("Run `shofli --login` on its own.");
        options.Settings.Validate(options.SpeechToText);
        if (positional.Count > 0 && positional[0] is "history" or "resume" or "search" or "compare" or "playlist" or "channel")
        {
            var job = Enum.Parse<Job>(positional[0], true);
            positional.RemoveAt(0);
            options = options with { Job = job };
            if (job is Job.History or Job.Search)
                return options with { Other = positional.Count > 0 ? string.Join(' ', positional) : null };
            if (positional.Count == 0 || job == Job.Compare && positional.Count < 2)
                throw new ArgumentException($"{job} needs {(job == Job.Compare ? "two videos" : job == Job.Resume ? "a history ID" : "a URL")}.");
            if (job == Job.Compare)
            {
                options = options with { Other = positional[1] };
                positional.RemoveAt(1);
            }
        }
        if (positional.Count > 0)
            options = options with { Url = positional[0] };
        if (positional.Count > 1)
        {
            var question = string.Join(' ', positional.Skip(1));
            options = options with { Question = options.Question is null ? question : $"{options.Question} {question}" };
        }
        return options;
    }

    private static AppOptions Add(List<string> positional, string value, AppOptions options)
    {
        positional.Add(value);
        return options;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public const string Usage = $"""
        Shofli - I watch videos so you don't have to.

        Usage:
          shofli                               open the interactive card: paste a link, ask, GO
          shofli <video> [question...]         watch it right away (the rest of the words are the question)
          dnx Shofli -- <video> [question...]  run it without installing
          shofli history | search <words> | resume <id> [--follow-up <question>]
          shofli compare <video1> <video2> [question...]
          shofli playlist <url> | channel <url> [--latest 1-50]  (default: 5)

        <video> is a YouTube link, any video page yt-dlp understands, or a local video file.

        Brains (GitHub Copilot, signed-in account):
          -m, --model <id>                 model id or name (default: gpt-6.3-astra; env SHOFLI_MODEL)
          -r, --reasoning <effort>         none|low|medium|high|xhigh|max (default: xhigh; env SHOFLI_REASONING)
          -q, --question <text>            the question to answer
              --moments <5-10>             how many key moments to pick (default: 8)
              --login                      sign in to GitHub Copilot (no separate CLI needed)
              --list-models                list your Copilot models and their reasoning efforts

        Eyes (Zakira.Replay):
              --quick | --balanced | --deep   12 / 36 (default) / 96 baseline frames
              --frames <4-120>             override the baseline frame budget
              --no-smart-frames            disable supplemental transcript/scene captures
              --transcript-only            skip frames and require a transcript
              --require-transcript         stop if no usable transcript is recovered
              --visual-only                skip captions and audio
              --ocr <auto|on|off>          local text recognition (auto in deep and for visual text questions)
              --from <m:ss> --to <m:ss>    focus on a window; timestamps stay relative to the video
              --revisit <ask|never|auto>   extra captures on follow-ups (ask by default)
              --stt                        transcribe locally if captions can't be retrieved (slow, downloads Whisper)
              --captions <langs>           caption preferences, e.g. fr,auto (default: Replay's settings)
              --cookies-from-browser <b>   for age-gated or members-only videos (edge, chrome, firefox)
              --cookies <file>             Netscape cookies file
              --fresh                      ignore Zakira.Replay's cache
              --replay <package>           Zakira.Replay package (default: {DefaultReplay}; env SHOFLI_REPLAY)

        Output:
              --style <style>              classic, technical, executive, study-notes, recipe, meeting
              --language <code>            report and answers in this language (e.g. ar, he)
              --no-history                 don't add the result to the local watch library
          -o, --output <path>              also save the report here (.md, .json or .html)
              --plain                      no animations: progress on stderr, Markdown report on stdout
              --json                       no animations: the result as JSON on stdout

        Looks:
              --theme <name>               matinee|popcorn|synthwave|noir
              --image auto|sixel|blocks    how to draw frames (default: auto-detect Sixel)
              --color auto|truecolor|256|16|none
              --ascii                      ASCII drawing characters only
              --no-motion                  keep it still
              --no-mouse                   don't capture the mouse
              --cell-size <WxH>            override the terminal cell size in pixels (Sixel)
              --fps <1-60>                 frame cap (default: 30)
              --demo                       a scripted show: no network, no tokens

              --doctor                     check .NET, Copilot sign-in, the model, Zakira.Replay and yt-dlp/ffmpeg
                                           (add --json for machine-readable results)
          -v, --version
          -h, --help

        Examples:
          shofli https://youtu.be/jNQXAC9IVRw
          shofli https://www.youtube.com/watch?v=jNQXAC9IVRw "what animal is in it?"
          shofli talk.mp4 -q "what did they announce?" -m claude-opus-5.5 -r high
          dnx Shofli -- https://youtu.be/... --plain > summary.md
        """;
}
