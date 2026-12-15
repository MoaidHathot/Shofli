using System.Globalization;
using System.Text;

namespace Shofli.Rendering;

// Terminal display width and sanitizing of untrusted text (video titles, descriptions,
// model output). Every control character is removed, so remote text can never
// inject escape sequences, and wide graphemes (CJK, emoji) occupy two cells.
internal static class DisplayText
{
    public static string Sanitize(string? text, bool keepNewLines = false)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if (value == '\n' && keepNewLines) { builder.Append('\n'); continue; }
            if (value is '\t' or '\n') { builder.Append(' '); continue; }
            if (value < 0x20 || value is >= 0x7F and < 0xA0) continue;
            // Bidirectional overrides and isolates can reorder the rest of the screen.
            if (value is 0x061C or 0x200E or 0x200F or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069))
                continue;
            builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    // Shows the user's home folder as ~, so error screens and live demos don't show a user name.
    public static string RedactHome(string text) => RedactHome(text,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static string RedactHome(string text, string home)
    {
        if (string.IsNullOrEmpty(text) || home.TrimEnd('\\', '/').Length < 3)
            return text;
        home = home.TrimEnd('\\', '/');
        text = text.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
        var forward = home.Replace('\\', '/');
        return forward == home ? text : text.Replace(forward, "~", StringComparison.OrdinalIgnoreCase);
    }

    public static int Width(string text)
    {
        var width = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
            width += GraphemeWidth(enumerator.GetTextElement());
        return width;
    }

    public static int GraphemeWidth(string grapheme)
    {
        if (grapheme.Length == 0)
            return 0;
        var first = Rune.GetRuneAt(grapheme, 0);
        var category = Rune.GetUnicodeCategory(first);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format
            or UnicodeCategory.Control)
            return 0;
        if (grapheme.Contains('\uFE0F'))
            return 2;
        return IsWide(first.Value) ? 2 : 1;
    }

    private static bool IsWide(int value) => value switch
    {
        >= 0x1100 and <= 0x115F => true,
        >= 0x231A and <= 0x231B => true,
        >= 0x23E9 and <= 0x23EC => true,
        0x23F0 or 0x23F3 or 0x25FD or 0x25FE or 0x2614 or 0x2615 or 0x267F or 0x2693 or 0x26A1
            or 0x26AA or 0x26AB or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 or 0x26CE or 0x26D4 or 0x26EA
            or 0x26F2 or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2705 or 0x270A or 0x270B or 0x2728
            or 0x274C or 0x274E or 0x2757 or 0x27B0 or 0x27BF or 0x2B1B or 0x2B1C or 0x2B50 or 0x2B55 => true,
        >= 0x2648 and <= 0x2653 => true,
        >= 0x2753 and <= 0x2755 => true,
        >= 0x2795 and <= 0x2797 => true,
        >= 0x2E80 and <= 0x303E => true,
        >= 0x3041 and <= 0x33FF => true,
        >= 0x3400 and <= 0x4DBF => true,
        >= 0x4E00 and <= 0x9FFF => true,
        >= 0xA000 and <= 0xA4CF => true,
        >= 0xA960 and <= 0xA97F => true,
        >= 0xAC00 and <= 0xD7A3 => true,
        >= 0xF900 and <= 0xFAFF => true,
        >= 0xFE10 and <= 0xFE19 => true,
        >= 0xFE30 and <= 0xFE6F => true,
        >= 0xFF00 and <= 0xFF60 => true,
        >= 0xFFE0 and <= 0xFFE6 => true,
        >= 0x1F004 and <= 0x1F0CF => true,
        >= 0x1F18E and <= 0x1F1AD => true,
        >= 0x1F200 and <= 0x1F2FF => true,
        >= 0x1F300 and <= 0x1F64F => true,
        >= 0x1F680 and <= 0x1F6FF => true,
        >= 0x1F7E0 and <= 0x1F7EB => true,
        >= 0x1F90C and <= 0x1F9FF => true,
        >= 0x1FA70 and <= 0x1FAFF => true,
        >= 0x20000 and <= 0x3FFFD => true,
        _ => false
    };

    // Cuts text to a display width, appending an ellipsis when something was removed.
    public static string Truncate(string text, int width)
    {
        if (width <= 0)
            return string.Empty;
        if (Width(text) <= width)
            return text;
        var builder = new StringBuilder();
        var used = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var elementWidth = GraphemeWidth(element);
            if (used + elementWidth > width - 1)
                break;
            builder.Append(element);
            used += elementWidth;
        }
        return builder.Append('…').ToString();
    }

    // Greedy word wrap by display width. Words longer than a line (URLs) are split.
    public static List<string> Wrap(string text, int width)
    {
        width = Math.Max(1, width);
        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var line = new StringBuilder();
            var lineWidth = 0;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var wordWidth = Width(word);
                if (lineWidth > 0 && lineWidth + 1 + wordWidth > width)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                    lineWidth = 0;
                }
                if (wordWidth > width)
                {
                    foreach (var piece in Split(word, width))
                    {
                        if (lineWidth > 0)
                        {
                            lines.Add(line.ToString());
                            line.Clear();
                            lineWidth = 0;
                        }
                        line.Append(piece);
                        lineWidth = Width(piece);
                    }
                    continue;
                }
                if (lineWidth > 0) { line.Append(' '); lineWidth++; }
                line.Append(word);
                lineWidth += wordWidth;
            }
            lines.Add(line.ToString());
        }
        return lines;
    }

    private static IEnumerable<string> Split(string word, int width)
    {
        var piece = new StringBuilder();
        var used = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(word);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var elementWidth = GraphemeWidth(element);
            if (used + elementWidth > width && used > 0)
            {
                yield return piece.ToString();
                piece.Clear();
                used = 0;
            }
            piece.Append(element);
            used += elementWidth;
        }
        if (piece.Length > 0)
            yield return piece.ToString();
    }
}
