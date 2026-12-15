using System.Globalization;

namespace Shofli.Terminal;

internal readonly record struct CellPixels(int Width, int Height)
{
    public bool IsValid => Width is >= 1 and <= 64 && Height is >= 1 and <= 128;

    public static bool TryParse(string? text, out CellPixels pixels)
    {
        pixels = default;
        var parts = text?.Split('x', 'X');
        if (parts is not { Length: 2 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height))
            return false;
        pixels = new CellPixels(width, height);
        return pixels.IsValid;
    }
}

// Device attributes (Sixel support), cell size in pixels and the Sixel display mode.
internal sealed class TerminalReports
{
    public const string Query = "\x1b[c\x1b[16t\x1b[?80$p";
    public const string SizeQuery = "\x1b[16t";
    public bool Sixel { get; private set; }
    public bool DeviceAttributesReceived { get; private set; }
    public CellPixels? Pixels { get; private set; }
    public bool PixelsFresh { get; private set; }
    public bool? SixelDisplayMode { get; private set; }
    public int Revision { get; private set; }

    // The string is the CSI payload (without ESC [). Replies are consumed by
    // TerminalInput before any characters can become application shortcuts.
    public bool Accept(string payload)
    {
        if (payload.StartsWith('?') && payload.EndsWith('c'))
        {
            if (!Numbers(payload.AsSpan(1, payload.Length - 2), out var values) || values.Length < 1)
                return true;
            // Skip the terminal ID: the 4 in a VT132 response is not a feature.
            var sixel = values[0] >= 61 && values.Skip(1).Contains(4);
            if (!DeviceAttributesReceived || Sixel != sixel)
            {
                DeviceAttributesReceived = true;
                Sixel = sixel;
                Revision++;
            }
            return true;
        }
        if (payload.StartsWith("6;", StringComparison.Ordinal) && payload.EndsWith('t'))
        {
            if (Numbers(payload.AsSpan(0, payload.Length - 1), out var values) && values.Length == 3)
            {
                var pixels = new CellPixels(values[2], values[1]);
                if (pixels.IsValid)
                {
                    if (Pixels != pixels || !PixelsFresh) Revision++;
                    Pixels = pixels;
                    PixelsFresh = true;
                }
            }
            return true;
        }
        if (payload.StartsWith("?80;", StringComparison.Ordinal) && payload.EndsWith("$y", StringComparison.Ordinal))
        {
            if (Numbers(payload.AsSpan(4, payload.Length - 6), out var values) && values.Length == 1)
            {
                bool? mode = values[0] switch { 1 or 3 => true, 2 or 4 => false, _ => null };
                if (mode.HasValue && SixelDisplayMode != mode) { SixelDisplayMode = mode; Revision++; }
            }
            return true;
        }
        // Other well-formed reports are never keyboard input either.
        return payload.EndsWith('c') || payload.EndsWith('t') || payload.EndsWith("$y", StringComparison.Ordinal);
    }

    public bool UseSixel(DisplayOptions options, bool ascii) => !ascii && options.Image != "blocks"
        && (options.Image == "sixel" || (Sixel && (options.CellSize.HasValue || (Pixels.HasValue && PixelsFresh))));

    public void ExpectSizeReply()
    {
        PixelsFresh = false;
        Revision++;
    }

    public CellPixels ImagePixels(DisplayOptions options) => options.CellSize ?? Pixels ?? new CellPixels(10, 20);

    private static bool Numbers(ReadOnlySpan<char> text, out int[] values)
    {
        values = [];
        if (text.Length is 0 or > 192) return false;
        var fields = text.ToString().Split(';');
        if (fields.Length > 32) return false;
        var result = new int[fields.Length];
        for (var i = 0; i < fields.Length; i++)
            if (!int.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out result[i])) return false;
        values = result;
        return true;
    }
}

// Deadlines stay on an absolute time grid. Render time and input polling do not
// accumulate into the next frame, and late frames never trigger a catch-up burst.
internal sealed class FramePacer(int framesPerSecond)
{
    private readonly double interval = 1.0 / Math.Clamp(framesPerSecond, 1, 60);
    public double NextFrame { get; private set; }
    public bool IsDue(double now) => now >= NextFrame;

    public void Presented(double completedAt)
    {
        if (completedAt >= NextFrame)
            NextFrame += (Math.Floor((completedAt - NextFrame) / interval) + 1) * interval;
    }

    public int PollDelay(double now, bool animated) => animated
        ? Math.Clamp((int)Math.Ceiling((NextFrame - now) * 1000), 1, 8)
        : 24;
}
