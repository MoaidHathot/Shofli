using System.Runtime.InteropServices;
using System.Text;

namespace Shofli.Terminal;

internal sealed class TerminalSession : IDisposable
{
    internal const string EnterScreen = "\x1b[?1049h\x1b[?25l\x1b[0m\x1b[2J\x1b[H";
    internal const string LeaveScreen = "\x1b[?2026l\x1b]8;;\x1b\\\x1b[0m\x1b[?25h\x1b[?1049l";
    // Button presses, any-motion tracking (hover), SGR coordinates, and bracketed paste.
    internal const string InputOn = "\x1b[?1000h\x1b[?1003h\x1b[?1006h\x1b[?2004h";
    internal const string PasteOnly = "\x1b[?2004h";
    internal const string InputOff = "\x1b[?2004l\x1b[?1006l\x1b[?1003l\x1b[?1000l";

    private const uint EnableProcessedOutput = 0x0001;
    private const uint EnableVirtualTerminalProcessing = 0x0004;
    private const uint EnableLineInput = 0x0002;
    private const uint EnableEchoInput = 0x0004;
    private const uint EnableWindowInput = 0x0008;
    private const uint EnableQuickEditMode = 0x0040;
    private const uint EnableExtendedFlags = 0x0080;
    private const uint EnableVirtualTerminalInput = 0x0200;

    private Encoding? originalEncoding;
    private uint? originalOutputMode;
    private uint? originalInputMode;
    private nint outputHandle;
    private nint inputHandle;
    private bool fullscreen;
    private bool disposed;

    public string? RestoreSixelMode { get; set; }

    public static bool TryOpen(bool fullscreen, bool mouse, out TerminalSession session)
    {
        session = new TerminalSession();
        try
        {
            if (OperatingSystem.IsWindows() && !Console.IsOutputRedirected)
            {
                session.outputHandle = GetStdHandle(-11);
                if (!GetConsoleMode(session.outputHandle, out var mode)
                    || !SetConsoleMode(session.outputHandle, mode | EnableProcessedOutput | EnableVirtualTerminalProcessing))
                    return false;
                session.originalOutputMode = mode;
                if (fullscreen && !Console.IsInputRedirected)
                {
                    // VT input turns keys, mouse reports and pastes into escape sequences, and
                    // quick-edit off lets clicks reach the app instead of selecting text.
                    session.inputHandle = GetStdHandle(-10);
                    if (GetConsoleMode(session.inputHandle, out var input))
                    {
                        var next = (input | EnableVirtualTerminalInput | EnableExtendedFlags | EnableWindowInput)
                            & ~(EnableQuickEditMode | EnableLineInput | EnableEchoInput);
                        if (SetConsoleMode(session.inputHandle, next))
                            session.originalInputMode = input;
                    }
                }
            }
            session.originalEncoding = Console.OutputEncoding;
            Console.OutputEncoding = new UTF8Encoding(false);
            session.fullscreen = fullscreen;
            if (fullscreen)
                Console.Write(EnterScreen + (mouse ? InputOn : PasteOnly));
            return true;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
            session.Dispose();
            return false;
        }
    }

    public static (int Width, int Height) Size()
    {
        try
        {
            // Reserve the last column: a resize racing a write cannot trigger the
            // common bottom-right auto-wrap/scroll artifact at steady state.
            var width = Math.Max(1, Console.WindowWidth - 1);
            var height = Math.Max(1, Console.WindowHeight);
            // Bound the backing buffers for implausible terminal reports without
            // cutting off ordinary ultrawide or portrait windows on either axis.
            const int maxCells = 262_144;
            return (width, Math.Min(height, Math.Max(1, maxCells / width)));
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
            return (79, 24);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            if (fullscreen)
            {
                if (RestoreSixelMode is not null)
                    Console.Write("\x1b\\" + RestoreSixelMode);
                Console.Write(InputOff + LeaveScreen);
            }
        }
        catch (IOException) { /* The other end of a terminal or pipe may have closed. */ }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                if (originalInputMode.HasValue)
                    SetConsoleMode(inputHandle, originalInputMode.Value);
                if (originalOutputMode.HasValue)
                    SetConsoleMode(outputHandle, originalOutputMode.Value);
            }
            if (originalEncoding is not null)
            {
                try { Console.OutputEncoding = originalEncoding; }
                catch (IOException) { }
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(nint consoleHandle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(nint consoleHandle, uint mode);
}
