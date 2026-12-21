using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Shofli.Imaging;
using Shofli.Watching;

namespace Shofli.Tests;

public sealed class MigrationOutputTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("shofli-output-");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The unit-test build deliberately omits the Copilot runtime. Use the test
    // host's deps and runtime configuration with the real CLI entry point.
    private Task<byte[]> Run(params string[] args) => RunWithExit(0, null, args);

    private async Task<byte[]> RunWithExit(int expectedExit, string? errorText, params string[] args)
    {
        var host = typeof(MigrationOutputTests).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, WorkingDirectory = directory.FullName,
            ArgumentList = { "exec", "--runtimeconfig", Path.ChangeExtension(host, ".runtimeconfig.json"),
                "--depsfile", Path.ChangeExtension(host, ".deps.json"), typeof(ShofliApp).Assembly.Location }
        };
        start.Environment["SHOFLI_LIBRARY"] = directory.FullName;
        start.Environment["DOTNET_NOLOGO"] = "1";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!;
        child.StandardInput.Close();
        using var data = new MemoryStream();
        var error = child.StandardError.ReadToEndAsync(Token);
        await Task.WhenAll(child.StandardOutput.BaseStream.CopyToAsync(data, Token), child.WaitForExitAsync(Token));
        var stderr = await error;
        Assert.True(child.ExitCode == expectedExit, stderr);
        if (errorText != null) Assert.Contains(errorText, stderr);
        return data.ToArray();
    }

    [Fact]
    public async Task RedirectedLoginDoesNotStartADeviceFlowOrWriteToStdout()
    {
        Assert.Empty(await RunWithExit(2, "interactive terminal", "--login"));
        Assert.Empty(await RunWithExit(2, "on its own", "--login", "--json"));
    }

    [Theory]
    [InlineData("intake", 80, 24, "GO WATCH IT")]
    [InlineData("watching", 132, 42, "180°C")]
    [InlineData("results", 132, 42, "KEY MOMENTS")]
    public async Task MonochromeStdoutIsRawUtf8WithOneLfPerRow(string scene, int width, int height, string expected)
    {
        var data = await Run("--snapshot", scene, "--width", width.ToString(), "--height", height.ToString(),
            "--time", "9", "--color", "none", "--image", "sixel");
        Assert.False(data.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.DoesNotContain((byte)27, data);
        Assert.DoesNotContain((byte)'\r', data);
        Assert.Equal(height, data.Count(b => b == '\n'));
        Assert.Equal((byte)'\n', data[^1]);
        var text = new UTF8Encoding(false, true).GetString(data);
        Assert.Contains(expected, text);
        Assert.All(text.Split('\n').Take(height), row => Assert.Equal(width, DisplayText.Width(row)));
    }

    [Fact]
    public async Task ResumeAndSearchReadExistingLibraryFormatWithoutChangingLogicalText()
    {
        // The stored shape in v0.4.1 uses PascalCase, numeric source kinds,
        // absolute media references and no serialized RGB image data.
        var photo = Path.Combine(directory.FullName, "portrait.jpg");
        ImageComposer.SaveJpeg(new RgbImage(90,160, new byte[90 * 160 * 3]), photo);
        const string question = "مرحبا 12:34 café 180°C 界";
        var legacy = new
        {
            Verdict = "A saved watch", Rating = 8, TlDr = "A summary", Summary = "Details", Question = question,
            Source = new { Original = "https://www.youtube.com/watch?v=Sh0fl1Demo0", Kind = 0, YouTubeId = "Sh0fl1Demo0" },
            Video = new { Title = "Recording", DurationSeconds = 200 },
            Moments = new[] { new { Seconds = 90, Title = "Gauge", Caption = "Look here", FramePath = photo } },
            Evidence = new { Transcript = new[] { new { Start = 90, End = 95, Text = "לחץ 180°C" } }, Frames = Array.Empty<object>(), Ocr = Array.Empty<object>(), Vision = Array.Empty<object>() }
        };
        await File.WriteAllTextAsync(Path.Combine(directory.FullName, "legacy.json"), JsonSerializer.Serialize(legacy), Token);
        var search = await Run("search", "לחץ", "--json");
        using var hits = JsonDocument.Parse(search);
        Assert.Equal(90, hits.RootElement[0].GetProperty("Seconds").GetDouble());
        var markdown = Path.Combine(directory.FullName, "saved.md");
        var redirected = await Run("resume", "legacy", "--ascii", "-o", markdown);
        var plain = await Run("resume", "legacy", "--plain", "-o", Path.Combine(directory.FullName, "saved.html"));
        Assert.Equal(plain, redirected);
        Assert.DoesNotContain((byte)27, redirected);
        Assert.Contains(question, new UTF8Encoding(false, true).GetString(redirected), StringComparison.Ordinal);
        var md = await File.ReadAllTextAsync(markdown, Token);
        Assert.Contains(question, md);
        Assert.Contains("data:image/jpeg;base64,", await File.ReadAllTextAsync(Path.Combine(directory.FullName, "saved.html"), Token));
        var path = Path.Combine(directory.FullName, "report.json");
        using var stdout = JsonDocument.Parse(await Run("resume", "legacy", "--json", "-o", path));
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(path, Token));
        Assert.Equal(stdout.RootElement.GetRawText(), saved.RootElement.GetRawText());
        Assert.Equal(question, saved.RootElement.GetProperty("question").GetString());
        var link = saved.RootElement.GetProperty("moments")[0].GetProperty("link").GetString()!;
        Assert.Contains("t=90", link);
        Assert.Contains(link, md);
    }

    [Fact]
    public async Task ContactSheetSkipsMissingFilesAndLabelsActualFramesChronologically()
    {
        var first = Path.Combine(directory.FullName, "portrait.jpg");
        var last = Path.Combine(directory.FullName, "landscape.jpg");
        ImageComposer.SaveJpeg(new RgbImage(90, 160, new byte[90 * 160 * 3]), first);
        ImageComposer.SaveJpeg(DemoData.Paint(4, 100), last);
        var portrait = (await StbImage.LoadAsync(first, Token))!.Fit(320,180);
        Assert.Equal((101,180), (portrait.Width,portrait.Height));
        var sheet = await FrameAccess.SheetAsync([new("last", last, 100), new("missing", Path.Combine(directory.FullName, "gone.jpg"), 27),
            new("first", first, 15), new("duplicate", last, 100)], directory.FullName, "test", Token);
        Assert.NotNull(sheet);
        Assert.Equal(new[] {15d,100d}, sheet.Frames.Select(f => f.Seconds));
        var image = await StbImage.LoadAsync(sheet.Path, Token);
        Assert.NotNull(image);
        Assert.Equal((1618,462), (image.Width,image.Height));
        // Compare the timestamp plate to the expected pixel-font bits after JPEG compression.
        foreach (var (label, left) in new[] { ("#1 0:15", 14), ("#2 1:40", 820) })
        for (var i = 0; i < label.Length; i++)
        {
            if (label[i] == ' ') continue;
            var rows = PixelFont.Bitmap(label[i]);
            Assert.NotNull(rows);
            for (int y = 0; y < 7; y++)
            for (int x = 0; x < 5; x++)
                Assert.Equal(rows[y][x] == '1', image.GetPixel(left + 4 + (i*6+x)*3, 18 + y*3).R > 140);
        }
    }

    public void Dispose() => directory.Delete(true);
}
