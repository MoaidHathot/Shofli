using System.Text.Json;
using Shofli.Imaging;
using Shofli.Rendering;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class SceneTests
{
    public static TheoryData<string, int, int> Sizes()
    {
        var data = new TheoryData<string, int, int>();
        foreach (var scene in new[] { "intake", "watching", "results", "failed" })
        foreach (var (width, height) in new[] { (132, 42), (120, 40), (100, 30), (80, 24), (72, 22), (40, 16) })
            data.Add(scene, width, height);
        return data;
    }

    private static string Render(string scene, int width, int height, bool ascii = false, ColorMode colors = ColorMode.TrueColor, string? theme = null)
    {
        var ui = new ShofliUi(new UiOptions("1.2.3") { Theme = Palettes.IndexOf(theme) }, new DemoWatchService());
        var screen = scene switch { "watching" => Screen.Watching, "results" => Screen.Results, "failed" => Screen.Failed, _ => Screen.Intake };
        return ui.Snapshot(screen, width, height, 9, colors, ascii);
    }

    private static string Plain(string ansi) => System.Text.RegularExpressions.Regex.Replace(ansi, "\x1b\\[[0-9;?]*[A-Za-z]|\x1b\\]8;;[^\x1b]*\x1b\\\\", "");

    [Theory]
    [MemberData(nameof(Sizes))]
    public void EveryScreenRendersAtEverySize(string scene, int width, int height)
    {
        var plain = Plain(Render(scene, width, height));
        var lines = plain.Split("\r\n", StringSplitOptions.None).Where(line => line.Length > 0).ToList();
        Assert.Equal(height, lines.Count);
    }

    [Fact]
    public void VerdictReflowsOnResizeWithoutLosingSelectionOrHidingTheEndOfTheReport()
    {
        var watch = new WatchView { Source = DemoData.Source };
        var result = DemoData.Result(null, TimeSpan.Zero) with { Summary = string.Join('\n', Enumerable.Repeat("One more chapter", 60)) };
        watch.Apply(new CompletedEvent(result), 0);
        var state = new UiState { Watch = watch, SelectedMoment = 5 };
        var ctx = new SceneContext { State = state, Avatar = new(), Confetti = new(), Version = "test", Snapshot = true, Protocol = ImageProtocol.Sixel };
        Canvas RenderAt(int columns, int rows)
        {
            var canvas = new Canvas(columns, rows);
            ResultScene.Render(canvas, ctx);
            Assert.Equal(5, state.SelectedMoment);
            Assert.All(canvas.Images, image =>
            {
                Assert.True(canvas.Bounds.Contains(image.X, image.Y));
                Assert.True(canvas.Bounds.Contains(image.X + image.Columns - 1, image.Y + image.Rows - 1));
            });
            return canvas;
        }

        var normal = RenderAt(132, 42);
        var frameBounds = Assert.Single(normal.Hotspots, h => h.Id == "frame").Area;
        var frame = Assert.Single(normal.Images, image => image.Bounds == frameBounds);
        var oldScroll = state.MaxScroll;
        state.Scroll = oldScroll;
        var wide = RenderAt(266, 69);
        Assert.True(state.MaxScroll < oldScroll);
        Assert.Equal(state.MaxScroll, state.Scroll);
        var picture = Assert.Single(wide.Hotspots, h => h.Id == "frame").Area;
        Assert.True(picture.Width >= 2 * frame.Columns && picture.Height >= 2 * frame.Rows);
        var jumps = wide.Hotspots.Where(h => h.Id == "moment" && h.Area.X >= picture.Right).ToArray();
        Assert.Equal(result.Moments.Count, jumps.Length);
        foreach (var target in jumps)
        {
            Assert.Equal("moment", wide.HitTest(target.Area.X + 1, target.Area.Y, out var index));
            Assert.Equal(target.Index, index);
        }

        var tall = RenderAt(72, 68);
        Assert.True(Assert.Single(tall.Hotspots, h => h.Id == "text").Area.Bottom <= Assert.Single(tall.Images).Y);
        var narrow = RenderAt(80, 24);
        Assert.Contains(narrow.Hotspots, h => h.Id == "tab-text");
        state.MomentsFocused = false;
        var tab = Assert.Single(RenderAt(80, 24).Hotspots, h => h.Id == "tab-moments");
        Assert.Equal("tab-moments", RenderAt(80, 24).HitTest(tab.Area.X, tab.Area.Y, out _));
    }

    [Theory]
    [InlineData(90, 160, 9, 21)]
    [InlineData(160, 90, 12, 18)]
    [InlineData(160, 90, 20, 40)]
    public void LargeImagesFitInPixelsForDifferentTerminalFonts(int width, int height, int cellWidth, int cellHeight)
    {
        var ctx = new SceneContext
        {
            State = new(), Avatar = new(), Confetti = new(), Version = "test", Protocol = ImageProtocol.Sixel,
            ImagePixels = new CellPixels(cellWidth, cellHeight)
        };
        var image = new RgbImage(width, height, new byte[width * height * 3]);
        var area = new Rect(5, 7, 260, 70);
        var frame = ctx.FitImage(area, image);
        Assert.Equal(frame, frame.Intersect(area));
        Assert.InRange(frame.Width * cellWidth, 1, ImageGeometry.SixelLimit);
        Assert.InRange(frame.Height * cellHeight, 1, ImageGeometry.SixelLimit);
        Assert.InRange(Math.Abs(frame.Height * cellHeight - (double)frame.Width * cellWidth * height / width), 0, cellHeight);
    }

    [Theory]
    [InlineData("intake", "GO WATCH IT")]
    [InlineData("watching", "The Physics of Popcorn")]
    [InlineData("results", "KEY MOMENTS")]
    [InlineData("failed", "Press R to retry")]
    public void ShowsTheEssentialsInADefaultTerminal(string scene, string text) =>
        Assert.Contains(text, Plain(Render(scene, 120, 40)));

    [Theory]
    [InlineData("intake")]
    [InlineData("watching")]
    [InlineData("results")]
    [InlineData("failed")]
    public void AsciiModeUsesPortableDecorationAndPreservesContent(string scene)
    {
        var plain = Plain(Render(scene, 132, 42, ascii: true));
        Assert.DoesNotContain(plain, ch => ch is >= '\u2500' and <= '\u259f' or >= '\u2800' and <= '\u28ff' or '▶' or '◀' or '•');
        if (scene is "watching" or "results") Assert.Contains("180°C", plain);
    }

    [Fact]
    public void SixteenColorOutputUsesOnlyLegacyColorCodes()
    {
        var ansi = Render("results", 100, 30, colors: ColorMode.Ansi16);
        Assert.DoesNotContain("38;2;", ansi);
        Assert.DoesNotContain("48;5;", ansi);
    }

    [Theory]
    [InlineData("matinee")]
    [InlineData("popcorn")]
    [InlineData("synthwave")]
    [InlineData("noir")]
    public void EveryThemeRenders(string theme)
    {
        var plain = Plain(Render("results", 132, 42, theme: theme));
        Assert.Contains($" {theme.ToUpperInvariant()} ", plain);
        Assert.Contains("KEY MOMENTS", plain);
    }
}

