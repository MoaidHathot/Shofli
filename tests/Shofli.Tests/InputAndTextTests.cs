using Shofli.Rendering;
using Shofli.Ui;

namespace Shofli.Tests;

public sealed class TerminalInputTests
{
    private static List<InputEvent> Feed(string text, double now = 0, bool expire = true)
    {
        var input = new TerminalInput(new TerminalReports());
        foreach (var ch in text)
            input.Feed(new ConsoleKeyInfo(ch, ConsoleKey.None, false, false, false), now);
        if (expire)
            input.Expire(now + 5);
        var events = new List<InputEvent>();
        while (input.TryRead(out var next))
            events.Add(next);
        return events;
    }

    [Fact]
    public void DecodesArrowsAndModifiedArrows()
    {
        var events = Feed("\x1b[A\x1b[1;5C\x1bOD");
        Assert.Collection(events,
            e => Assert.Equal(ConsoleKey.UpArrow, ((KeyInput)e).Key),
            e => Assert.True(e is KeyInput { Key: ConsoleKey.RightArrow, Control: true }),
            e => Assert.Equal(ConsoleKey.LeftArrow, ((KeyInput)e).Key));
    }

    [Fact]
    public void ShiftTabAndDeleteAreKeys()
    {
        var events = Feed("\x1b[Z\x1b[3~");
        Assert.True(events[0] is KeyInput { Key: ConsoleKey.Tab, Shift: true });
        Assert.True(events[1] is KeyInput { Key: ConsoleKey.Delete });
    }

    [Fact]
    public void ControlCharactersBecomeControlShortcuts()
    {
        var events = Feed("\x15\x17\x16");
        Assert.All(events, e => Assert.True(((KeyInput)e).Control));
        Assert.Equal([ConsoleKey.U, ConsoleKey.W, ConsoleKey.V], events.Select(e => ((KeyInput)e).Key));
    }

    [Fact]
    public void DeleteByteIsBackspaceAndCarriageReturnIsEnter()
    {
        var events = Feed("\x7f\r");
        Assert.Equal(ConsoleKey.Backspace, ((KeyInput)events[0]).Key);
        Assert.Equal(ConsoleKey.Enter, ((KeyInput)events[1]).Key);
    }

    [Fact]
    public void LoneEscapeIsTheEscapeKeyAfterATimeout()
    {
        var input = new TerminalInput(new TerminalReports());
        input.Feed(new ConsoleKeyInfo('\x1b', ConsoleKey.Escape, false, false, false), 1);
        input.Expire(1.01);
        Assert.False(input.TryRead(out _));
        input.Expire(1.2);
        Assert.True(input.TryRead(out var key) && key is KeyInput { Key: ConsoleKey.Escape });
    }

    [Fact]
    public void AltLetterIsReported()
    {
        var events = Feed("\x1bx");
        Assert.True(events[0] is KeyInput { Key: ConsoleKey.X, Alt: true });
    }

    [Fact]
    public void DecodesSgrMouseReports()
    {
        var events = Feed("\x1b[<0;10;5M\x1b[<0;10;5m\x1b[<35;12;6M\x1b[<64;1;1M\x1b[<65;1;1M\x1b[<16;3;4M");
        Assert.Equal(new MouseInput(MouseKind.Press, 0, 9, 4, 0), events[0]);
        Assert.Equal(MouseKind.Release, ((MouseInput)events[1]).Kind);
        Assert.Equal(new MouseInput(MouseKind.Move, 3, 11, 5, 0), events[2]);
        Assert.Equal(MouseKind.WheelUp, ((MouseInput)events[3]).Kind);
        Assert.Equal(MouseKind.WheelDown, ((MouseInput)events[4]).Kind);
        Assert.Equal(ConsoleModifiers.Control, ((MouseInput)events[5]).Modifiers);
    }

    [Fact]
    public void BracketedPasteArrivesAsOneEventWithItsNewlines()
    {
        var events = Feed("\x1b[200~https://youtu.be/x\r\nline two\x1b[201~a");
        Assert.Equal("https://youtu.be/x\r\nline two", Assert.IsType<PasteInput>(events[0]).Text);
        Assert.Equal('a', ((KeyInput)events[1]).Char);
    }

    [Fact]
    public void TerminalRepliesNeverBecomeKeys()
    {
        var reports = new TerminalReports();
        var input = new TerminalInput(reports);
        foreach (var ch in "\x1b[?62;4;22c\x1b[6;20;10t\x1b[?80;2$y")
            input.Feed(new ConsoleKeyInfo(ch, ConsoleKey.None, false, false, false), 0);
        Assert.False(input.TryRead(out _));
        Assert.True(reports.Sixel);
        Assert.Equal(new CellPixels(10, 20), reports.Pixels);
        Assert.False(reports.SixelDisplayMode);
    }
}

