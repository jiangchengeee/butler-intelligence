using Butler.Windows.Services;
using Butler.Windows.Services.Vpn;

namespace Butler.Windows.Tests;

public class VpnAutoPolicyTests
{
    [Theory]
    [InlineData("chrome", "Google 搜索 - Google Chrome", "Google")]
    [InlineData("chrome", "YouTube - Google Chrome", "YouTube")]
    [InlineData("msedge", "GitHub - Microsoft Edge", "GitHub")]
    [InlineData("firefox", "Wikipedia", "Wikipedia")]
    public void ForeignSite_InBrowser_IsDetected(string process, string title, string expected)
    {
        Assert.Equal(expected, VpnAutoPolicy.DetectSite(new ForegroundInfo(process, title)));
    }

    [Theory]
    [InlineData("chrome", "抖音 - 记录美好生活 - Google Chrome")]
    [InlineData("chrome", "设置 - Google Chrome")]
    [InlineData("chrome", "百度一下，你就知道 - Google Chrome")]
    public void DomesticOrBrowserSettings_AreNotDetected(string process, string title)
    {
        Assert.Null(VpnAutoPolicy.DetectSite(new ForegroundInfo(process, title)));
    }

    [Fact]
    public void ForeignWordOutsideBrowser_IsNotDetected()
    {
        Assert.Null(VpnAutoPolicy.DetectSite(new ForegroundInfo("notepad", "Google notes")));
    }

    [Theory]
    [InlineData("WindowsTerminal", "codex - Windows Terminal", "ChatGPT")]
    [InlineData("ChatGPT", "ChatGPT", "ChatGPT")]
    [InlineData("Claude", "Claude", "Claude")]
    [InlineData("chrome", "ChatGPT - Google Chrome", "ChatGPT")]
    public void AiAppsAndPages_AreDetected(string process, string title, string expected)
    {
        Assert.Equal(expected, VpnAutoPolicy.DetectSite(new ForegroundInfo(process, title)));
    }

    [Theory]
    [InlineData("无法访问此网站")]
    [InlineData("ERR_CONNECTION_RESET")]
    [InlineData("连接已重置")]
    [InlineData("无法连接")]
    [InlineData("site can't be reached")]
    public void BlockedPageTitle_IsDetected(string title)
    {
        Assert.True(VpnAutoPolicy.IsBlockedPageTitle(title));
    }

    [Theory]
    [InlineData("抖音精选电脑版")]
    [InlineData("GitHub - Google Chrome")]
    [InlineData("")]
    public void NormalPageTitle_IsNotBlocked(string title)
    {
        Assert.False(VpnAutoPolicy.IsBlockedPageTitle(title));
    }

    [Fact]
    public void BrowserProcesses_AreRecognized()
    {
        Assert.True(VpnAutoPolicy.IsBrowserProcess("chrome"));
        Assert.True(VpnAutoPolicy.IsBrowserProcess("msedge"));
        Assert.False(VpnAutoPolicy.IsBrowserProcess("notepad"));
    }

    [Theory]
    [InlineData("Gemini - 目前无法在你所在的国家/地区使用")]
    [InlineData("Gemini is not available in your country")]
    [InlineData("此服务在您所在地区不支持")]
    public void RegionBlockedTitle_IsDetected(string title)
    {
        Assert.True(VpnAutoPolicy.IsRegionBlockedTitle(title));
    }

    [Fact]
    public void NormalGeminiTitle_IsNotRegionBlocked()
    {
        Assert.False(VpnAutoPolicy.IsRegionBlockedTitle("Gemini - Google"));
    }

    [Theory]
    [InlineData("vimeo.com - Google Chrome", "vimeo.com")]
    [InlineData("example.org", "example.org")]
    public void BareDomainTitle_IsDetected(string title, string expected)
    {
        Assert.Equal(expected, VpnAutoPolicy.BareDomainOfTitle(title));
    }

    [Theory]
    [InlineData("抖音精选电脑版 - Google Chrome")]
    [InlineData("GitHub - Google Chrome")]
    [InlineData("Pastebin.com - #1 paste tool since 2002! - Google Chrome")]
    public void NormalLoadedPage_IsNotBareDomain(string title)
    {
        Assert.Null(VpnAutoPolicy.BareDomainOfTitle(title));
    }
}
