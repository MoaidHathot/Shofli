using System.Globalization;
using System.Text;

namespace Shofli.Ui;

// A single-line text input: insert, delete, word-delete, cursor moves and paste.
internal sealed class TextField(int maxLength = 2048)
{
    private readonly StringBuilder text = new();

    public string Text => text.ToString();
    public int Cursor { get; private set; }
    public double ChangedAt { get; private set; } = double.NegativeInfinity;
    public bool IsEmpty => text.Length == 0;

    public void Set(string? value, double now = 0)
    {
        text.Clear();
        text.Append(Clean(value ?? ""));
        Cursor = text.Length;
        ChangedAt = now;
    }

    public void Insert(string value, double now)
    {
        var clean = Clean(value);
        if (clean.Length == 0)
            return;
        var room = maxLength - text.Length;
        if (room <= 0)
            return;
        if (clean.Length > room)
            clean = clean[..room];
        text.Insert(Cursor, clean);
        Cursor += clean.Length;
        ChangedAt = now;
    }

    public bool Handle(Terminal.KeyInput key, double now)
    {
        switch (key.Key)
        {
            case ConsoleKey.LeftArrow when key.Control: Cursor = WordStart(); return true;
            case ConsoleKey.RightArrow when key.Control: Cursor = WordEnd(); return true;
            case ConsoleKey.LeftArrow: Cursor = Math.Max(0, Cursor - 1); return true;
            case ConsoleKey.RightArrow: Cursor = Math.Min(text.Length, Cursor + 1); return true;
            case ConsoleKey.Home: Cursor = 0; return true;
            case ConsoleKey.End: Cursor = text.Length; return true;
            case ConsoleKey.A when key.Control: Cursor = 0; return true;
            case ConsoleKey.E when key.Control: Cursor = text.Length; return true;
            case ConsoleKey.Backspace when key.Control || key.Alt:
            case ConsoleKey.W when key.Control:
                var start = WordStart();
                text.Remove(start, Cursor - start);
                Cursor = start;
                ChangedAt = now;
                return true;
            case ConsoleKey.Backspace:
                if (Cursor > 0)
                {
                    var length = char.IsLowSurrogate(text[Cursor - 1]) && Cursor > 1 ? 2 : 1;
                    text.Remove(Cursor - length, length);
                    Cursor -= length;
                    ChangedAt = now;
                }
                return true;
            case ConsoleKey.Delete:
                if (Cursor < text.Length)
                {
                    text.Remove(Cursor, char.IsHighSurrogate(text[Cursor]) && Cursor + 1 < text.Length ? 2 : 1);
                    ChangedAt = now;
                }
                return true;
            case ConsoleKey.U when key.Control:
                text.Remove(0, Cursor);
                Cursor = 0;
                ChangedAt = now;
                return true;
            case ConsoleKey.K when key.Control:
                text.Remove(Cursor, text.Length - Cursor);
                ChangedAt = now;
                return true;
        }
        if (key.IsText)
        {
            Insert(key.Char.ToString(), now);
            return true;
        }
        return false;
    }

    public void MoveTo(int column) => Cursor = Math.Clamp(column, 0, text.Length);

    private int WordStart()
    {
        var i = Cursor;
        while (i > 0 && text[i - 1] == ' ') i--;
        while (i > 0 && text[i - 1] != ' ') i--;
        return i;
    }

    private int WordEnd()
    {
        var i = Cursor;
        while (i < text.Length && text[i] == ' ') i++;
        while (i < text.Length && text[i] != ' ') i++;
        return i;
    }

    // Single-line: pasted newlines become spaces; control characters are dropped.
    private static string Clean(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is '\r' or '\n' or '\t')
            {
                if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
            }
            else if (!char.IsControl(ch) && CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.Format)
                builder.Append(ch);
        }
        return builder.ToString();
    }
}
