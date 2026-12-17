using Shofli.Rendering;
using Shofli.Watching;

namespace Shofli.Ui;

internal sealed partial class ShofliUi
{
    private sealed record OptionRow(string Label, string Value, string Hint, Action<int>? Cycle = null, Action<string>? Edit = null);
    private static readonly string[] Pages = ["Watch", "Evidence", "Output", "Terminal", "Tools"];
    private int settingsPage;
    private OptionRow? editing;

    private void ChangeMode(int direction)
    {
        var settings = state.Options.Settings;
        state.Options = state.Options with { Settings = settings with { Mode = (WatchMode)(((int)settings.Mode + direction + 3) % 3) } };
    }

    private List<OptionRow> SettingsRows()
    {
        var o = state.Options;
        var s = o.Settings;
        var rows = new List<OptionRow>();
        void Set(WatchSettings value) => state.Options = state.Options with { Settings = value };
        void Toggle(string label, bool value, string hint, Action<bool> apply) =>
            rows.Add(new(label, value ? "On" : "Off", hint, _ => apply(!value)));
        void Choice(string label, string value, string hint, string[] values, Action<string> apply) =>
            rows.Add(new(label, value, hint, d => apply(values[(Array.IndexOf(values, value) + d + values.Length) % values.Length])));
        void Edit(string label, string? value, string hint, Action<string> apply) => rows.Add(new(label, value ?? "", hint, Edit: apply));
        static int Number(string text, int min, int max) => int.TryParse(text, out var n) && n >= min && n <= max
            ? n : throw new ArgumentException($"Use a number from {min} to {max}.");
        switch (settingsPage)
        {
            case 0:
                Choice("Source", o.Job.ToString(), "Choose one video, a head-to-head, a playlist, or the newest uploads.",
                    ["Watch", "Compare", "Playlist", "Channel"], v => state.Options = o with { Job = Enum.Parse<Job>(v) });
                if (o.Job == Job.Compare)
                    Edit("Second video", o.Other, "Paste another URL or a local file. The first goes on the main card.", v => state.Options = o with { Other = NullIfEmpty(v) });
                if (o.Job is Job.Playlist or Job.Channel)
                    Edit("Latest", s.Latest.ToString(), "1–50 videos, watched one at a time. Each uses its own model turns.", v => Set(s with { Latest = Number(v, 1, 50) }));
                rows.Add(new("Watching mode", s.Mode.ToString(), s.Mode switch
                {
                    WatchMode.Quick => "12 samples. One verdict pass for short transcripts. Tiny popcorn.",
                    WatchMode.Deep => "96 samples, scene changes, local OCR and visual detail passes. Bring snacks.",
                    _ => "36 samples, targeted close-ups and two model turns. The sweet spot."
                }, ChangeMode));
                Edit("From", s.From is { } a ? Time.Stamp(a) : null, "Start at seconds, m:ss or h:mm:ss. Clear for the beginning.", v => Set(s with { From = v == "" ? null : WatchSettings.ParseTime(v) }));
                Edit("To", s.To is { } b ? Time.Stamp(b) : null, "Stop at source time. Leave blank for the credits.", v => Set(s with { To = v == "" ? null : WatchSettings.ParseTime(v) }));
                Edit("Key moments", o.Moments.ToString(), "Pick between 5 and 10 highlights.", v => state.Options = o with { Moments = Number(v, 5, 10) });
                rows.Add(new("Copilot model", state.Model, "Choose a vision model for stills. F2 also cycles models.", _ => NextModel()));
                rows.Add(new("Reasoning", state.Effort, "More thought can cost more time. F3 also cycles effort.", _ => NextEffort()));
                Choice("Follow-up visits", s.Revisit.ToString(), "Ask before going back, Never leave saved evidence, or Auto for one targeted check.",
                    ["Ask", "Never", "Auto"], v => Set(s with { Revisit = Enum.Parse<Revisit>(v) }));
                break;
            case 1:
                Choice("Evidence", s.TranscriptOnly ? "Transcript only" : s.VisualOnly ? "Visual only" : "Both",
                    "Transcript only needs speech. Visual only skips both captions and audio.", ["Both", "Transcript only", "Visual only"], v =>
                        state.Options = o with { SpeechToText = v != "Visual only" && o.SpeechToText, Settings = s with
                        {
                            TranscriptOnly = v == "Transcript only", VisualOnly = v == "Visual only", RequireTranscript = v != "Visual only" && s.RequireTranscript,
                            Ocr = v == "Transcript only" ? "auto" : s.Ocr
                        } });
                if (!s.VisualOnly)
                {
                    if (!s.TranscriptOnly) Toggle("Require transcript", s.RequireTranscript, "Stop rather than give a verdict without speech.", v => Set(s with { RequireTranscript = v }));
                    Edit("Caption tracks", o.Captions, "Try e.g. fr,auto or en-orig. Leave empty for Replay defaults.", v => state.Options = o with { Captions = NullIfEmpty(v) });
                    Toggle("Speech-to-text", o.SpeechToText, "Local Whisper if captions fail. First use may download a large model.", v => state.Options = o with { SpeechToText = v });
                }
                if (!s.TranscriptOnly)
                {
                    Edit("Frame budget", o.Frames == 0 ? null : o.Frames.ToString(), $"4–120 baseline stills, plus targeted checks. Clear for mode default ({s.Budget(0)}).", v => state.Options = o with { Frames = v == "" ? 0 : Number(v, 4, 120) });
                    Toggle("Smart close-ups", s.SmartFrames, "Seek beyond the baseline for key phrases, questions, diagrams and scene changes.", v => Set(s with { SmartFrames = v }));
                    Choice("Local OCR", s.Ocr, "Read on-screen text. Auto in Deep or for slide and screen questions. May download models.", WatchSettings.OcrChoices, v => Set(s with { Ocr = v }));
                }
                Toggle("Fresh analysis", o.Fresh, "Don't reuse previous extraction. Handy if the source changed.", v => state.Options = o with { Fresh = v });
                break;
            case 2:
                Choice("Report style", s.Style, "Change the shape of the verdict and what gets priority.", WatchSettings.Styles, v => Set(s with { Style = v }));
                Edit("Answer language", s.Language, "Use a name, en, ar, he, pt-BR… or auto. Doesn't change the source captions.", v => Set(s with { Language = v == "" ? "auto" : v }));
                Edit("Also save to", o.Output, "Output path ending in .html, .json or .md. HTML embeds images and searchable captions.", v => state.Options = o with { Output = NullIfEmpty(v) });
                Toggle("Watch history", s.SaveHistory, "Keep reports, questions and searchable text in the local library. Replay still saves artifacts.", v => Set(s with { SaveHistory = v }));
                break;
            case 3:
                rows.Add(new("Theme", Theme.All[state.ThemeIndex].Name, "Change the entire vibe. F4 works too.", _ => state.NextTheme()));
                Toggle("Motion", !state.Paused, "Pause the animation without stopping the analysis.", v => { state.Paused = !v; state.Options = o with { NoMotion = !v }; });
                Toggle("ASCII art", ascii, "Simplify the decorations for older terminals.", v => { ascii = v; state.Options = o with { Ascii = v }; });
                Choice("Images", o.Image, "Choose terminal graphics automatically, force Sixel or use blocks.", ["auto", "blocks", "sixel"], v => state.Options = o with { Image = v });
                Choice("Palette", o.Color, "Change the number of colors in the TUI.", ["auto", "truecolor", "256", "16", "none"], v => state.Options = o with { Color = v });
                Edit("Frames / sec", o.Fps.ToString(), "Animation rate, 10–60 fps. This doesn't change video sampling.", v => state.Options = o with { Fps = Number(v, 10, 60) });
                Toggle("Mouse", !o.NoMouse, "Enable clicks and wheel input. F5 still works when disabled.", v => state.Options = o with { NoMouse = !v });
                Edit("Cell pixels", o.CellSize is { } cell ? $"{cell.Width}x{cell.Height}" : null, "Sixel cell size, e.g. 10x20. Clear for auto.", v => state.Options = o with { CellSize = v == "" ? null : Terminal.CellPixels.TryParse(v, out var size) ? size : throw new ArgumentException("Use width x height, e.g. 10x20.") });
                break;
            case 4:
                Edit("Replay package", o.Replay, "The dotnet tool package to run. Clear to reset to the pinned version.", v => state.Options = o with { Replay = NullIfEmpty(v) ?? AppOptions.DefaultReplay });
                Edit("Browser profile", o.CookiesFromBrowser, "Optional yt-dlp browser choice for content you can access.", v => state.Options = o with { CookiesFromBrowser = NullIfEmpty(v), Cookies = null });
                Edit("Cookies file", o.Cookies, "Optional local Netscape cookies path. Not stored in watch history.", v => state.Options = o with { Cookies = NullIfEmpty(v), CookiesFromBrowser = null });
                rows.Add(new("Run doctor", "Enter", "Check toolchain and model availability.", _ => DoctorPanel()));
                break;
        }
        return rows;
    }
}
