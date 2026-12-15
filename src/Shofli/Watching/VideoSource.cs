using System.Globalization;
using System.Text.RegularExpressions;

namespace Shofli.Watching;

internal enum SourceKind { YouTube, Web, LocalFile }

internal sealed partial record VideoSource(string Original, SourceKind Kind, string? YouTubeId, string? LocalPath)
{
    public static bool TryParse(string? input, out VideoSource source, out string error)
    {
        source = null!;
        error = string.Empty;
        var text = input?.Trim().Trim('"', '\'') ?? string.Empty;
        if (text.Length == 0)
        {
            error = "Give me a video link (or a local video file) to watch.";
            return false;
        }
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var id = ExtractYouTubeId(uri);
            source = new VideoSource(text, id is null ? SourceKind.Web : SourceKind.YouTube, id, null);
            return true;
        }
        if (YouTubeIdPattern().IsMatch(text) && !File.Exists(text))
        {
            source = new VideoSource($"https://www.youtube.com/watch?v={text}", SourceKind.YouTube, text, null);
            return true;
        }
        try
        {
            var path = Path.GetFullPath(text);
            if (File.Exists(path))
            {
                source = new VideoSource(path, SourceKind.LocalFile, null, path);
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        error = "That's not a link I can follow. Try an https:// video URL or a path to a local video file.";
        return false;
    }

    public static string? ExtractYouTubeId(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        if (host.StartsWith("m.", StringComparison.Ordinal)) host = host[2..];
        string? candidate = null;
        if (host == "youtu.be")
            candidate = uri.AbsolutePath.Trim('/').Split('/')[0];
        else if (host is "youtube.com" or "music.youtube.com" or "youtube-nocookie.com")
        {
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments is ["watch"])
                candidate = Query(uri, "v");
            else if (segments.Length >= 2 && segments[0] is "shorts" or "live" or "embed" or "v")
                candidate = segments[1];
        }
        return candidate is not null && YouTubeIdPattern().IsMatch(candidate) ? candidate : null;
    }

    // The original page, jumped to a moment. YouTube honors t=, most players honor #t=.
    public string DeepLink(double seconds, string? webpageUrl = null)
    {
        var whole = Math.Max(0, (int)Math.Floor(seconds));
        if (YouTubeId is not null)
            return $"https://www.youtube.com/watch?v={YouTubeId}&t={whole}s";
        if (Kind == SourceKind.LocalFile)
            return new Uri(LocalPath!).AbsoluteUri;
        var page = webpageUrl ?? Original;
        var hash = page.IndexOf('#', StringComparison.Ordinal);
        return $"{(hash >= 0 ? page[..hash] : page)}#t={whole}";
    }

    public string DisplayName => Kind switch
    {
        SourceKind.LocalFile => Path.GetFileName(LocalPath!),
        SourceKind.YouTube => $"youtu.be/{YouTubeId}",
        _ => Uri.TryCreate(Original, UriKind.Absolute, out var uri) ? uri.Host + uri.AbsolutePath.TrimEnd('/') : Original
    };

    private static string? Query(Uri uri, string name)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == name)
                return Uri.UnescapeDataString(parts[1]);
        }
        return null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YouTubeIdPattern();
}

internal static class Time
{
    public static string Stamp(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }

    public static string Elapsed(TimeSpan span) => span.TotalMinutes >= 1
        ? $"{(int)span.TotalMinutes}m {span.Seconds:00}s"
        : $"{span.TotalSeconds:0.0}s";

    // "hh:mm:ss", "mm:ss", "ss", "1h2m3s", "754" or "754.5" -> seconds.
    public static bool TryParse(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        text = text.Trim().TrimStart('[', '(').TrimEnd(']', ')');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
            return seconds >= 0;
        var parts = text.Split(':');
        if (parts.Length is 2 or 3)
        {
            double total = 0;
            foreach (var part in parts)
            {
                if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
                    return false;
                total = total * 60 + value;
            }
            seconds = total;
            return true;
        }
        return false;
    }

    public static string Count(long? value)
    {
        if (value is not { } number)
            return "?";
        return number switch
        {
            >= 1_000_000_000 => $"{number / 1_000_000_000.0:0.#}B",
            >= 1_000_000 => $"{number / 1_000_000.0:0.#}M",
            >= 1_000 => $"{number / 1_000.0:0.#}K",
            _ => number.ToString(CultureInfo.InvariantCulture)
        };
    }

    public static string Ago(DateOnly? date, DateOnly today)
    {
        if (date is not { } value)
            return string.Empty;
        var days = today.DayNumber - value.DayNumber;
        return days switch
        {
            < 0 => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            0 => "today",
            1 => "yesterday",
            < 31 => $"{days} days ago",
            < 365 => $"{days / 30} month{(days / 30 == 1 ? "" : "s")} ago",
            _ => $"{days / 365} year{(days / 365 == 1 ? "" : "s")} ago"
        };
    }
}
