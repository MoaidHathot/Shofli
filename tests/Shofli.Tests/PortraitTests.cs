using Shofli.Ui;

namespace Shofli.Tests;

public sealed class PortraitTests
{
    [Theory]
    [InlineData("Intake")]
    [InlineData("Watching")]
    [InlineData("Results")]
    [InlineData("Failed")]
    public async Task NativeMascotUsesPhysicalPixelsOnEveryCard(string name)
    {
        await using var ui = new ShofliUi(new UiOptions("test"), new DemoWatchService());
        ui.Snapshot(Enum.Parse<Screen>(name), 269, 70, 9, ColorMode.None, false);
        var cell = new CellPixels(9, 21);
        var frame = ui.Render(269, 70, ImageProtocol.Sixel, true, cell);
        var mascot = frame.Images.OrderBy(i => i.X).First();
        Assert.True(mascot.X < 80 && mascot.Y < 20);
        Assert.Equal(mascot.Columns * cell.Width, mascot.Image.Width);
        Assert.Equal(mascot.Rows * cell.Height, mascot.Image.Height);
        var writer = new AnsiWriter { ImagePixels = cell };
        writer.Render(frame);
        ui.BeginTurn(12);
        writer.Render(ui.Render(269, 70, ImageProtocol.Sixel, true, cell));
        Assert.Equal(0, writer.Stats.ImagesSent);
        Assert.Empty(ui.Render(269, 70, null, true).Images);
    }

    [Fact]
    public async Task AskingPreservesVisibleNativeArtWithoutSendingItAgainOnInput()
    {
        const int width = 269, height = 70;
        var pixels = new CellPixels(9, 21);
        var writer = new AnsiWriter { ImagePixels = pixels };
        await using var ui = new ShofliUi(new UiOptions("test"), new DemoWatchService());
        ui.Snapshot(Screen.Results, width, height, 9, ColorMode.None, false);
        Canvas Draw() => ui.Render(width, height, ImageProtocol.Sixel, false, pixels);
        ui.BeginTurn(15);
        var original = Draw();
        var photos = original.Images.ToArray();
        var photo = original.Hotspots.Single(h => h.Id == "frame").Area;
        writer.Render(original);

        ui.Handle(new KeyInput(ConsoleKey.A));
        var ask = Draw();
        var dialog = new Rect((width - 108) / 2, 1, 108, height - 2);
        Assert.Contains("ASK SHOFLI", ask.ToPlainText());
        Assert.DoesNotContain(ask.Hotspots, h => h.Id is "moment" or "frame" or "text");
        Assert.All(ask.Images, i => Assert.True(i.Bounds.Intersect(dialog).IsEmpty));
        Assert.Contains(ask.Images, i => i.Bounds == photos.Single(p => p.Y < 8).Bounds);
        Assert.Contains(ask.Images, i => i.X == dialog.Right && i.Bounds.Right == photo.Right && i.Rows == photo.Height);
        Assert.All(photos.Where(i => i.X >= photo.Right), thumb => Assert.Contains(ask.Images, i => i.Bounds == thumb.Bounds));
        writer.Render(ask);
        Assert.Equal(ask.Images.Count, writer.Stats.ImagesSent);
        ui.BeginTurn(16);
        ui.Handle(new PasteInput("what was that?"));
        writer.Render(Draw());
        Assert.Equal(0, writer.Stats.ImagesSent);
        Assert.True(writer.Stats.BytesWritten > 0);
        Assert.Empty(ui.Render(80, 24, ImageProtocol.Sixel, false, pixels).Images);
        ui.Handle(new KeyInput(ConsoleKey.Escape));
        var restored = Draw();
        Assert.Contains(restored.Images, i => i.Bounds == photo);
        Assert.Contains(restored.Hotspots, h => h.Id == "frame");
    }

    [Fact]
    public void ModalSlicesKeepTheOriginalPixelOffsetsAndOnlyDarkenOnce()
    {
        var c = new Canvas(8, 6) { NativeImages = true };
        var pixels = new CellPixels(3, 5);
        var rgb = Enumerable.Range(0, 24 * 30).SelectMany(i => new byte[] { (byte)(i % 24 * 10), (byte)(i / 24 * 8), 128 }).ToArray();
        var img = new RgbImage(24, 30, rgb);
        var box = new Rect(2, 1, 4, 3);
        var backdrop = new ModalBackdrop();
        for (int turn = 0; turn < 2; turn++)
        {
            c.Clear(default);
            c.Image(c.Bounds, img);
            backdrop.Apply(c, box, pixels);
            for (int y = 0; y < c.Height; y++)
            for (int x = 0; x < c.Width; x++)
            {
                var covering = c.Images.Where(i => i.Contains(x, y));
                if (box.Contains(x, y)) { Assert.Empty(covering); continue; }
                var tile = Assert.Single(covering);
                var color = tile.Image.GetPixel((x - tile.X) * pixels.Width + 1, (y - tile.Y) * pixels.Height + 2);
                Assert.InRange(color.B, (byte)40, (byte)100);
                var expected = img.GetPixel(x * pixels.Width + 1, y * pixels.Height + 2).Scale(color.B / 128d);
                Assert.InRange(Math.Abs(color.R - expected.R), 0, 2);
                Assert.InRange(Math.Abs(color.G - expected.G), 0, 2);
            }
        }
    }
}
