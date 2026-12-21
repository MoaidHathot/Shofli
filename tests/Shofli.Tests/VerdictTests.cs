using System.Text.RegularExpressions;
using Shofli.Rendering;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class VerdictTests
{
    [Theory]
    [InlineData(ColorMode.Ansi16)]
    [InlineData(ColorMode.Ansi256)]
    [InlineData(ColorMode.TrueColor)]
    [InlineData(ColorMode.None)]
    public void ScrollbackHonorsTheFinalPaletteIncludingTheBadge(ColorMode mode)
    {
        var result = DemoData.Result("café 180°C", TimeSpan.Zero) with { ReportPath = "notes\x1b[2J.md" };
        var display = new TerminalCapabilities(mode, true, false, true, false);
        string Summary(bool redirected)
        {
            using var text = new StringWriter();
            ShofliApp.WriteSummary(text, result, display, Themes.Popcorn, redirected);
            return text.ToString();
        }
        var plain = Summary(true);
        Assert.DoesNotContain('\x1b', plain);
        Assert.Contains("[SHOFLI]", plain);
        Assert.Contains("café 180°C", plain);
        var output = Summary(false);
        if (mode == ColorMode.None) { Assert.Equal(plain, output); return; }
        var visible = Regex.Replace(output, "\x1b\\[[0-9;]+m", "");
        Assert.Equal(plain, visible.Replace(" SHOFLI ", "[SHOFLI]"));
        Assert.Contains("\x1b[1m", output, StringComparison.Ordinal);
        if (mode == ColorMode.Ansi16)
        {
            Assert.DoesNotContain("38;", output, StringComparison.Ordinal);
            Assert.DoesNotContain("48;", output, StringComparison.Ordinal);
            Assert.Matches("\x1b\\[(?:3[0-7]|9[0-7])m\x1b\\[(?:4[0-7]|10[0-7])m SHOFLI ", output);
        }
        else if (mode == ColorMode.Ansi256)
        {
            Assert.DoesNotContain("38;2;", output, StringComparison.Ordinal);
            Assert.DoesNotContain("48;2;", output, StringComparison.Ordinal);
            Assert.Matches("\x1b\\[38;5;[0-9]+m\x1b\\[48;5;[0-9]+m SHOFLI ", output);
        }
        else Assert.Contains("\x1b[48;2;255;211;110m SHOFLI ", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(132, 42, 9, 21, 26, 10)]
    [InlineData(269, 70, 9, 21, 36, 14)]
    [InlineData(266, 69, 20, 40, 36, 14)]
    public async Task PortraitUsesPhysicalPixelsAndSurvivesRedraws(int width, int height, int dx, int dy, int columns, int rows)
    {
        await using var ui = new ShofliUi(new UiOptions("test"), new DemoWatchService());
        ui.Snapshot(Screen.Results, width, height, 9, ColorMode.None, false);
        var writer = new AnsiWriter { ImagePixels = new(dx, dy) };
        Canvas Frame() => ui.Render(width, height, ImageProtocol.Sixel, true, writer.ImagePixels);
        var c = Frame();
        var portrait = Assert.Single(c.Images, i => i.Y < 8);
        Assert.Equal((columns, rows), (portrait.Columns, portrait.Rows));
        Assert.Equal((columns * dx, rows * dy), (portrait.Image.Width, portrait.Image.Height));
        var body = Assert.Single(c.Hotspots, h => h.Id == "text").Area;
        Assert.True(portrait.Bounds.Bottom < body.Y);
        Assert.Contains("KEY MOMENTS", c.ToPlainText());
        if (width >= 266)
        {
            Assert.Contains("JUMP TO", c.ToPlainText());
            Assert.True(body.Height >= 39);
        }
        writer.Render(c);
        ui.BeginTurn(25);
        c = Frame();
        Assert.Same(portrait.Image, Assert.Single(c.Images, i => i.Y < 8).Image);
        writer.Render(c);
        Assert.Equal(0, writer.Stats.ImagesSent);
        ui.Handle(new KeyInput(ConsoleKey.T));
        Assert.NotSame(portrait.Image, Assert.Single(Frame().Images, i => i.Y < 8).Image);
        writer.ImagePixels = new(11, 23);
        var resized = Assert.Single(Frame().Images, i => i.Y < 8);
        Assert.Equal((columns * 11, rows * 23), (resized.Image.Width, resized.Image.Height));
        Assert.Empty(ui.Render(width, height, null, true).Images);
    }

    [Fact]
    public async Task MomentNavigationSendsTheNewPhotoBeforeTheNextAnimationPose()
    {
        await using var ui = new ShofliUi(new UiOptions("test"), new DemoWatchService());
        ui.Snapshot(Screen.Results, 132, 42, 9, ColorMode.None, false);
        var writer = new AnsiWriter { ImagePixels = new(9, 21) };
        Canvas Render(double now, bool next = false)
        {
            ui.BeginTurn(now);
            if (next) ui.Handle(new KeyInput(ConsoleKey.RightArrow));
            var c = ui.Render(132, 42, ImageProtocol.Sixel, false, writer.ImagePixels);
            writer.Render(c);
            return c;
        }
        var avatar = Assert.Single(Render(12).Images, i => i.Y < 8).Image;
        var moved = Render(13, next: true);
        Assert.Equal(1, writer.Stats.ImagesSent);
        Assert.Same(avatar, Assert.Single(moved.Images, i => i.Y < 8).Image);
        Assert.Contains("Inside the hull", moved.ToPlainText());
        Assert.Same(avatar, Assert.Single(Render(13.10).Images, i => i.Y < 8).Image);
        Assert.Equal(0, writer.Stats.ImagesSent);
        Assert.Same(avatar, Assert.Single(Render(13.15, next: true).Images, i => i.Y < 8).Image);
        Assert.Equal(1, writer.Stats.ImagesSent);
        Assert.NotSame(avatar, Assert.Single(Render(13.41).Images, i => i.Y < 8).Image);
        Assert.Equal(1, writer.Stats.ImagesSent);
    }

    [Fact]
    public void NativeMotionIsPacedIndependentlyAndAsciiFallsBackToCells()
    {
        var avatar = new Avatar();
        avatar.SetMood(Mood.Done, 0);
        var scene = new SceneContext { Avatar = avatar, State = new(), Confetti = new(), Version = "test",
            Protocol = ImageProtocol.Sixel, ImagePixels = new(9, 21) };
        var c = new Canvas(26, 10);
        var writer = new AnsiWriter { ImagePixels = scene.ImagePixels };
        int[] sends = [0, 0];
        for (int frame = 0; frame < 120; frame++)
        {
            c.Clear(scene.Paper);
            scene.Time = frame / 60d;
            avatar.Draw(c, c.Bounds, scene);
            writer.Render(c);
            sends[frame / 60] += writer.Stats.ImagesSent;
        }
        // Both the sunglasses drop and the settled pose should move smoothly.
        Assert.All(sends, count => Assert.InRange(count, 10, 12));
        var last = Assert.Single(c.Images).Image;
        c.Clear(scene.Paper);
        scene.Time += 2.6;
        avatar.Draw(c, c.Bounds, scene);
        Assert.Same(last, Assert.Single(c.Images).Image);
        Assert.Empty(writer.Render(c));
        c.Clear(scene.Paper);
        c.Ascii = c.AsciiDecorationsOnly = true;
        avatar.Draw(c, c.Bounds, scene);
        Assert.Empty(c.Images);
        Assert.NotEmpty(c.ToPlainText().Trim());
        Assert.All(c.Cells, cell => Assert.True(cell.Glyph < 128));
        Assert.DoesNotContain("\x1bP", writer.Render(c), StringComparison.Ordinal);
    }
}
