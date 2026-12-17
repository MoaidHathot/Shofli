using System.Text.Json.Serialization;

namespace Shofli.Watching;

[JsonConverter(typeof(JsonStringEnumConverter<WatchMode>))]
internal enum WatchMode { Quick, Balanced, Deep }

[JsonConverter(typeof(JsonStringEnumConverter<Revisit>))]
internal enum Revisit { Ask, Never, Auto }

internal enum Job { Watch, Compare, Playlist, Channel, History, Search, Resume }

// Shared between the card, CLI, history and follow-ups. Authentication is deliberately
// kept in ReplayOptions, never in a saved session.
internal sealed record WatchSettings
{
    public WatchMode Mode { get; init; } = WatchMode.Balanced;
    public bool TranscriptOnly { get; init; }
    public bool VisualOnly { get; init; }
    public bool RequireTranscript { get; init; }
    public double? From { get; init; }
    public double? To { get; init; }
    public string Style { get; init; } = "classic";
    public string Language { get; init; } = "auto";
    public string Ocr { get; init; } = "auto";
    public Revisit Revisit { get; init; } = Revisit.Ask;
    public int Latest { get; init; } = 5;
    public bool SmartFrames { get; init; } = true;
    public bool SaveHistory { get; init; } = true;
    public static readonly string[] Styles = ["classic", "technical", "executive", "study-notes", "recipe", "meeting"];
    public static readonly string[] OcrChoices = ["auto", "on", "off"];

    public int Budget(int frames) => TranscriptOnly ? 0 : frames > 0 ? frames : Mode switch
    {
        WatchMode.Quick => 12, WatchMode.Deep => 96, _ => 36
    };

    public bool UseOcr(string? question) => !TranscriptOnly && (Ocr == "on" || Ocr == "auto" &&
        (Mode == WatchMode.Deep || Mode == WatchMode.Balanced && question is not null &&
            new[] { "slide", "on screen", "code", "table", "chart", "written", "diagram", "label" }
                .Any(word => question.Contains(word, StringComparison.OrdinalIgnoreCase))));

    public bool Contains(double seconds) => double.IsFinite(seconds) && seconds >= (From ?? 0) && seconds < (To ?? double.PositiveInfinity);
    public double? End(double? duration) => To is { } to ? Math.Min(to, duration ?? to) : duration;
    public string Range => From is null && To is null ? "whole video" : $"{Time.Stamp(From ?? 0)} - {(To is { } to ? Time.Stamp(to) : "end")}";

    public void Validate(bool stt)
    {
        if (VisualOnly && (TranscriptOnly || RequireTranscript || stt))
            throw new ArgumentException("Visual only can't be combined with transcription or required captions.");
        if (TranscriptOnly && Ocr == "on") throw new ArgumentException("OCR needs frames. Turn off transcript only or OCR.");
        if (From is < 0 || To <= (From ?? 0)) throw new ArgumentException("End time must be later than start time.");
        if (Language.Length is < 1 or > 48 || !Language.All(c => char.IsLetter(c) || c is '-' or ' '))
            throw new ArgumentException("Use a language code or name, e.g. ar, he, pt-BR or English.");
    }

    public static double ParseTime(string value) => Time.TryParse(value, out var seconds) && double.IsFinite(seconds) && seconds <= 31_536_000
        && value.Split(':').Skip(1).All(p => double.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var part) && part is >= 0 and < 60)
        ? seconds : throw new ArgumentException("Use seconds, m:ss or h:mm:ss for the time range.");
}
