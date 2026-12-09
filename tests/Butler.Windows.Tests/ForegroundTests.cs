using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class ForegroundAppClassifierTests
{
    [Fact]
    public void LeetCodeInBrowser_IsAlgorithmPractice()
    {
        var result = ForegroundAppClassifier.Classify("chrome", "两数之和 - 力扣（LeetCode）");
        Assert.Equal(ForegroundCategory.AlgorithmPractice, result.Category);
    }

    [Fact]
    public void Editor_IsCodeEditor()
    {
        var result = ForegroundAppClassifier.Classify("Code.exe", "Program.cs - Visual Studio Code");
        Assert.Equal(ForegroundCategory.CodeEditor, result.Category);
    }

    [Fact]
    public void Bilibili_IsVideoLearning()
    {
        var result = ForegroundAppClassifier.Classify("bilibili", "【公开课】线性代数 第 1 讲");
        Assert.Equal(ForegroundCategory.VideoLearning, result.Category);
    }

    [Fact]
    public void ChromeWithoutLearningTitle_IsBrowser()
    {
        var result = ForegroundAppClassifier.Classify("chrome", "GitHub - jiangchengeee/butler-intelligence");
        Assert.Equal(ForegroundCategory.Browser, result.Category);
    }

    [Fact]
    public void UnknownProcess_IsUnknown()
    {
        var result = ForegroundAppClassifier.Classify("somenewapp", "Some Window");
        Assert.Equal(ForegroundCategory.Unknown, result.Category);
        Assert.Equal("somenewapp", result.DisplayName);
    }

    [Theory]
    [InlineData("Chrome.EXE", "Chrome")]
    [InlineData("  code  ", "code")]
    [InlineData(null, "未知程序")]
    public void Normalize_StripsExtensionAndWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, ForegroundAppClassifier.Normalize(input));
    }
}

public class GamingDetectorTests
{
    private static readonly GamingDetector Detector = new(new[]
    {
        "cs2", "valorant", "genshinimpact", "javaw"
    });

    [Theory]
    [InlineData("cs2", "Counter-Strike 2")]
    [InlineData("CS2.EXE", "Counter-Strike 2")]
    [InlineData("valorant", "VALORANT")]
    [InlineData("GenshinImpact", "原神")]
    public void KnownGames_AreDetected(string process, string title)
    {
        Assert.True(Detector.IsGaming(process, title));
    }

    [Fact]
    public void JavaWithoutMinecraftTitle_IsNotGaming()
    {
        Assert.False(Detector.IsGaming("javaw", "IntelliJ IDEA"));
    }

    [Fact]
    public void JavaWithMinecraftTitle_IsGaming()
    {
        Assert.True(Detector.IsGaming("javaw", "Minecraft 1.21"));
    }

    [Fact]
    public void UnknownProcess_IsNotGaming()
    {
        Assert.False(Detector.IsGaming("notepad", "无标题 - 记事本"));
    }
}

public class WindowSegmentTrackerTests
{
    private static ForegroundInfo App(string name, string title = "title") => new(name, title);

    [Fact]
    public void FirstTick_StartsSegment()
    {
        var tracker = new WindowSegmentTracker(TimeSpan.FromMinutes(5));
        var start = DateTimeOffset.Now;

        Assert.Null(tracker.Tick(start, App("chrome")));
        Assert.Equal("chrome", tracker.Current!.ProcessName);
    }

    [Fact]
    public void AppChange_EmitsPreviousSegmentWithDuration()
    {
        var tracker = new WindowSegmentTracker(TimeSpan.FromMinutes(5));
        var start = DateTimeOffset.Now;

        tracker.Tick(start, App("chrome"));
        var segment = tracker.Tick(start.AddMinutes(2), App("code"));

        Assert.NotNull(segment);
        Assert.Equal("chrome", segment!.Info.ProcessName);
        Assert.Equal(TimeSpan.FromMinutes(2), segment.Duration);
    }

    [Fact]
    public void SameAppBeforeFlush_DoesNotEmit()
    {
        var tracker = new WindowSegmentTracker(TimeSpan.FromMinutes(5));
        var start = DateTimeOffset.Now;

        tracker.Tick(start, App("chrome"));
        Assert.Null(tracker.Tick(start.AddMinutes(1), App("chrome")));
    }

    [Fact]
    public void PeriodicFlush_EmitsPartialSegment()
    {
        var tracker = new WindowSegmentTracker(TimeSpan.FromMinutes(5));
        var start = DateTimeOffset.Now;

        tracker.Tick(start, App("chrome"));
        var segment = tracker.Tick(start.AddMinutes(5), App("chrome"));

        Assert.NotNull(segment);
        Assert.Equal(TimeSpan.FromMinutes(5), segment!.Duration);
    }

    [Fact]
    public void Reset_DropsCurrentSegment()
    {
        var tracker = new WindowSegmentTracker(TimeSpan.FromMinutes(5));
        var start = DateTimeOffset.Now;

        tracker.Tick(start, App("chrome"));
        tracker.Reset();
        Assert.Null(tracker.Current);
        Assert.Null(tracker.Flush(start.AddMinutes(1)));
    }
}
