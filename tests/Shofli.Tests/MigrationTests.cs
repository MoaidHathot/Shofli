using Shofli.Rendering;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class MigrationTests
{
    private static readonly KeyInput ShiftLeft = new(ConsoleKey.LeftArrow, Modifiers: ConsoleModifiers.Shift);

    [Theory]
    [InlineData("url")]
    [InlineData("question")]
    [InlineData("input")]
    public async Task PausedOwnerKeepsTheCaretInAllThreeCustomEditors(string id)
    {
        var parameters = new AppOptions { NoMotion = true };
        await using var ui = new ShofliUi(new UiOptions("test") { Display = parameters.Display, Parameters = parameters }, new DemoWatchService());
        ui.Start(TestContext.Current.CancellationToken);
        if (id == "question") ui.Handle(new KeyInput(ConsoleKey.Tab));
        if (id == "input")
        {
            ui.Handle(new KeyInput(ConsoleKey.F5));
            ui.Handle(new KeyInput(ConsoleKey.Tab));
            ui.Handle(new KeyInput(ConsoleKey.Tab));
            ui.Handle(new KeyInput(ConsoleKey.DownArrow)); // Output → Answer language
            ui.Handle(new KeyInput(ConsoleKey.Enter));
            ui.Handle(new KeyInput(ConsoleKey.U, Modifiers: ConsoleModifiers.Control));
        }
        ui.Handle(new PasteInput("abcdef"));
        ui.BeginTurn(.7); // the animated caret would be in its hidden phase
        for (int i = 0; i < 3; i++) ui.Handle(ShiftLeft);
        var c = ui.Render(132, 42, null, false);
        var box = Assert.Single(c.Hotspots, h => h.Id == id).Area;
        var caret = c[box.X + 5, box.Y + 2];
        Assert.Equal('d', caret.Glyph);
        Assert.Equal(ui.SelectedTheme.Primary, caret.Background);
        ui.Handle(new KeyInput(ConsoleKey.X, 'X', ConsoleModifiers.Shift));
        Assert.Contains("abcXdef", ui.Render(132, 42, null, false).ToPlainText());
    }

    [Theory]
    [InlineData(2048)]
    [InlineData(1000)]
    [InlineData(4096)]
    public void MovementOnlyFieldsNeverHideAReplacementSelection(int limit)
    {
        var editor = new Editor(limit);
        var field = editor.Input;
        var canvas = new Canvas(32, 1);
        var theme = Palettes.Default;
        void Place()
        {
            field.Set("abcdef");
            for (int i = 0; i < 3; i++) field.Handle(ShiftLeft, 0);
            Assert.Equal(0, field.SelectionLength);
            editor.Draw(canvas, canvas.Bounds, theme, cursor: true);
            Assert.Equal('d', canvas[3,0].Glyph);
            Assert.Equal(theme.Primary, canvas[3,0].Background);
            Assert.NotEqual(theme.Primary, canvas[4,0].Background);
        }
        Place();
        field.Handle(new KeyInput(ConsoleKey.X, 'X', ConsoleModifiers.Shift), 0);
        Assert.Equal("abcXdef", field.Text);
        Place();
        field.Insert("paste", 0);
        Assert.Equal("abcpastedef", field.Text);
        Place();
        field.Handle(new KeyInput(ConsoleKey.Backspace), 0);
        Assert.Equal("abdef", field.Text);
        Place();
        field.Handle(new KeyInput(ConsoleKey.Delete), 0);
        Assert.Equal("abcef", field.Text);
        field.Set("one two");
        field.Handle(ShiftLeft with { Modifiers = ConsoleModifiers.Control | ConsoleModifiers.Shift }, 0);
        Assert.Equal(4, field.Cursor);
        foreach (var key in new[] { ConsoleKey.Home, ConsoleKey.RightArrow, ConsoleKey.End })
        {
            field.Handle(ShiftLeft with { Key = key }, 0);
            Assert.Equal(0, field.SelectionLength);
        }
        Assert.Equal(field.Text.Length, field.Cursor);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RtlCaretAndClicksUseThePresentedWindowAfterResize(bool ascii)
    {
        var editor = new Editor();
        var text = "ב" + new string('ג',120) + "ד";
        var field = editor.Input;
        bool reversed = Bidi.Available;
        foreach (int cols in new[] { 48, 11 })
        {
            var c = new Canvas(cols, 1) { Ascii = ascii, AsciiDecorationsOnly = true };
            field.Set(text);
            field.Handle(new KeyInput(ConsoleKey.A, Modifiers: ConsoleModifiers.Control), 0);
            editor.Draw(c, c.Bounds, Palettes.Default, true);
            int first = reversed ? cols - 1 : 0;
            Assert.Equal('ב', c[first,0].Glyph);
            Assert.Equal(Palettes.Default.Primary, c[first,0].Background);
            Assert.DoesNotContain('ד', c.ToPlainText());
            editor.PlaceCursor(reversed ? 0 : cols - 1);
            Assert.Equal(cols - 1, field.Cursor);
            editor.PlaceCursor(first);
            Assert.Equal(0, field.Cursor);
            field.Insert("X", 1);
            Assert.Equal("X" + text, field.Text);
            field.Set(text);
            c.Clear(default);
            editor.Draw(c, c.Bounds, Palettes.Default, true);
            Assert.Equal('ד', c[reversed ? 1 : cols - 2,0].Glyph);
            Assert.Equal(Palettes.Default.Primary, c[reversed ? 0 : cols - 1,0].Background);
            editor.PlaceCursor(reversed ? 1 : cols - 2);
            Assert.Equal(text.Length - 1, field.Cursor);
            editor.PlaceCursor(reversed ? 0 : cols - 1);
            field.Insert("!", 2);
            Assert.Equal(text + "!", field.Text);
        }
    }

    [Fact]
    public void DrawingAsciiRetainsGraphemesNumbersAndTimestampLink()
    {
        var c = new Canvas(90, 1) { Ascii = true, AsciiDecorationsOnly = true, TextTransform = Bidi.ForTerminal };
        var editor = new Editor();
        editor.Input.Set("مرحبا 12:34 לא שָׁלוֹם لا café e\u0301 180°C 界🎬 https://example.org");
        editor.Draw(c, c.Bounds, Palettes.Default, true);
        foreach (var word in new[] { "12:34", "café", "e\u0301", "180°C", "界🎬", "https://example.org" }) Assert.Contains(word, c.ToPlainText());
        Assert.DoesNotContain('?', c.ToPlainText());
        Assert.Equal(2, c.Cells.Count(cell => cell.IsContinuation));
        c.Clear(default);
        var line = Assert.Single(Markdown.Layout("الوقت **5:11** café", c.Width, Palettes.Default, t => $"https://example.org/{t}"));
        line.Draw(c, 0, 0, c.Width);
        var linked = c.Cells.Where(cell => cell.Link == "https://example.org/311").ToArray();
        Assert.Equal("5:11", new string(linked.Select(cell => cell.Glyph).ToArray()));
        Assert.All(linked, cell => Assert.True(cell.Style.HasFlag(CellStyle.Bold)));
        var wrapped = Markdown.Layout(string.Concat(Enumerable.Repeat("界🎬", 7)), 9, Palettes.Default, null);
        Assert.Equal(string.Concat(Enumerable.Repeat("界🎬", 7)), string.Concat(wrapped.SelectMany(l => l.Spans).Select(s => s.Text)));
        Assert.All(wrapped, l => Assert.InRange(l.Spans.Sum(s => DisplayText.Width(s.Text)), 1, 9));
    }

    [Fact]
    public async Task SettingsToggleChromeWithoutChangingEditorContent()
    {
        const string text = "café 180°C 界 e\u0301 مرحبا 12:34";
        var parameters = new AppOptions { NoMotion = true, Ascii = true };
        await using var ui = new ShofliUi(new UiOptions("test") { Display = parameters.Display, Parameters = parameters, Question = text }, new DemoWatchService());
        foreach (bool ascii in new[] { true, false, true })
        {
            var frame = ui.Render(132, 42, ImageProtocol.Sixel, false);
            Assert.Equal(ascii, frame.Ascii);
            Assert.Contains("café 180°C 界 e\u0301", frame.ToPlainText());
            Assert.Contains("12:34", frame.ToPlainText());
            ui.Handle(new KeyInput(ConsoleKey.F5));
            for (int i = 0; i < 3; i++) ui.Handle(new KeyInput(ConsoleKey.Tab));
            var settings = ui.Render(80, 24, ImageProtocol.Sixel, false);
            Assert.Contains(ascii ? "Esc x" : "Esc ×", settings.ToPlainText());
            if (ascii) Assert.DoesNotContain('…', settings.ToPlainText());
            ui.Handle(new KeyInput(ConsoleKey.DownArrow));
            ui.Handle(new KeyInput(ConsoleKey.DownArrow));
            ui.Handle(new KeyInput(ConsoleKey.RightArrow));
            ui.Handle(new KeyInput(ConsoleKey.F5));
        }
    }

    [Fact]
    public async Task PausedNoticeExpiresOnItsDeadlineAndModelLoadingInvalidatesOnce()
    {
        var options = new AppOptions { NoMotion = true };
        await using var ui = new ShofliUi(new UiOptions("test") { Display = options.Display, Parameters = options }, new DemoWatchService());
        ui.Start(TestContext.Current.CancellationToken);
        var writer = new AnsiWriter();
        bool Turn(double elapsed, params InputEvent[] input)
        {
            var dirty = ui.BeginTurn(elapsed);
            foreach (var e in input) ui.Handle(e);
            dirty |= ui.EndTurn();
            if (!dirty && input.Length == 0) return false;
            return writer.RenderUtf8(ui.Render(132, 42, null, false)).Length > 0;
        }
        Assert.True(Turn(0));
        Assert.False(Turn(.1));
        Assert.True(Turn(1, new KeyInput(ConsoleKey.F6)));
        Assert.False(Turn(4.999));
        Assert.True(Turn(5));
        Assert.False(Turn(6));
        Assert.True(Turn(7, new KeyInput(ConsoleKey.Enter)));
        Assert.False(Turn(12.999));
        Assert.True(Turn(13));
        Assert.False(Turn(14));
    }

    [Fact]
    public async Task PaletteOrderKeysAndSettingsAgreeEvenWithMotionPaused()
    {
        var options = new AppOptions { NoMotion = true };
        await using var ui = new ShofliUi(new UiOptions("test") { Display = options.Display, Parameters = options }, new DemoWatchService());
        ui.Start(TestContext.Current.CancellationToken);
        var names = new[] { "MATINEE", "POPCORN", "SYNTHWAVE", "NOIR" };
        Assert.Equal(names, Palettes.All.Select(p => p.Name));
        foreach (bool settings in new[] { false, true })
        {
            if (settings)
            {
                ui.Handle(new KeyInput(ConsoleKey.F5));
                for (int i = 0; i < 3; i++) ui.Handle(new KeyInput(ConsoleKey.Tab));
            }
            for (int i = 1; i <= 4; i++)
            {
                ui.Handle(settings ? new KeyInput(ConsoleKey.RightArrow) : new KeyInput(ConsoleKey.T, Modifiers: ConsoleModifiers.Control));
                var target = Palettes.All[i % 4];
                Assert.Equal(target, ui.SelectedTheme);
                var c = ui.Render(132, 42, null, false);
                Assert.Contains(target.Name, c.ToPlainText());
                Assert.Contains(c.Cells, cell => cell.Foreground == target.Primary || cell.Background == target.Primary);
            }
        }
        var state = new UiState();
        state.NextTheme();
        Assert.Equal(Palettes.Default.Primary, state.Palette().Primary);
        state.Time += .275;
        Assert.NotEqual(Palettes.All[1].Primary, state.Palette().Primary);
        state.Time += .276;
        Assert.Equal(Palettes.All[1], state.Palette());
    }

    [Fact]
    public async Task CompletedBlendAlsoRecolorsTheCachedMarkdown()
    {
        await using var ui = new ShofliUi(new UiOptions("test"), new DemoWatchService());
        ui.Snapshot(Screen.Results, 132, 42, 9, ColorMode.None, false);
        Rgb HeaderAt(double elapsed)
        {
            ui.BeginTurn(elapsed);
            var canvas = ui.Render(132, 42, null, false);
            var rows = canvas.ToPlainText().Split('\n');
            int y = Array.FindIndex(rows, line => line.Contains("Y O U   A S K E D", StringComparison.Ordinal));
            Assert.True(y >= 0);
            return canvas[rows[y].IndexOf("Y O U", StringComparison.Ordinal), y].Foreground;
        }
        Assert.Equal(Palettes.Default.Accent, HeaderAt(12));
        ui.Handle(new KeyInput(ConsoleKey.T));
        Assert.Equal(Palettes.Default.Accent, HeaderAt(12));
        Assert.Equal(Palettes.All[1].Accent, HeaderAt(12.551));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovingTransitionEdgesCannotLeaveHalfOfAWideGrapheme(bool ascii)
    {
        Canvas Buffer() => new(52, 18) { Ascii = ascii, AsciiDecorationsOnly = true };
        var a = Buffer();
        var b = Buffer();
        var target = Buffer();
        for (int y = 0; y < target.Height; y++)
        {
            a.Text(0, y, new string('界', 26), Rgb.White);
            b.Text(1, y, string.Concat(Enumerable.Repeat("🎬e\u0301", 17)), Rgb.White);
        }
        void CheckFrame()
        {
            foreach (var row in target.ToPlainText().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Assert.Equal(target.Width, DisplayText.Width(row));
        }
        for (int step = 0; step <= 32; step++)
        {
            Ui.Transitions.Wipe(target, a, b, step / 32d, Palettes.Default);
            CheckFrame();
            Ui.Transitions.Curtains(target, a, b, step / 32d, Palettes.Default, 2);
            CheckFrame();
        }
    }

    [Theory]
    [InlineData("watching", 132, 42, 9, 21)]
    [InlineData("watching", 266, 110, 20, 40)]
    [InlineData("results", 132, 42, 9, 21)]
    [InlineData("results", 266, 69, 20, 40)]
    [InlineData("frames", 132, 42, 9, 21)]
    public async Task NativePlacementsUseTheirPaperAndStayOutsideHelp(string name, int cols, int rows, int dx, int dy)
    {
        var options = new AppOptions { Snapshot = name };
        await using var ui = new ShofliUi(new UiOptions("test") { Display = options.Display, Parameters = options }, new DemoWatchService());
        ui.Snapshot(name == "watching" ? Screen.Watching : Screen.Results, cols, rows, 9, ColorMode.None, false);
        var writer = new AnsiWriter { ImagePixels = new(dx, dy) };
        var c = ui.Render(cols, rows, ImageProtocol.Sixel, true, writer.ImagePixels);
        Assert.NotEmpty(c.Images);
        if (cols == 266) Assert.True(c.Images.Count > 1, "The moment index must include native thumbnails.");
        var output = writer.Render(c);
        foreach (var image in c.Images)
        {
            Assert.Equal(.6f, image.CornerRadius);
            Assert.Equal(ImageFit.Cover, image.Fit);
            Assert.Equal(c[image.X,image.Y].Background, image.Matte);
            Assert.Equal(Rgb.Lerp(ui.SelectedTheme.Surface, ui.SelectedTheme.Background, .35), image.Matte);
            Assert.InRange(image.Columns * dx, 1, ImageGeometry.SixelLimit);
            Assert.InRange(image.Rows * dy, 1, ImageGeometry.SixelLimit);
            Assert.Contains($"\x1bP0;1;0q\"1;1;{image.Columns * dx};{image.Rows * dy}", output, StringComparison.Ordinal);
        }
        // Culture-sensitive comparison can ignore ESC and match ordinary Sixel pixels.
        Assert.DoesNotContain("\x1b_G", output, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b]1337;", output, StringComparison.Ordinal);
        Assert.Equal(c.Images.Count, writer.Stats.ImagesSent);
        Assert.Empty(writer.Render(c));
        Assert.Equal(0, writer.Stats.ImagesSent);
        if (name == "frames") ui.Handle(new KeyInput(ConsoleKey.Escape));
        ui.Handle(new KeyInput(ConsoleKey.F1));
        var overlay = ui.Render(cols, rows, ImageProtocol.Sixel, true, writer.ImagePixels);
        var help = new Rect((cols - 76) / 2, (rows - 24) / 2, 76, 24);
        Assert.All(overlay.Images, image => Assert.True(image.Bounds.Intersect(help).IsEmpty));
        Assert.Empty(overlay.Hotspots);
        Assert.NotEmpty(writer.Render(overlay));
        Assert.Empty(writer.Render(ui.Render(cols, rows, ImageProtocol.Sixel, true, writer.ImagePixels)));
        Assert.Equal(0, writer.Stats.ImagesSent);
        ui.Handle(new KeyInput(ConsoleKey.F1));
        var restored = ui.Render(cols, rows, ImageProtocol.Sixel, true, writer.ImagePixels);
        Assert.NotEmpty(restored.Images);
        Assert.Contains("\x1bP", writer.Render(restored), StringComparison.Ordinal);
        Assert.Equal(restored.Images.Count, writer.Stats.ImagesSent);
    }

    [Fact]
    public async Task TerminalStatusTracksTheActualPhotoProtocol()
    {
        var options = new AppOptions();
        Assert.Equal(ImageProtocols.Sixel, options.Display.AutomaticImages);
        await using var ui = new ShofliUi(new UiOptions("test") { Display = options.Display, Parameters = options }, new DemoWatchService());
        ui.Handle(new KeyInput(ConsoleKey.F5));
        for (int i = 0; i < 3; i++) ui.Handle(new KeyInput(ConsoleKey.Tab));
        Assert.Contains("rows  ·  blocks", ui.Render(132, 42, null, false).ToPlainText());
        Assert.Contains("rows  ·  Sixel", ui.Render(132, 42, ImageProtocol.Sixel, false).ToPlainText());
        Assert.Contains("rows  ·  ITerm2", ui.Render(132, 42, ImageProtocol.ITerm2, false).ToPlainText());
    }
}
