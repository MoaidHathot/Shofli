using System.Text.Json;
using Shofli.Ui;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class DoctorTests
{
    private static readonly DoctorCheck[] Healthy =
    [
        new("shofli", "Shofli", CheckStatus.Ok, "1.2.3 on .NET 11"),
        new("copilot-runtime", "Copilot runtime", CheckStatus.Ok, "1.0.122 (protocol 3)")
    ];

    [Fact]
    public void ParsesTheDoctorFlag()
    {
        var options = AppOptions.Parse(["--doctor", "--json"], _ => null);
        Assert.True(options.Doctor);
        Assert.True(options.Json);
    }

    [Fact]
    public void JsonReportsEveryCheckWithLowercaseStatuses()
    {
        DoctorCheck[] checks = [.. Healthy, new("copilot-auth", "Copilot sign-in", CheckStatus.Fail, "not signed in", "run copilot")];
        using var json = JsonDocument.Parse(Doctor.Json(checks));
        Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
        var auth = json.RootElement.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "copilot-auth");
        Assert.Equal("fail", auth.GetProperty("status").GetString());
        Assert.Equal("run copilot", auth.GetProperty("hint").GetString());
    }

    [Fact]
    public void WarningsDoNotFailTheReport()
    {
        DoctorCheck[] checks = [.. Healthy, new("js-runtime", "JS runtime", CheckStatus.Warn, "not found", "install deno")];
        using var json = JsonDocument.Parse(Doctor.Json(checks));
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("Good to go, with a caveat or two.", Doctor.Render(checks, color: false, ascii: false));
    }

    [Fact]
    public void TextShowsHintsUnderFailures()
    {
        DoctorCheck[] checks = [.. Healthy, new("yt-dlp", "yt-dlp", CheckStatus.Fail, "not found", "deps install media")];
        var text = Doctor.Render(checks, color: false, ascii: true);
        Assert.Contains("x yt-dlp", text);
        Assert.Contains("-> deps install media", text);
        Assert.Contains("1 thing to fix", text);
        Assert.DoesNotContain('\x1b', text);
        Assert.DoesNotContain(text, ch => ch > 0x7E);
    }

    [Fact]
    public void ZakiraRunsFromAStableWorkingDirectory()
    {
        var directory = ReplayRunner.WorkingDirectory();
        Assert.True(Directory.Exists(directory));
        Assert.Equal("Shofli", Path.GetFileName(directory));
        Assert.Equal(directory, ReplayRunner.WorkingDirectory());
    }
}

public sealed class FailureTipsTests
{
    [Fact]
    public void TheYouTubeBotCheckSuggestsCookies()
    {
        var tips = FailedScene.Tips("ERROR: [youtube] Sign in to confirm you're not a bot. Use --cookies-from-browser").ToList();
        Assert.Contains(tips, tip => tip.Contains("--cookies-from-browser", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Couldn't decode the image on this page.")]
    [InlineData("The model couldn't generate a separate summary for both halves.")]
    public void OrdinaryWordsDoNotTriggerYouTubeAdvice(string error)
    {
        var tips = FailedScene.Tips(error).ToList();
        Assert.DoesNotContain(tips, tip => tip.Contains("cookies", StringComparison.Ordinal));
        Assert.DoesNotContain(tips, tip => tip.StartsWith("Rate limited", StringComparison.Ordinal));
    }

    [Fact]
    public void AMissingToolchainSuggestsInstallingIt()
    {
        var tips = FailedScene.Tips("yt-dlp was not found on PATH or in the portable directory.").ToList();
        Assert.Contains(tips, tip => tip.Contains("deps install media", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryFailureEndsWithTheWayOut()
    {
        var tips = FailedScene.Tips("Something odd happened.").ToList();
        Assert.Contains(tips, tip => tip.Contains("--doctor", StringComparison.Ordinal));
        Assert.StartsWith("Press R to retry", tips[^1], StringComparison.Ordinal);
    }
}