public sealed class WriterTests
{
    private static Canvas Canvas(int width = 20, int height = 4)
    {
        var canvas = new Canvas(width, height);
        canvas.Clear(Rgb.Hex(0x101010));
        return canvas;
    }

    [Fact]
    public void AnUnchangedFrameWritesNothing()
    {
        var writer = new AnsiWriter(ColorMode.TrueColor);
        var canvas = Canvas();
        canvas.Text(1, 1, "popcorn", Rgb.Hex(0xFFD36E));
        Assert.NotEmpty(writer.Render(canvas));
        Assert.Empty(writer.Render(canvas));
    }

    [Fact]
    public void OnlyChangedCellsAreRewritten()
    {
        var writer = new AnsiWriter(ColorMode.TrueColor);
        var canvas = Canvas();
        canvas.Text(1, 1, "popcorn", Rgb.Hex(0xFFD36E));
        writer.Render(canvas);
        canvas.Text(1, 1, "popcorm", Rgb.Hex(0xFFD36E));
        var update = writer.Render(canvas);
        Assert.Contains("\x1b[2;8H", update);
        Assert.Contains("m", update);
        Assert.DoesNotContain("popco", update);
    }

    [Fact]
    public void NativeImagesAreSentOnceAndTheirCellsAreProtected()
    {
        var writer = new AnsiWriter(ColorMode.TrueColor) { ImagePixels = new CellPixels(4, 8) };
        var image = DemoData.Paint(0, 1);
        var canvas = Canvas();
        canvas.Images.Add(new ImagePlacement(2, 1, 6, 2, image));
        var first = writer.Render(canvas);
        Assert.Contains("\x1bP0;1;0q\"1;1;24;16", first);
        // The same placement next frame: no image, and text under it is left alone.
        canvas.Set(3, 1, 'X', Rgb.Hex(0xFFFFFF));
        var second = writer.Render(canvas);
        Assert.DoesNotContain("\x1bP", second);
        Assert.DoesNotContain("X", second);
    }

    [Fact]
    public void RemovingAnImageRepaintsItsCells()
    {
        var writer = new AnsiWriter(ColorMode.TrueColor) { ImagePixels = new CellPixels(4, 8) };
        var canvas = Canvas();
        canvas.Images.Add(new ImagePlacement(2, 1, 6, 2, DemoData.Paint(1, 1)));
        writer.Render(canvas);
        canvas.Images.Clear();
        Assert.Contains("\x1b[2;3H", writer.Render(canvas));
    }

    [Fact]
    public void SyncedUpdatesWrapEachFrame()
    {
        var writer = new AnsiWriter(ColorMode.TrueColor, synchronizedUpdates: true);
        var canvas = Canvas();
        var frame = writer.Render(canvas);
        Assert.StartsWith(AnsiWriter.BeginFrame, frame);
        Assert.EndsWith(AnsiWriter.EndFrame, frame);
    }

