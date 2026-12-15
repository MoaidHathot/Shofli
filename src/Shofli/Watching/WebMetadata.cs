using System.Net.Http.Headers;
using System.Text.Json;
using Shofli.Imaging;

namespace Shofli.Watching;

internal sealed class WebMetadata : IDisposable
{
    private readonly HttpClient http;

    public WebMetadata(string version)
    {
        http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Shofli", version));
    }

    // oEmbed answers in a few hundred milliseconds, long before yt-dlp finishes probing.
    public async Task<VideoInfo?> YouTubeAsync(VideoSource source, CancellationToken cancellationToken)
    {
        if (source.YouTubeId is not { } id)
            return null;
        var page = $"https://www.youtube.com/watch?v={id}";
        try
        {
            using var response = await http.GetAsync(
                $"https://www.youtube.com/oembed?format=json&url={Uri.EscapeDataString(page)}", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new VideoInfo { WebpageUrl = page, Platform = "YouTube" };
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            return new VideoInfo
            {
                Title = root.TryGetProperty("title", out var title) ? title.GetString() : null,
                Channel = root.TryGetProperty("author_name", out var author) ? author.GetString() : null,
                WebpageUrl = page,
                Platform = "YouTube"
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new VideoInfo { WebpageUrl = page, Platform = "YouTube" };
        }
    }

    public static IEnumerable<string> YouTubeThumbnails(string id) =>
    [
        $"https://i.ytimg.com/vi/{id}/maxresdefault.jpg",
        $"https://i.ytimg.com/vi/{id}/sddefault.jpg",
        $"https://i.ytimg.com/vi/{id}/hqdefault.jpg"
    ];

    // The first URL that returns a real, decodable image wins. YouTube answers a missing
    // maxres thumbnail with a 120x90 placeholder, which is rejected by size.
    public async Task<RgbImage?> ImageAsync(IEnumerable<string> urls, CancellationToken cancellationToken)
    {
        foreach (var url in urls)
        {
            try
            {
                using var response = await http.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    continue;
                var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                if (RgbImage.TryDecode(bytes) is { Width: >= 200 } image)
                    return image;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException
                or UriFormatException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;
            }
        }
        return null;
    }

    public void Dispose() => http.Dispose();
}
