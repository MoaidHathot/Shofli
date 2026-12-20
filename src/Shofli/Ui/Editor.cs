namespace Shofli.Ui;

// Custom fields paint a caret, not a selection. Retain the projection of the
// last draw so a click is resolved against what the user actually saw.
internal sealed class Editor(int limit = 2048)
{
    public TextField Input { get; } = Create(limit);
    private Masrah.Globalization.VisualWindow? window;
    private string? presented;
    private int left, start;

    public static TextField Create(int limit = 2048) => new(limit)
    {
        KeyMap = static key => key switch
        {
            { Control: true, Key: ConsoleKey.A } => new KeyInput(ConsoleKey.Home),
            { Shift: true, Key: ConsoleKey.LeftArrow or ConsoleKey.RightArrow or ConsoleKey.Home or ConsoleKey.End } =>
                key with { Modifiers = key.Modifiers & ~ConsoleModifiers.Shift, Flags = key.Flags & ~KeyFlags.Shift },
            _ => key
        }
    };

    public void Draw(Canvas c, Rect row, Theme theme, bool cursor)
    {
        var text = Input.Text;
        left = row.X;
        int x, width = 1;
        if (!text.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            window = null;
            start = Input.FirstVisible(row.Width);
            c.Text(left, row.Y, text[start..], theme.Text, maxWidth: row.Width);
            x = left + Input.Cursor - start;
            if (start > 0) c.Set(left - 1, row.Y, c.Ascii ? '<' : '‹', theme.Muted);
        }
        else
        {
            var direction = Bidi.NeedsLayout(text) ? Masrah.Globalization.Direction.Auto : Masrah.Globalization.Direction.Logical;
            var line = window is { } last && ReferenceEquals(presented, text) ? last.Line : Bidi.Layout(text, direction);
            var view = line.Window(row.Width, Input.Cursor, Bidi.RightToLeft(text));
            window = view;
            view.Draw(c, left, row.Y, theme.Text);
            x = left + view.CaretColumn;
            width = view.CaretWidth;
        }
        presented = text;
        if (!cursor) return;
        for (int i = 0; i < width; i++)
        {
            if (!c.Visible(x + i, row.Y)) continue;
            ref var cell = ref c.Cells[row.Y * c.Width + x + i];
            cell = cell with { Background = theme.Primary, Foreground = theme.Background };
        }
    }

    public void PlaceCursor(int x)
    {
        if (!ReferenceEquals(presented, Input.Text)) return;
        if (window is not { } view) Input.MoveToColumn(start, Math.Max(0, x - left));
        else if (view.HitTest(x - left) is >= 0 and var index) Input.MoveTo(index);
    }
}
