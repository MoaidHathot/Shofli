using System.Text;

namespace Shofli.Terminal;

internal abstract record InputEvent;

internal sealed record KeyInput(ConsoleKey Key, char Char, ConsoleModifiers Modifiers) : InputEvent
{
    public bool Control => Modifiers.HasFlag(ConsoleModifiers.Control);
    public bool Shift => Modifiers.HasFlag(ConsoleModifiers.Shift);
    public bool Alt => Modifiers.HasFlag(ConsoleModifiers.Alt);
    public bool IsText => Char >= ' ' && !char.IsControl(Char) && !Control && !Alt;
}

internal enum MouseKind { Press, Release, Move, WheelUp, WheelDown }

// X and Y are zero-based cell coordinates. Button: 0 left, 1 middle, 2 right, 3 none.
internal sealed record MouseInput(MouseKind Kind, int Button, int X, int Y, ConsoleModifiers Modifiers) : InputEvent;

internal sealed record PasteInput(string Text) : InputEvent;

// Multiplexes keyboard input, SGR mouse reports, bracketed paste and terminal replies.
// It stays active for the whole session so a delayed or fragmented terminal reply can
// never be mistaken for a shortcut.
internal sealed class TerminalInput(TerminalReports reports)
{
    private const string PasteEnd = "\x1b[201~";
    private readonly Queue<InputEvent> events = new();
    private readonly StringBuilder sequence = new();
    private readonly StringBuilder paste = new();
    private State state;
    private double started;
    private double reportWindow;

    private enum State { Ground, Escape, Csi, Ss3, Discard, Paste }

    public void ExpectReports(double until) => reportWindow = Math.Max(reportWindow, until);

    public void Pump(double now)
    {
        while (Console.KeyAvailable)
            Feed(Console.ReadKey(true), now);
        Expire(now);
    }

    public bool TryRead(out InputEvent input)
    {
        var found = events.TryDequeue(out var next);
        input = next!;
        return found;
    }

    internal void Feed(ConsoleKeyInfo key, double now)
    {
        var ch = key.KeyChar == '\0' && key.Key == ConsoleKey.Escape ? '\x1b' : key.KeyChar;
        switch (state)
        {
            case State.Paste:
                paste.Append(ch);
                if (paste.Length >= PasteEnd.Length && paste.ToString(paste.Length - PasteEnd.Length, PasteEnd.Length) == PasteEnd)
                {
                    paste.Length -= PasteEnd.Length;
                    events.Enqueue(new PasteInput(paste.ToString()));
                    paste.Clear();
                    state = State.Ground;
                }
                else if (paste.Length > 1_000_000)
                {
                    events.Enqueue(new PasteInput(paste.ToString()));
                    paste.Clear();
                    state = State.Ground;
                }
                return;
            case State.Ground:
                if (ch == '\x1b') { state = State.Escape; started = now; }
                else if (ch == '\x9b') { state = State.Csi; sequence.Clear(); started = now; }
                else Emit(key, false);
                return;
            case State.Escape:
                if (ch == '[') { state = State.Csi; sequence.Clear(); started = now; }
                else if (ch == 'O') { state = State.Ss3; started = now; }
                else if (ch == '\x1b') { events.Enqueue(new KeyInput(ConsoleKey.Escape, '\x1b', 0)); started = now; }
                else { state = State.Ground; Emit(key, true); }
                return;
            case State.Ss3:
                state = State.Ground;
                var code = ch switch
                {
                    'A' => ConsoleKey.UpArrow, 'B' => ConsoleKey.DownArrow, 'C' => ConsoleKey.RightArrow,
                    'D' => ConsoleKey.LeftArrow, 'H' => ConsoleKey.Home, 'F' => ConsoleKey.End,
                    'P' => ConsoleKey.F1, 'Q' => ConsoleKey.F2, 'R' => ConsoleKey.F3, 'S' => ConsoleKey.F4,
                    _ => ConsoleKey.None
                };
                if (code != ConsoleKey.None)
                    events.Enqueue(new KeyInput(code, '\0', 0));
                return;
            case State.Discard:
                if (ch is >= '\x40' and <= '\x7e') state = State.Ground;
                return;
        }
        // CSI parameters and intermediates, then a final byte.
        if (ch == '\x1b')
        {
            sequence.Clear();
            state = State.Escape;
            started = now;
            return;
        }
        if (ch is < '\x20' or > '\x7e')
        {
            state = State.Ground;
            sequence.Clear();
            Emit(key, false);
            return;
        }
        if (sequence.Length >= 256)
        {
            state = ch is >= '\x40' and <= '\x7e' ? State.Ground : State.Discard;
            sequence.Clear();
            return;
        }
        sequence.Append(ch);
        if (ch is >= '\x40' and <= '\x7e')
        {
            var payload = sequence.ToString();
            sequence.Clear();
            state = State.Ground;
            Dispatch(payload, now);
        }
    }

