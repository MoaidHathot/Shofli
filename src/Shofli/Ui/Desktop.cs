using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Shofli.Ui;

internal static class Desktop
{
    public static string Open(string target)
    {
        try
        {
            ProcessStartInfo start;
            if (OperatingSystem.IsWindows())
                start = new ProcessStartInfo(target) { UseShellExecute = true };
            else
            {
                start = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                };
                start.ArgumentList.Add(target);
            }
            using var process = Process.Start(start);
            return $"Opening {target}";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return $"Open it yourself: {target}";
        }
    }

    // OSC 52 asks the terminal to set the clipboard; it works locally and over SSH.
    public static string Osc52(string text) => $"\x1b]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\x07";

    public static bool TryCopy(string text)
    {
        if (!OperatingSystem.IsWindows() || !OpenClipboard(0))
            return false;
        try
        {
            EmptyClipboard();
            var bytes = (text.Length + 1) * 2;
            var handle = GlobalAlloc(0x0002, (nuint)bytes);
            if (handle == 0)
                return false;
            var target = GlobalLock(handle);
            if (target == 0)
                return false;
            try
            {
                Marshal.Copy(text.ToCharArray(), 0, target, text.Length);
                Marshal.WriteInt16(target, text.Length * 2, 0);
            }
            finally
            {
                GlobalUnlock(handle);
            }
            return SetClipboardData(13, handle) != 0;
        }
        finally
        {
            CloseClipboard();
        }
    }

    // Terminals usually paste for us (bracketed paste); this covers the ones that don't.
    public static string? ReadClipboard()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!OpenClipboard(0))
                    return null;
                try
                {
                    var handle = GetClipboardData(13);
                    if (handle == 0)
                        return null;
                    var pointer = GlobalLock(handle);
                    try { return pointer == 0 ? null : Marshal.PtrToStringUni(pointer); }
                    finally { GlobalUnlock(handle); }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            var command = OperatingSystem.IsMacOS() ? ("pbpaste", "")
                : Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is not null ? ("wl-paste", "--no-newline")
                : ("xclip", "-selection clipboard -o");
            var start = new ProcessStartInfo(command.Item1, command.Item2)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            };
            using var process = Process.Start(start);
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2000);
            return output;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint format, nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint memory);
}
