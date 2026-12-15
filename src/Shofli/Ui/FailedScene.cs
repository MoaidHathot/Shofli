using Shofli.Rendering;

namespace Shofli.Ui;

internal static class FailedScene
{
    public static void Render(Canvas c, SceneContext ctx)
    {
        var theme = ctx.Theme;
        var watch = ctx.State.Watch!;
        Widgets.Backdrop(c, theme, ctx.Time, ctx.Snapshot);
        var layout = Layout.For(c);
        var card = layout.Card;
        var paper = ctx.Paper;
        Widgets.Card(c, card, theme, ctx.Time, "!!", "No signal", "OOPS", paper);
        ctx.Avatar.SetMood(Mood.Error, ctx.Time);
        var x = card.X + 4;
        var width = card.Width - 8;
        if (!layout.Compact)
        {
            var avatar = new Rect(x, card.Y + 4, layout.Spacious ? 34 : 26, layout.Spacious ? 14 : 10);
            ctx.Avatar.Draw(c, avatar, theme, ctx.Time, paper);
            x = avatar.Right + 5;
            width = card.Right - 5 - x;
        }
        var y = card.Y + 4;
        if (card.Height >= 24)
        {
            var danger = theme with { Primary = theme.Danger, Secondary = theme.Warning, Accent = theme.Danger };
            PixelFont.Draw(c, x, y, "OOPS", danger, ctx.Time, TitleEffect.Glitch);
            y += 6;
        }
        foreach (var line in DisplayText.Wrap(watch.Error ?? "Something went wrong.", width).Take(3))
            c.Text(x, y++, line, theme.Text, CellStyle.Bold, maxWidth: width);
        y++;
        if (watch.Hint is { } hint)
        {
            foreach (var line in hint.Split('\n').SelectMany(part => DisplayText.Wrap(part, width - 2)).Take(Math.Max(1, card.Bottom - 10 - y)))
            {
                c.Text(x, y, c.Ascii ? "|" : "│", theme.Warning);
                c.Text(x + 2, y++, line, theme.Muted, maxWidth: width - 2);
            }
            y++;
        }
        foreach (var tip in Tips(watch.Error + " " + watch.Hint))
        {
            foreach (var line in DisplayText.Wrap(tip, width - 2).Select((text, index) => (text, index)))
            {
                if (y >= card.Bottom - 4) break;
                if (line.index == 0)
                    c.Set(x, y, c.Ascii ? '*' : '◆', theme.Accent);
                c.Text(x + 2, y++, line.text, theme.Text, maxWidth: width - 2);
            }
        }
        IntakeScene.Breadcrumb(c, card, theme, paper, 1, ctx.Version);
        Widgets.Footer(c, card.X + 2, Math.Min(c.Height - 1, card.Bottom + 1), card.Width - 4, theme,
            [("R", "retry"), ("N", "new video"), ("Esc", "back"), ("Q", "quit")], "NO SIGNAL", theme.Danger);
    }

    public static IEnumerable<string> Tips(string text)
    {
        bool Has(string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);
        if (Has("Sign in to confirm") || Has("not a bot") || Has("cookies") || Has("age-restricted") || Has("confirm your age")
            || Has("members-only") || Has("Private video") || Has("is private"))
            yield return "Let me watch as you: retry with --cookies-from-browser firefox (or edge/chrome with that browser closed; they lock their cookies while open).";
        if (Has("HTTP Error 429") || Has("Too Many Requests") || Has("rate limit"))
            yield return "Rate limited. Give YouTube a minute, then retry.";
        if (Has("nsig") || Has("n challenge"))
            yield return "yt-dlp needs a JavaScript runtime: install node or deno, then retry.";
        if (Has("Unable to extract") || Has("nsig") || Has("HTTP Error 403"))
            yield return "An outdated yt-dlp is the usual suspect: dotnet dnx Zakira.Replay --yes -- deps install yt-dlp --force";
        if ((Has("yt-dlp") || Has("ffmpeg") || Has("ffprobe"))
            && (Has("not found") || Has("could not find") || Has("couldn't find") || Has("missing")))
            yield return "Zakira.Replay is missing its media tools: dotnet dnx Zakira.Replay --yes -- deps install media";
        if (Has("Copilot") || Has("GH_TOKEN") || Has("not signed in"))
            yield return "Copilot needs a signed-in account: run `copilot` once and /login, or set GH_TOKEN.";
        if (Has("start `dotnet`") || Has(" dnx"))
            yield return "Shofli runs Zakira.Replay through `dotnet dnx`; make sure the .NET 10+ SDK is on PATH.";
        yield return "shofli --doctor checks everything I need, in about ten seconds.";
        yield return "Press R to retry, or N to feed me something else.";
    }
}
