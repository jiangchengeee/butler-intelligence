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
}
