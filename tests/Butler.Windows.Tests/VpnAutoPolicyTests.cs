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
}
