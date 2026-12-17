using System.Runtime.InteropServices;

namespace Shofli.Rendering;

// An ANSI canvas addresses visual cells. Ask the OS's ICU to shape Arabic in logical
// order, then apply Unicode bidi (including number runs, punctuation and combining marks).
// Leave storage, clipboard, search and HTML in logical order.
internal static class Bidi
{
    private static readonly Lazy<Engine?> Native = new(Load);
    private static bool Rtl(char ch) => ch is >= '\u0590' and <= '\u08ff';

    public static bool RightToLeft(string text)
    {
        foreach (var ch in text)
            if (char.IsLetter(ch)) return Rtl(ch);
        return false;
    }

    public static string Visual(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\u0590', '\u08ff') || Native.Value is not { } engine) return text;
        return engine.Reorder(text);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Open();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Close(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Shape(IntPtr src, int length, IntPtr dst, int capacity, uint options, ref int error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Paragraph(IntPtr handle, IntPtr text, int length, byte level, IntPtr levels, ref int error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Write(IntPtr handle, IntPtr dst, int capacity, ushort options, ref int error);

    private sealed record Engine(Open Create, Close Release, Shape Arabic, Paragraph Set, Write Render)
    {
        public string Reorder(string text)
        {
            var bidi = Create();
            if (bidi == IntPtr.Zero) return text;
            var original = GCHandle.Alloc(text, GCHandleType.Pinned);
            var shaped = GCHandle.Alloc(new char[text.Length + 2], GCHandleType.Pinned);
            var output = GCHandle.Alloc(new char[text.Length + 2], GCHandleType.Pinned);
            try
            {
                var error = 0;
                var length = Arabic(original.AddrOfPinnedObject(), text.Length, shaped.AddrOfPinnedObject(), text.Length + 2, 9, ref error);
                if (error > 0) return text;
                Set(bidi, shaped.AddrOfPinnedObject(), length, 0xfe, IntPtr.Zero, ref error);
                if (error > 0) return text;
                var written = Render(bidi, output.AddrOfPinnedObject(), text.Length + 2, 3, ref error);
                return error > 0 ? text : new string((char[])output.Target!, 0, written);
            }
            finally { Release(bidi); output.Free(); shaped.Free(); original.Free(); }
        }
    }

    private static Engine? Load()
    {
        var names = OperatingSystem.IsWindows() ? [Path.Combine(Environment.SystemDirectory, "icu.dll")]
            : OperatingSystem.IsMacOS() ? ["/usr/lib/libicucore.A.dylib"]
            : Enumerable.Range(65, 36).Reverse().Select(v => $"libicuuc.so.{v}").Prepend("libicuuc.so");
        foreach (var name in names)
        {
            if (!NativeLibrary.TryLoad(name, out var lib)) continue;
            foreach (var suffix in Enumerable.Range(65, 36).Reverse().Select(v => $"_{v}").Prepend(""))
            {
                T? Function<T>(string symbol) where T : Delegate => NativeLibrary.TryGetExport(lib, symbol + suffix, out var address)
                    ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;
                if (Function<Open>("ubidi_open") is { } open && Function<Close>("ubidi_close") is { } close
                    && Function<Shape>("u_shapeArabic") is { } shape && Function<Paragraph>("ubidi_setPara") is { } para
                    && Function<Write>("ubidi_writeReordered") is { } write) return new Engine(open, close, shape, para, write);
            }
            NativeLibrary.Free(lib);
        }
        return null;
    }
}