    [Fact]
    public void HyperlinksAreClosed()
    {
        var writer = new AnsiWriter(ColorMode.TrueColor, hyperlinks: true);
        var canvas = Canvas();
        canvas.Text(0, 0, "2:15", Rgb.Hex(0xFFFFFF), link: "https://youtu.be/x?t=135");
        var frame = writer.Render(canvas);
        Assert.Contains("\x1b]8;;https://youtu.be/x?t=135\x1b\\", frame);
        Assert.Contains("\x1b]8;;\x1b\\", frame);
    }
}

public sealed class SixelTests
{
    [Fact]
    public void EncodesRasterPaletteAndTerminator()
    {
        var encoded = new SixelEncoder().Encode(DemoData.Paint(3, 1), 64, 36, Rgb.Hex(0x101010));
        Assert.StartsWith("\x1bP0;1;0q\"1;1;64;36", encoded);
        Assert.Contains("#0;2;6;6;6", encoded);
        Assert.EndsWith("\x1b\\", encoded);
        Assert.Equal(5, encoded.Count(ch => ch == '-'));
    }

    [Fact]
    public void ReusesEncodings()
    {
        var encoder = new SixelEncoder();
        var image = DemoData.Paint(2, 1);
        Assert.Same(encoder.Encode(image, 40, 24, default), encoder.Encode(image, 40, 24, default));
    }

    [Fact]
    public void CoverCropsToTheTargetAspectWithoutDistortion()
    {
        var wide = new RgbImage(400, 100, new byte[400 * 100 * 3]);
        var square = wide.Cover(50, 50);
        Assert.Equal(50, square.Width);
        Assert.Equal(50, square.Height);
    }

    [Fact]
    public void ComposesALabeledMomentsSheet()
    {
        var cells = Enumerable.Range(0, 7).Select(i => (DemoData.Paint(i, i), $"#{i + 1} 0:{i:00}")).ToList();
        var sheet = ImageComposer.Grid(cells, 160, 90);
        Assert.Equal(3 * 160 + 4 * 6, sheet.Width);
        Assert.Equal(3 * 90 + 4 * 6, sheet.Height);
        var path = Path.Combine(Path.GetTempPath(), $"shofli-sheet-{Guid.NewGuid():N}.jpg");
        try
        {
            ImageComposer.SaveJpeg(sheet, path);
            Assert.NotNull(StbImage.TryDecode(File.ReadAllBytes(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public sealed class ReportTests
{
    [Fact]
    public void MarkdownLinksEveryMomentToItsTimestamp()
    {
        var markdown = ReportWriter.Markdown(DemoData.Result("Why does it pop?", TimeSpan.FromSeconds(74)));
        Assert.Contains("## You asked", markdown);
        Assert.Contains("> Why does it pop?", markdown);
        Assert.Contains("(https://www.youtube.com/watch?v=Sh0fl1Demo0&t=311s)", markdown);
        Assert.Contains("## Key moments", markdown);
    }

    [Fact]
    public void JsonIsMachineReadable()
    {
        using var json = JsonDocument.Parse(ReportWriter.Json(DemoData.Result(null, TimeSpan.FromSeconds(5))));
        Assert.Equal(8.5, json.RootElement.GetProperty("rating").GetDouble());
        Assert.Equal(8, json.RootElement.GetProperty("moments").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("answer").ValueKind);
    }

    [Fact]
    public void MarkdownViewTurnsTimestampsIntoLinks()
    {
        var lines = Markdown.Layout("- **Pressure** builds to 9 bar (3:46)", 60, Palettes.Default, seconds => $"https://t/{seconds}");
        var spans = lines.SelectMany(line => line.Spans).ToList();
        Assert.Contains(spans, span => span.Text == "3:46" && span.Link == "https://t/226");
        Assert.Contains(spans, span => span.Text == "Pressure" && span.Style.HasFlag(CellStyle.Bold));
        Assert.Equal("• ", spans[0].Text);
    }

    [Fact]
    public void RemoteTextCannotInjectEscapes()
    {
        var watch = new WatchView { Source = DemoData.Source };
        watch.Apply(new VideoInfoEvent(new VideoInfo { Title = "Evil\x1b[2J\x1b]52;c;cHduZWQ=\x07Title", Tags = ["\x1b[31mred"] }), 0);
        var title = watch.Video.Title;
        Assert.NotNull(title);
        Assert.DoesNotContain('\x1b', title);
        Assert.DoesNotContain('\x07', title);
        Assert.DoesNotContain('\x1b', watch.Video.Tags[0]);
    }

    [Fact]
    public void ProgressOnlyMovesForward()
    {
        var watch = new WatchView { Source = DemoData.Source };
        var last = 0.0;
        foreach (var stage in watch.Stages.Select(s => s.Id))
        {
            watch.Apply(new StageEvent(stage, StageStatus.Active), 1);
            Assert.True(watch.Progress >= last);
            last = watch.Progress;
            watch.Apply(new StageEvent(stage, StageStatus.Done), 2);
            Assert.True(watch.Progress >= last);
            last = watch.Progress;
        }
        Assert.Equal(1, last, 3);
    }
}
