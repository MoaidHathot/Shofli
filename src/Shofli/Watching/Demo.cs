using System.Numerics;
using System.Threading.Channels;
using Shofli.Imaging;
using Shofli.Rendering;

namespace Shofli.Watching;

// Everything the demo shows is painted here: no network, no model, no tokens.
internal static class DemoData
{
    public static readonly VideoSource Source = new("https://www.youtube.com/watch?v=Sh0fl1Demo0", SourceKind.YouTube, "Sh0fl1Demo0", null);

    public static readonly VideoInfo Video = new()
    {
        Title = "The Physics of Popcorn: Why Every Kernel Explodes at 180°C",
        Channel = "Kitchen Physics Lab",
        Followers = 1_240_000,
        Views = 3_870_000,
        Likes = 141_000,
        Comments = 6_420,
        DurationSeconds = 754,
        Uploaded = DateOnly.FromDateTime(DateTime.Today.AddDays(-23)),
        Description = "We filmed 1,000 kernels at 2,900 frames per second to answer the question nobody asked: why does popcorn pop? Pressure, starch, and a surprisingly loud 'pop' that isn't the kernel breaking at all.",
        Tags = ["physics", "popcorn", "slow motion", "science", "cooking"],
        Chapters = [new("Intro", 0, 42), new("Inside a kernel", 42, 180), new("The pressure cooker", 180, 380), new("Slow motion pop", 380, 560), new("Why it sounds like that", 560, 754)],
        WebpageUrl = Source.Original,
        Platform = "YouTube"
    };

    private static readonly (double Seconds, int Scene)[] Timeline =
        [(12, 0), (48, 1), (96, 1), (151, 2), (205, 2), (262, 3), (318, 3), (377, 4), (431, 4), (502, 5), (588, 6), (671, 6)];

    public static IEnumerable<(double Seconds, RgbImage Image)> BaselineFrames()
        => Timeline.Select(item => (item.Seconds, Paint(item.Scene, item.Seconds)));

    public static readonly (double Seconds, string Title, string Caption, int Scene)[] KeyMoments =
    [
        (31, "The one-sentence thesis", "The host holds up a single kernel: everything that follows comes from the water trapped inside it.", 0),
        (118, "Inside the hull", "A cross-section shows the hard pericarp shell sealing in moist, starchy endosperm.", 1),
        (226, "Pressure builds to 9 bar", "A pressure gauge animation climbs as the water turns to steam inside the sealed hull.", 2),
        (311, "180 °C, the magic number", "The thermal camera turns red: the hull gives way at about 180 °C, almost every time.", 3),
        (402, "2,900 frames per second", "The kernel flips like a gymnast as the starch foam erupts out of the cracked hull.", 4),
        (468, "The leg kick", "A 'leg' of expanding starch hits the pan and launches the kernel into the air.", 4),
        (575, "It's the steam, not the crack", "Audio sync proves the pop is released steam, not the shell breaking.", 6),
        (702, "Unpopped kernels explained", "Duds have cracked hulls that let the steam leak out early, so the pressure never builds.", 5)
    ];

    public static readonly Evidence Sample = new(
        [.. KeyMoments.Select(m => new TranscriptSegment(m.Seconds, m.Seconds + 12, m.Caption))],
        [.. Timeline.Select((t, i) => new FrameRecord($"frame-{i}", "", t.Seconds, i % 3 == 0 ? "demo close-up" : null))],
        [], [], 754) { TranscriptKind = "Demo · English" };