    internal void Expire(double now)
    {
        switch (state)
        {
            case State.Escape when now - started >= (started < reportWindow ? 0.35 : 0.06):
                state = State.Ground;
                events.Enqueue(new KeyInput(ConsoleKey.Escape, '\x1b', 0));
                break;
            case State.Ss3 when now - started >= 0.06:
                state = State.Ground;
                events.Enqueue(new KeyInput(ConsoleKey.O, 'O', ConsoleModifiers.Alt));
                break;
            case State.Csi when now - started >= 1:
                // An incomplete control response is discarded as a unit.
                state = State.Discard;
                sequence.Clear();
                break;
            case State.Paste when now - started >= 10:
                events.Enqueue(new PasteInput(paste.ToString()));
                paste.Clear();
                state = State.Ground;
                break;
        }
    }

    private void Dispatch(string payload, double now)
    {
        if (payload == "200~")
        {
            state = State.Paste;
            paste.Clear();
            started = now;
            return;
        }
        if (payload.Length > 1 && payload[0] == '<' && payload[^1] is 'M' or 'm')
        {
            DecodeMouse(payload);
            return;
        }
        if (reports.Accept(payload))
            return;
        DecodeKey(payload);
    }

    private void DecodeMouse(string payload)
    {
        var fields = payload[1..^1].Split(';');
        if (fields.Length != 3 || !int.TryParse(fields[0], out var code) || !int.TryParse(fields[1], out var x)
            || !int.TryParse(fields[2], out var y))
            return;
        var modifiers = (ConsoleModifiers)0;
        if ((code & 4) != 0) modifiers |= ConsoleModifiers.Shift;
        if ((code & 8) != 0) modifiers |= ConsoleModifiers.Alt;
        if ((code & 16) != 0) modifiers |= ConsoleModifiers.Control;
        var button = code & 3;
        MouseKind kind;
        if ((code & 64) != 0)
            kind = (code & 1) != 0 ? MouseKind.WheelDown : MouseKind.WheelUp;
        else if ((code & 32) != 0)
            kind = MouseKind.Move;
        else
            kind = payload[^1] == 'm' ? MouseKind.Release : MouseKind.Press;
        events.Enqueue(new MouseInput(kind, button, x - 1, y - 1, modifiers));
    }

    private void DecodeKey(string payload)
    {
        var final = payload[^1];
        var fields = payload[..^1].Split(';');
        var modifiers = (ConsoleModifiers)0;
        if (fields.Length >= 2 && int.TryParse(fields[1], out var mod) && mod > 1)
        {
            var bits = mod - 1;
            if ((bits & 1) != 0) modifiers |= ConsoleModifiers.Shift;
            if ((bits & 2) != 0) modifiers |= ConsoleModifiers.Alt;
            if ((bits & 4) != 0) modifiers |= ConsoleModifiers.Control;
        }
        var key = final switch
        {
            'A' => ConsoleKey.UpArrow,
            'B' => ConsoleKey.DownArrow,
            'C' => ConsoleKey.RightArrow,
            'D' => ConsoleKey.LeftArrow,
            'H' => ConsoleKey.Home,
            'F' => ConsoleKey.End,
            'Z' => ConsoleKey.Tab,
            '~' => fields[0] switch
            {
                "1" or "7" => ConsoleKey.Home,
                "2" => ConsoleKey.Insert,
                "3" => ConsoleKey.Delete,
                "4" or "8" => ConsoleKey.End,
                "5" => ConsoleKey.PageUp,
                "6" => ConsoleKey.PageDown,
                "15" => ConsoleKey.F5,
                "17" => ConsoleKey.F6,
                "18" => ConsoleKey.F7,
                "19" => ConsoleKey.F8,
                _ => ConsoleKey.None
            },
            _ => ConsoleKey.None
        };
        if (final == 'Z')
            modifiers |= ConsoleModifiers.Shift;
        if (key != ConsoleKey.None)
            events.Enqueue(new KeyInput(key, key == ConsoleKey.Tab ? '\t' : '\0', modifiers));
    }

    // Some PTYs and keyboard layouts report printable characters without a virtual-key
    // code, and VT input reports control keys as characters. Normalize both.
    private void Emit(ConsoleKeyInfo key, bool alt)
    {
        var ch = key.KeyChar;
        var modifiers = key.Modifiers;
        if (alt) modifiers |= ConsoleModifiers.Alt;
        ConsoleKey code;
        switch (ch)
        {
            case '\r' or '\n': code = ConsoleKey.Enter; break;
            case '\t': code = ConsoleKey.Tab; break;
            case '\x7f' or '\b': code = ConsoleKey.Backspace; break;
            case '\x1b': code = ConsoleKey.Escape; break;
            case ' ': code = ConsoleKey.Spacebar; break;
            case >= 'a' and <= 'z': code = ConsoleKey.A + (ch - 'a'); break;
            case >= 'A' and <= 'Z': code = ConsoleKey.A + (ch - 'A'); break;
            case >= '0' and <= '9': code = ConsoleKey.D0 + (ch - '0'); break;
            case >= '\x01' and <= '\x1a':
                code = ConsoleKey.A + (ch - 1);
                modifiers |= ConsoleModifiers.Control;
                break;
            default:
                code = ch != '\0' && !char.IsControl(ch) ? ConsoleKey.None : key.Key;
                break;
        }
        events.Enqueue(new KeyInput(code, ch, modifiers));
    }
}
