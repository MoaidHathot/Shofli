namespace Shofli.Rendering;

internal sealed record Theme(string Name, Rgb Background, Rgb Surface, Rgb Primary, Rgb Secondary,
    Rgb Accent, Rgb Text, Rgb Muted, Rgb Success, Rgb Warning, Rgb Danger)
{
    public static readonly Theme[] All =
    [
        new("MATINEE", Rgb.Hex(0x090B17), Rgb.Hex(0x111528), Rgb.Hex(0x5EF0E0), Rgb.Hex(0xA58BFF),
            Rgb.Hex(0xFF8FD0), Rgb.Hex(0xEEF2FF), Rgb.Hex(0x8E9BC0), Rgb.Hex(0x6BF2A8), Rgb.Hex(0xFFD36E), Rgb.Hex(0xFF6B81)),
        new("POPCORN", Rgb.Hex(0x150D0B), Rgb.Hex(0x221613), Rgb.Hex(0xFFD36E), Rgb.Hex(0xFF6B6B),
            Rgb.Hex(0xFFB38A), Rgb.Hex(0xFFF6EA), Rgb.Hex(0xC2A495), Rgb.Hex(0x9BE38F), Rgb.Hex(0xFFE08A), Rgb.Hex(0xFF5A5A)),
        new("SYNTHWAVE", Rgb.Hex(0x0E0718), Rgb.Hex(0x1A0D29), Rgb.Hex(0xFF4FD8), Rgb.Hex(0x4FC3FF),
            Rgb.Hex(0xFFA14F), Rgb.Hex(0xFCEFFF), Rgb.Hex(0xA98DC4), Rgb.Hex(0x6CF5C2), Rgb.Hex(0xFFD15C), Rgb.Hex(0xFF5C8A)),
        new("NOIR", Rgb.Hex(0x0A0C0F), Rgb.Hex(0x14181D), Rgb.Hex(0xDDE6EE), Rgb.Hex(0x6FE3C1),
            Rgb.Hex(0xF5C451), Rgb.Hex(0xF4F7FA), Rgb.Hex(0x8B98A5), Rgb.Hex(0x6FE3A1), Rgb.Hex(0xF5C451), Rgb.Hex(0xFF7A7A))
    ];

    public Rgb Panel => Rgb.Lerp(Surface, Background, 0.35);

    public static int IndexOf(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return 0;
        var index = Array.FindIndex(All, theme => theme.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index;
    }

    public static Theme Blend(Theme from, Theme to, double amount) => new(to.Name,
        Rgb.Lerp(from.Background, to.Background, amount), Rgb.Lerp(from.Surface, to.Surface, amount),
        Rgb.Lerp(from.Primary, to.Primary, amount), Rgb.Lerp(from.Secondary, to.Secondary, amount),
        Rgb.Lerp(from.Accent, to.Accent, amount), Rgb.Lerp(from.Text, to.Text, amount),
        Rgb.Lerp(from.Muted, to.Muted, amount), Rgb.Lerp(from.Success, to.Success, amount),
        Rgb.Lerp(from.Warning, to.Warning, amount), Rgb.Lerp(from.Danger, to.Danger, amount));

    // A looping three-stop gradient through the palette's signature colors.
    public Rgb Spectrum(double position)
    {
        position = (position % 1 + 1) % 1;
        return position switch
        {
            < 1.0 / 3 => Rgb.Lerp(Primary, Secondary, position * 3),
            < 2.0 / 3 => Rgb.Lerp(Secondary, Accent, (position - 1.0 / 3) * 3),
            _ => Rgb.Lerp(Accent, Primary, (position - 2.0 / 3) * 3)
        };
    }
}