    public static WatchResult Result(string? question, TimeSpan elapsed) => new()
    {
        Verdict = "Twelve minutes of slow-motion popcorn that somehow made me care about starch. Worth it.",
        Rating = 8.5,
        TlDr = "Popcorn pops because water trapped inside the hull turns to steam and builds about 9 bar of pressure until the hull fails at roughly 180 °C.",
        Summary = """
            A playful, well-shot explainer that films popping kernels at 2,900 fps and checks the physics with a thermal camera and a pressure model (2:06).

            - The hull (pericarp) is a sealed pressure vessel around moist starch (1:58)
            - Heating turns the trapped water into steam; pressure climbs to about 9 bar (3:46)
            - The hull fails at about 180 °C almost every time, so popping is predictable (5:11)
            - The starch foams and sets instantly into the fluffy flake (6:42)
            - A "leg" of expanding starch kicks the pan and launches the kernel (7:48)
            - The pop sound comes from released steam, not the cracking shell (9:35)
            - Duds leak steam through damaged hulls and never reach the pressure (11:42)
            """,
        Takeaways =
        [
            "Popping is a pressure-vessel failure at about 180 °C, not random luck.",
            "Moisture is everything: kernels that dried out (below about 14% water) pop poorly.",
            "The sound is steam escaping, which is why it lines up with the jump, not the crack.",
            "Store popcorn airtight; cracked hulls are the main cause of unpopped kernels."
        ],
        Question = question,
        Answer = question is null ? null : $"""
            This is the demo, so I didn't really watch anything for *"{question}"*, but here's the shape of a real answer:

            - I'd lead with the direct answer, grounded in what the video says (5:11)
            - Then quote the moment that proves it, with a timestamp you can click (9:35)
            - And I'd tell you plainly when the video doesn't cover your question.

            Run me on a real link to get the real thing.
            """,
        Confidence = question is null ? null : "medium",
        Moments = [.. KeyMoments.Select(m => new KeyMoment(m.Seconds, m.Title, m.Caption) { Image = Paint(m.Scene, m.Seconds) })],
        Video = Video,
        Evidence = Sample,
        Stats = EvidenceStats.Measure(Sample, Video, new(), Timeline.Select(t => t.Seconds), passes: 2),
        Source = Source,
        Model = "gpt-6.3-astra",
        ReasoningEffort = "xhigh",
        Elapsed = elapsed
    };

    public static RgbImage Thumbnail() => Paint(4, 400, title: true);

