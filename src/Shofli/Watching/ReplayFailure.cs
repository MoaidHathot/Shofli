using System.Text.RegularExpressions;
using Shofli.Rendering;

namespace Shofli.Watching;

// Turns Zakira.Replay's failure text (which wraps yt-dlp's) into one plain sentence, the reason
// worth showing, and whether trying again could help.
internal sealed partial record ReplayFailure(string Message, string? Details, bool BotCheck)
{
    public static ReplayFailure From(string? message, string? hint, IReadOnlyList<string> errorTail)
    {
        var tail = errorTail.Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(6).ToList();
        var raw = string.IsNullOrWhiteSpace(message) ? string.Join('\n', tail) : message;
        var reason = Reason(raw);
        var everything = $"{raw}\n{hint}";
        bool Has(string text) => everything.Contains(text, StringComparison.OrdinalIgnoreCase);
        var known = Has("not a bot") ? "YouTube asked me to prove I'm not a bot."
            : Has("confirm your age") || Has("age-restricted") || Has("age restricted") ? "This video is age-restricted."
            : Has("Private video") ? "This video is private."
            : Has("members-only") || Has("Join this channel") ? "This video is for channel members only."
            : Has("Video unavailable") ? "YouTube says this video is unavailable."
            : Has("HTTP Error 429") || Has("Too Many Requests") ? "YouTube is rate limiting me."
            : null;
        // Known failures get Shofli's own advice, so yt-dlp's reason is the only detail worth showing.
        if (known is not null)
            return new ReplayFailure(known, reason, BotCheck: Has("not a bot"));
        // No verdict from Zakira.Replay (it may not even have started): its last words say the most.
        if (string.IsNullOrWhiteSpace(message))
            return new ReplayFailure(Clean(tail.LastOrDefault()) ?? "Zakira.Replay couldn't watch this video.",
                Clean(string.Join('\n', tail.SkipLast(1))), BotCheck: false);
        var details = string.Join('\n', new[] { reason, Clean(hint) }.Where(text => text is not null).Distinct());
        return new ReplayFailure(FirstSentence(raw) ?? "Zakira.Replay couldn't watch this video.",
            details.Length > 0 ? details : null, BotCheck: false);
    }

    // yt-dlp's own words: the text after its last "ERROR:", without the "[extractor] id:" prefix
    // and without the boilerplate about passing cookies that follows.
    internal static string? Reason(string raw)
    {
        var index = raw.LastIndexOf("ERROR:", StringComparison.Ordinal);
        if (index < 0)
            return null;
        var text = ExtractorPrefix().Replace(raw[(index + "ERROR:".Length)..].Trim(), "");
        var kept = new List<string>();
        foreach (var sentence in SentenceBreak().Split(text))
        {
            if (sentence.Contains("http", StringComparison.OrdinalIgnoreCase) || sentence.Contains("--", StringComparison.Ordinal))
                break;
            kept.Add(sentence.Trim());
            if (kept.Sum(item => item.Length) > 160)
                break;
        }
        var result = kept.Count > 0 ? string.Join(' ', kept) : text.Length > 200 ? text[..200] + "..." : text;
        return Clean(result);
    }

    internal static string? FirstSentence(string raw) =>
        Clean(SentenceBreak().Split(raw.Trim()).FirstOrDefault()?.Split('\n')[0]);

    // yt-dlp's curly apostrophes often arrive mis-decoded through the process pipe.
    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var clean = DisplayText.RedactHome(DisplayText.Sanitize(text.Replace("â€™", "'").Replace('\uFFFD', '\''), keepNewLines: true)).Trim();
        return clean.Length > 0 ? clean : null;
    }

    [GeneratedRegex(@"^\[[\w:.-]+\]\s+[\w.-]+:\s*")]
    private static partial Regex ExtractorPrefix();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceBreak();
}