public sealed class TextFieldTests
{
    private static KeyInput Key(ConsoleKey key, char ch = '\0', ConsoleModifiers modifiers = 0) => new(key, ch, modifiers);

    [Fact]
    public void TypesEditsAndMovesTheCursor()
    {
        var field = new TextField();
        foreach (var ch in "watch")
            field.Handle(Key(ConsoleKey.None, ch), 0);
        field.Handle(Key(ConsoleKey.LeftArrow), 0);
        field.Handle(Key(ConsoleKey.Backspace), 0);
        Assert.Equal("wath", field.Text);
        Assert.Equal(3, field.Cursor);
        field.Handle(Key(ConsoleKey.Home), 0);
        field.Handle(Key(ConsoleKey.Delete), 0);
        Assert.Equal("ath", field.Text);
    }

    [Fact]
    public void ControlWDeletesTheWordBeforeTheCursor()
    {
        var field = new TextField();
        field.Set("what is the point");
        field.Handle(Key(ConsoleKey.W, '\x17', ConsoleModifiers.Control), 0);
        Assert.Equal("what is the ", field.Text);
    }

    [Fact]
    public void PastesFlattenNewlinesAndDropControlCharacters()
    {
        var field = new TextField();
        field.Insert("line one\r\nline two\x1b[31m\tend", 0);
        Assert.Equal("line one line two[31m end", field.Text);
    }

    [Fact]
    public void RespectsTheMaximumLength()
    {
        var field = Editor.Create(5);
        field.Insert("1234567", 0);
        Assert.Equal("12345", field.Text);
    }

    [Fact]
    public void ControlAGoesHomeAndDeletionRespectsGraphemes()
    {
        var field = Editor.Create();
        field.Set("abc");
        field.Handle(Key(ConsoleKey.A, '\x01', ConsoleModifiers.Control), 0);
        field.Insert("X", 0);
        Assert.Equal("Xabc", field.Text);
        field.Insert("🎬", 0);
        field.Handle(Key(ConsoleKey.Backspace), 0);
        Assert.Equal("Xabc", field.Text);
    }
}

public sealed class DisplayTextTests
{
    [Fact]
    public void SanitizeRemovesEscapesAndBidiControls()
    {
        var clean = DisplayText.Sanitize("Title\x1b]8;;http://evil\x1b\\ \u202Eevil\u009b31m\r\n");
        Assert.DoesNotContain('\x1b', clean);
        Assert.DoesNotContain('\u202E', clean);
        Assert.DoesNotContain('\u009b', clean);
        Assert.StartsWith("Title", clean);
    }

    [Fact]
    public void MeasuresWideGraphemes()
    {
        Assert.Equal(5, DisplayText.Width("hello"));
        Assert.Equal(4, DisplayText.Width("日本"));
        Assert.Equal(2, DisplayText.Width("🍿"));
        Assert.Equal(1, DisplayText.Width("e\u0301"));
    }

    [Fact]
    public void TruncatesWithAnEllipsis()
    {
        Assert.Equal("popc…", DisplayText.Truncate("popcorn", 5));
        Assert.Equal("popcorn", DisplayText.Truncate("popcorn", 7));
    }

    [Fact]
    public void WrapsWordsAndSplitsLongOnes()
    {
        var lines = DisplayText.Wrap("the quick brown fox https://example.com/a/very/long/path", 10);
        Assert.All(lines, line => Assert.True(DisplayText.Width(line) <= 10));
        Assert.Equal("the quick", lines[0]);
    }

    [Fact]
    public void CanvasKeepsBothHalvesOfAWideGraphemeTogether()
    {
        var canvas = new Canvas(10, 1);
        canvas.Clear(default);
        canvas.Text(0, 0, "a🍿b", Rgb.Hex(0xFFFFFF));
        Assert.Equal("🍿", canvas[1, 0].Cluster);
        Assert.True(canvas[2, 0].IsContinuation);
        Assert.Equal('b', canvas[3, 0].Glyph);
        // Overwriting the second half blanks the first.
        canvas.Set(2, 0, 'x', Rgb.Hex(0xFFFFFF));
        Assert.Null(canvas[1, 0].Cluster);
        Assert.Equal(' ', canvas[1, 0].Glyph);
    }
}