    // Seven painted "scenes": kernel, cross-section, pressure, heat, slow-mo pop, duds, sound.
    public static RgbImage Paint(int scene, double seconds, bool title = false)
    {
        const int columns = 240, rows = 68;
        var surface = new PixelSurface(columns, rows);
        var sketch = new Sketch(surface);
        var w = surface.Width;
        var h = surface.Height;
        var hue = scene / 7f;
        var top = Mix(new Vector3(0.10f, 0.08f, 0.22f), new Vector3(0.05f, 0.18f, 0.24f), hue);
        var bottom = Mix(new Vector3(0.45f, 0.12f, 0.20f), new Vector3(0.95f, 0.55f, 0.18f), hue);
        for (var y = 0; y < h; y++)
        {
            var row = Vector3.Lerp(top, bottom, y / (float)h);
            for (var x = 0; x < w; x++)
                surface.Pixels[y * w + x] = row * (0.85f + 0.15f * MathF.Sin(x * 0.01f + (float)seconds * 0.01f));
        }
        var cx = w * 0.5f;
        var cy = h * 0.52f;
        var kernel = new Vector3(1f, 0.78f, 0.3f);
        var foam = new Vector3(1f, 0.96f, 0.86f);
        switch (scene)
        {
            case 0:
                sketch.Ellipse(cx, cy, 70, 90, kernel);
                sketch.Ellipse(cx - 18, cy - 30, 18, 26, Vector3.One, 0.35f);
                break;
            case 1:
                sketch.Ellipse(cx, cy, 160, 120, new Vector3(0.75f, 0.42f, 0.12f));
                sketch.Ellipse(cx, cy, 140, 102, new Vector3(0.98f, 0.92f, 0.78f));
                for (var i = 0; i < 40; i++)
                    sketch.Circle(cx + MathF.Cos(i * 2.4f) * 100 * (i % 7) / 7f, cy + MathF.Sin(i * 2.4f) * 70 * (i % 7) / 7f, 6, new Vector3(0.4f, 0.65f, 1f), 0.7f);
                break;
            case 2:
                sketch.Ring(cx, cy, 120, 14, new Vector3(0.9f, 0.9f, 0.95f));
                sketch.Capsule(cx, cy, cx + 90 * MathF.Cos(-0.4f), cy + 90 * MathF.Sin(-0.4f), 7, new Vector3(1f, 0.3f, 0.3f));
                sketch.Circle(cx, cy, 16, new Vector3(0.2f, 0.2f, 0.25f));
                break;
            case 3:
                for (var r = 0; r < 6; r++)
                    sketch.Circle(cx, cy, 150 - r * 24, Mix(new Vector3(0.2f, 0f, 0.4f), new Vector3(1f, 0.95f, 0.3f), r / 5f));
                break;
            case 4:
                sketch.Ellipse(cx - 40, cy + 30, 60, 50, kernel);
                for (var i = 0; i < 9; i++)
                    sketch.Circle(cx + 30 + MathF.Cos(i * 0.9f) * 70, cy - 20 + MathF.Sin(i * 0.9f) * 60, 46, foam);
                break;
            case 5:
                for (var i = 0; i < 5; i++)
                    sketch.Ellipse(80 + i * 85, cy + 40, 28, 36, new Vector3(0.7f, 0.45f, 0.15f));
                sketch.Capsule(150, cy - 80, 330, cy - 80, 4, new Vector3(1f, 0.3f, 0.3f));
                break;
            default:
                for (var i = 0; i < 9; i++)
                    sketch.Capsule(cx - 160 + i * 40, cy + 60, cx - 160 + i * 40, cy + 60 - (40 + 90 * MathF.Abs(MathF.Sin(i * 1.3f + (float)seconds))), 9,
                        Mix(new Vector3(0.3f, 0.9f, 0.8f), new Vector3(0.7f, 0.5f, 1f), i / 8f));
                break;
        }
        if (title)
        {
            sketch.RoundRect(20, h - 120, w - 20, h - 24, 10, new Vector3(0.05f, 0.05f, 0.08f), 0.75f);
            for (var i = 0; i < 3; i++)
                sketch.RoundRect(44, h - 104 + i * 26, w - 44 - i * 120, h - 90 + i * 26, 6, i == 0 ? new Vector3(1f, 0.85f, 0.3f) : Vector3.One, 0.9f);
        }
        var pixels = new byte[w * h * 3];
        for (var i = 0; i < surface.Pixels.Length; i++)
        {
            var color = Vector3.Clamp(surface.Pixels[i], Vector3.Zero, Vector3.One) * 255;
            pixels[i * 3] = (byte)color.X;
            pixels[i * 3 + 1] = (byte)color.Y;
            pixels[i * 3 + 2] = (byte)color.Z;
        }
        return new RgbImage(w, h, pixels);
    }

    private static Vector3 Mix(Vector3 a, Vector3 b, float t) => Vector3.Lerp(a, b, Math.Clamp(t, 0, 1));
}

