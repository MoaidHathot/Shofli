namespace Shofli.Rendering;

internal static class Palettes
{
    public static readonly Theme[] All = [Themes.Matinee, Themes.Popcorn, Themes.Synthwave, Themes.Noir];
    public static Theme Default => All[0];
    public static int IndexOf(string? name) => Math.Max(0, Array.FindIndex(All,
        theme => theme.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
}
