using Butler.Windows.Services;

namespace Butler.Windows.Tests;

public class RemoteAccessServiceTests
{
    [Fact]
    public void UbuntuGuide_ContainsSshAndXrdpSteps()
    {
        Assert.Contains("openssh-server", RemoteAccessService.UbuntuGuide);
        Assert.Contains("xrdp", RemoteAccessService.UbuntuGuide);
        Assert.Contains("ufw allow 22/tcp", RemoteAccessService.UbuntuGuide);
    }

    [Fact]
    public void Describe_ContainsRdpStatusAndAddress()
    {
        var text = RemoteAccessService.Describe();
        Assert.Contains("Windows 远程桌面", text);
        Assert.Contains("3389", text);
        Assert.Contains("本机 IP", text);
    }

    [Fact]
    public void IpAddresses_ReturnsSomethingOrNotFound()
    {
        var addresses = RemoteAccessService.GetIPv4Addresses();
        Assert.False(string.IsNullOrWhiteSpace(addresses));
    }

    [Fact]
    public void ParseAllowedIps_AcceptsValidAndSkipsJunk()
    {
        var list = RemoteAccessService.ParseAllowedIps("1.2.3.4, 100.64.0.0/10；bad-ip, 999.1.1.1, 5.6.7.8/33");
        Assert.Equal(new[] { "1.2.3.4", "100.64.0.0/10" }, list);
    }

    [Fact]
    public void ParseAllowedIps_EmptyReturnsEmpty()
    {
        Assert.Empty(RemoteAccessService.ParseAllowedIps(""));
        Assert.Empty(RemoteAccessService.ParseAllowedIps(null));
    }

    [Fact]
    public void DefaultAllowedIps_IncludesTailscaleRange()
    {
        var list = RemoteAccessService.DefaultAllowedIps();
        Assert.Contains("100.64.0.0/10", list);
    }
}