internal sealed class DemoPipeline(WatchRequest request) : IWatchPipeline
{
    public async Task RunAsync(ChannelWriter<WatchEvent> events, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        try
        {
            async Task Step(double seconds, params WatchEvent[] items)
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken);
                foreach (var item in items) events.TryWrite(item);
            }
            await Step(0.2, new StageEvent(StageId.Summon, StageStatus.Active, "waking up Zakira.Replay"),
                new LogEvent($"dotnet dnx {request.Replay.Package} --yes -- analyze (demo) --output-format json --verbose --sheet"));
            await Step(0.9, new LogEvent("Run directory: (demo)"), new StageEvent(StageId.Summon, StageStatus.Done),
                new StageEvent(StageId.Probe, StageStatus.Active, "asking yt-dlp what this is"),
                new VideoInfoEvent(DemoData.Video with { Views = null, Likes = null, Description = null }));
            await Step(0.6, new ThumbnailEvent(DemoData.Thumbnail()), new LogEvent("Resolving metadata with yt-dlp..."));
            await Step(1.4, new VideoInfoEvent(DemoData.Video), new StageEvent(StageId.Probe, StageStatus.Done),
                new StageEvent(StageId.Captions, StageStatus.Active, "looking for captions"), new LogEvent("Looking for existing subtitles/captions..."));
            await Step(1.0, new StageEvent(StageId.Captions, StageStatus.Done), new StageEvent(StageId.Media, StageStatus.Active, "finding the actual video stream"),
                new LogEvent("Resolving direct media URL for ffmpeg..."));
            await Step(0.9, new StageEvent(StageId.Media, StageStatus.Done), new StageEvent(StageId.Audio, StageStatus.Skipped),
                new StageEvent(StageId.Transcribe, StageStatus.Skipped), new StageEvent(StageId.Frames, StageStatus.Active, "grabbing 12 frames"),
                new LogEvent("Extracting 12 frame(s) with ffmpeg..."));
            foreach (var (seconds, image) in DemoData.BaselineFrames())
                await Step(0.3, new FrameEvent(seconds, $"demo-{seconds}.jpg", image, false));
            await Step(0.4, new StageEvent(StageId.Frames, StageStatus.Done), new StageEvent(StageId.Evidence, StageStatus.Active, "laying out the contact sheet"),
                new LogEvent("Rendering contact sheet 1/1 (12 frame(s), 6x2) -> sheet.jpg"));
            await Step(0.8, new StageEvent(StageId.Evidence, StageStatus.Done), new StageEvent(StageId.Think, StageStatus.Active, "gpt-6.3-astra is picking the juiciest moments"));
            string[] thoughts =
            [
                "Mapping the chapters against the transcript to find the turning points",
                "The thermal camera shot at 5:11 is the clearest visual proof",
                "Checking whether the pop sound is explained before or after the slow motion",
                "Picking eight moments that cover the whole arc without repeating"
            ];
            foreach (var thought in thoughts)
                await Step(0.9, new AgentEvent(thought, Thinking: true));
            await Step(0.5, new AgentEvent("gpt-6.3-astra: 18,204 tokens in, 412 out (1,880 reasoning)"),
                new StageEvent(StageId.Think, StageStatus.Done, "8 moments picked"), new StageEvent(StageId.Snap, StageStatus.Active, "snapping 8 frames"));
            foreach (var moment in DemoData.KeyMoments)
                await Step(0.22, new FrameEvent(moment.Seconds, $"demo-moment-{moment.Seconds}.jpg", DemoData.Paint(moment.Scene, moment.Seconds), true));
            await Step(0.3, new StageEvent(StageId.Snap, StageStatus.Done, "8 frames in the can"), new StageEvent(StageId.Verdict, StageStatus.Active, "writing the verdict"));
            foreach (var thought in new[] { "Drafting a TL;DW that fits in one breath", "Deciding how sassy the verdict can be (very)" })
                await Step(1.0, new AgentEvent(thought, Thinking: true));
            await Step(0.8, new AgentEvent("drafting... 1,800 characters so far"), new StageEvent(StageId.Verdict, StageStatus.Done, "rated 8.5/10"));
            var result = DemoData.Result(request.Question, DateTime.UtcNow - started) with { Settings = request.Settings };
            if (request.OutputPath is not null) result = result with { ReportPath = await ReportWriter.SaveAsync(result, request.OutputPath, cancellationToken) };
            await Step(0.3, new CompletedEvent(result));
        }
        catch (OperationCanceledException)
        {
            events.TryWrite(new FailedEvent("Cancelled. I stopped watching."));
        }
        finally
        {
            events.TryComplete();
        }
    }
}
