using Shofli.Watching;

namespace Shofli.Tests;

public sealed class OptionsTests
{
    private static AppOptions Parse(params string[] args) => AppOptions.Parse(args, _ => null);

    [Fact]
    public void ExtraWordsAfterTheLinkBecomeTheQuestion()
    {
        var options = Parse("https://youtu.be/jNQXAC9IVRw", "what", "animal", "is", "it?");
        Assert.Equal("https://youtu.be/jNQXAC9IVRw", options.Url);
        Assert.Equal("what animal is it?", options.Question);
    }

    [Fact]
    public void DefaultsToAstraWithExtraHighReasoning()
    {
        var options = Parse();
        Assert.Equal("gpt-6.3-astra", options.Model);
        Assert.Equal("xhigh", options.Effort);
        Assert.Null(options.Url);
    }

    [Fact]
    public void EnvironmentConfiguresTheModelAndEffort()
    {
        var environment = new Dictionary<string, string> { ["SHOFLI_MODEL"] = "claude-opus-5.5", ["SHOFLI_REASONING"] = "high" };
        var options = AppOptions.Parse([], name => environment.GetValueOrDefault(name));
        Assert.Equal("claude-opus-5.5", options.Model);
        Assert.Equal("high", options.Effort);
    }

    [Fact]
    public void FlagsOverrideTheEnvironment()
    {
        var options = AppOptions.Parse(["-m", "gpt-6-luna", "-r", "low", "--moments", "6", "--frames", "40"],
            name => name == "SHOFLI_MODEL" ? "claude-opus-5.5" : null);
        Assert.Equal("gpt-6-luna", options.Model);
        Assert.Equal("low", options.Effort);
        Assert.Equal(6, options.Moments);
        Assert.Equal(40, options.Frames);
    }

    [Theory]
    [InlineData("--reasoning", "ludicrous")]
    [InlineData("--moments", "11")]
    [InlineData("--moments", "4")]
    [InlineData("--theme", "beige")]
    [InlineData("--wat", "1")]
    public void RejectsInvalidValues(string option, string value) =>
        Assert.Throws<ArgumentException>(() => Parse(option, value));

    [Fact]
    public void AnOptionNeedsItsValue() => Assert.Throws<ArgumentException>(() => Parse("--model"));

    [Fact]
    public void ReplayPackageIsPinnedByDefault() => Assert.Equal("Zakira.Replay@0.17.6", Parse().Replay);
}

public sealed class VideoSourceTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw")]
    [InlineData("https://youtube.com/watch?v=jNQXAC9IVRw&t=4s")]
    [InlineData("https://m.youtube.com/watch?feature=share&v=jNQXAC9IVRw")]
    [InlineData("https://youtu.be/jNQXAC9IVRw?si=abc")]
    [InlineData("https://www.youtube.com/shorts/jNQXAC9IVRw")]
    [InlineData("https://www.youtube.com/live/jNQXAC9IVRw")]
    [InlineData("https://www.youtube.com/embed/jNQXAC9IVRw")]
    [InlineData("jNQXAC9IVRw")]
    public void RecognizesYouTube(string input)
    {
        Assert.True(VideoSource.TryParse(input, out var source, out _));
        Assert.Equal(SourceKind.YouTube, source.Kind);
        Assert.Equal("jNQXAC9IVRw", source.YouTubeId);
    }

    [Fact]
    public void OtherPagesAreWebSources()
    {
        Assert.True(VideoSource.TryParse("https://build.microsoft.com/sessions/abc", out var source, out _));
        Assert.Equal(SourceKind.Web, source.Kind);
        Assert.Equal("https://build.microsoft.com/sessions/abc#t=75", source.DeepLink(75.9));
    }

    [Fact]
    public void LocalFilesAreAccepted()
    {
        var path = Path.GetTempFileName();
        try
        {
            Assert.True(VideoSource.TryParse(path, out var source, out _));
            Assert.Equal(SourceKind.LocalFile, source.Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a link")]
    [InlineData("ftp://example.com/video.mp4")]
    public void RejectsWhatItCannotWatch(string input)
    {
        Assert.False(VideoSource.TryParse(input, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void YouTubeDeepLinksUseWholeSeconds()
    {
        VideoSource.TryParse("https://youtu.be/jNQXAC9IVRw", out var source, out _);
        Assert.Equal("https://www.youtube.com/watch?v=jNQXAC9IVRw&t=754s", source.DeepLink(754.9));
    }
}

public sealed class TimeTests
{
    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59.9, "0:59")]
    [InlineData(754, "12:34")]
    [InlineData(3723, "1:02:03")]
    public void Stamps(double seconds, string expected) => Assert.Equal(expected, Time.Stamp(seconds));

    [Theory]
    [InlineData("1:02:03", 3723)]
    [InlineData("12:34", 754)]
    [InlineData("(2:15)", 135)]
    [InlineData("[0:05]", 5)]
    [InlineData("90", 90)]
    [InlineData("90.5", 90.5)]
    public void ParsesTimestamps(string text, double expected)
    {
        Assert.True(Time.TryParse(text, out var seconds));
        Assert.Equal(expected, seconds, 3);
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("1:xx")]
    [InlineData("-5")]
    public void RejectsNonsense(string text) => Assert.False(Time.TryParse(text, out _));

    [Theory]
    [InlineData(999L, "999")]
    [InlineData(1_200L, "1.2K")]
    [InlineData(3_870_000L, "3.9M")]
    [InlineData(451_365_864L, "451.4M")]
    [InlineData(2_000_000_000L, "2B")]
    public void CountsLikeYouTube(long value, string expected) => Assert.Equal(expected, Time.Count(value));

    [Fact]
    public void SaysHowLongAgo()
    {
        var today = new DateOnly(2026, 12, 15);
        Assert.Equal("today", Time.Ago(today, today));
        Assert.Equal("23 days ago", Time.Ago(today.AddDays(-23), today));
        Assert.Equal("21 years ago", Time.Ago(new DateOnly(2005, 4, 24), today));
    }
}
