using System.Net;
using System.Text;
using Shofli.Imaging;
using StbImageWriteSharp;

namespace Shofli.Watching;

internal static class HtmlReport
{
    private static string Text(string? s) => WebUtility.HtmlEncode(s ?? "");
    private static string Link(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file"
        ? Text(uri.AbsoluteUri) : "#";

    public static async Task<string> RenderAsync(WatchResult result, CancellationToken token)
    {
        var title = Text(result.Video.Title ?? result.Source.DisplayName);
        var b = new StringBuilder($$"""
            <!doctype html><html lang="{{Text(result.Settings.Language)}}"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{title}} · Shofli</title><style>
            :root{color-scheme:dark;font:17px/1.6 system-ui;background:#0b0e1e;color:#e4eafa}body{max-width:960px;margin:auto;padding:5vw}
            h1{font-size:clamp(2rem,6vw,4rem);line-height:1.1}header,h2,a{color:#64efdc}header{letter-spacing:.2em;font-weight:800}
            strong,summary{color:#ffc763}article,details,blockquote,input{background:#181c34;border:1px solid #363d68;border-radius:14px;padding:1em;margin:1em 0}
            blockquote{border-inline-start:4px solid #ef90db}section{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,260px),1fr));gap:1em}
            img{width:100%;border-radius:8px}article{margin:0}p{white-space:pre-wrap}summary{cursor:pointer}input{width:100%;box-sizing:border-box;font:inherit}
            </style><body><header>SHOFLI / THE VERDICT · {{result.Rating:0.#}} / 10</header><h1 dir="auto">{{title}}</h1>
            <blockquote dir="auto">{{Text(result.Verdict)}}</blockquote><p dir="auto">{{Text(result.TlDr)}}</p><small>{{Text(result.Stats?.Line)}}</small>
            """);
        void Section(string? heading, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) b.Append($"<h2 dir=auto>{Text(heading)}</h2><p dir=auto>{Text(text)}</p>");
        }
        Section(result.Question, result.Answer);
        Section("Summary", result.Summary);
        Section("Takeaways", string.Join("\n", result.Takeaways));
        foreach (var turn in result.Conversation) Section(turn.Question, turn.Answer);
        async Task Card(KeyMoment m)
        {
            var image = m.Image ?? (m.FramePath is null ? null : await StbImage.LoadAsync(m.FramePath, token));
            b.Append($"<article><a href=\"{Link(result.Link(m))}\">");
            if (image is not null)
            {
                var thumb = image.Fit(560, 315);
                using var memory = new MemoryStream();
                new ImageWriter().WriteJpg(thumb.Pixels.ToArray(), thumb.Width, thumb.Height, ColorComponents.RedGreenBlue, memory, 85);
                b.Append($"<img alt=\"{Text(m.Title)}\" src=\"data:image/jpeg;base64,{Convert.ToBase64String(memory.ToArray())}\">");
            }
            b.Append($"<strong>{Time.Stamp(m.Seconds)}</strong> <bdi>{Text(m.Title)}</bdi></a><p dir=auto>{Text(m.Caption)}</p></article>");
        }
        b.Append("<h2>Key moments</h2><section>");
        foreach (var m in result.Moments) await Card(m);
        b.Append("</section>");
        var featured = result.Moments.Select(m => m.FramePath).ToHashSet();
        foreach (var (source, i) in result.Videos().Select((video, i) => (video, i)))
        {
            var extra = source.Evidence?.Frames.Where(f => f.Reason is not null && !featured.Contains(f.Path) && File.Exists(f.Path)).ToArray() ?? [];
            if (extra.Length == 0) continue;
            b.Append($"<details><summary>Smart close-ups · {Text(source.Video.Title)} ({extra.Length})</summary><section>");
            foreach (var f in extra)
            {
                var cue = source.Evidence?.Transcript.FirstOrDefault(c => c.Start <= f.Seconds && c.End >= f.Seconds);
                await Card(new KeyMoment(f.Seconds, f.Reason!, cue?.Text ?? "") { FramePath = f.Path, SourceIndex = i });
            }
            b.Append("</section></details>");
        }
        b.Append("<h2>Transcript</h2><input type=search dir=auto aria-label='Search transcript' placeholder='Find the good bit…'>");
        foreach (var video in result.Videos())
        {
            b.Append($"<h3><a href=\"{Link(video.Source.Original)}\"><bdi>{Text(video.Video.Title)}</bdi></a></h3>");
            var cues = video.Evidence?.Transcript ?? [];
            var chapters = video.Video.Chapters.OrderBy(c => c.Start).ToList();
            if (chapters.Count == 0 || chapters[0].Start > 0) chapters.Insert(0, new Chapter("Opening", 0, null));
            for (var i = 0; i < chapters.Count; i++)
            {
                var chapter = chapters[i];
                var end = i + 1 < chapters.Count ? chapters[i + 1].Start : double.PositiveInfinity;
                var group = cues.Where(c => c.Start >= chapter.Start && c.Start < end).ToList();
                if (group.Count == 0) continue;
                b.Append($"<details class=chapter><summary dir=auto>{Text(chapter.Title)} · {group.Count}</summary>");
                foreach (var cue in group)
                    b.Append($"<p dir=auto><a href=\"{Link(video.Source.DeepLink(cue.Start))}\">{Time.Stamp(cue.Start)}</a> {Text(cue.Speaker)} {Text(cue.Text)}</p>");
                b.Append("</details>");
            }
        }
        return b.Append("""
            <script>document.querySelector('input').addEventListener('input',e=>{const q=e.target.value.toLocaleLowerCase();
            for(const d of document.querySelectorAll('.chapter')){let found=false;for(const p of d.querySelectorAll('p')){
            p.hidden=!p.textContent.toLocaleLowerCase().includes(q);found ||= !p.hidden}d.hidden=!found;d.open=!!q&&found}})</script></body></html>
            """).ToString();
    }
}
