using System.Net;
using GmmPanel.Auth;

namespace GmmPanel.Tests;

public class TrustedProxyTests
{
    [Theory]
    [InlineData("10.0.0.5", "10.0.0.5", "10.0.0.6")]
    [InlineData(" 10.0.0.0/8 ", "10.9.8.7", "11.0.0.1")]
    [InlineData("fd00::5", "fd00::5", "fd00::6")]
    [InlineData("fd00::/8", "fd12::1", "2001:db8::1")]
    public void AnAddressOrARangeIsTrustedAndNothingElse(string setting, string inside, string outside)
    {
        System.Net.IPNetwork trusted = TrustedProxy.Parse(setting);
        Assert.True(trusted.Contains(IPAddress.Parse(inside)));
        Assert.False(trusted.Contains(IPAddress.Parse(outside)));
    }

    [Theory]
    [InlineData("cloudflared")]
    [InlineData("10.0.0.0/33")]
    [InlineData("")]
    public void AnythingElseStopsTheStartAndNamesTheSetting(string setting) =>
        Assert.Contains("Panel:TrustedProxies", Assert.Throws<InvalidOperationException>(() => TrustedProxy.Parse(setting)).Message);
}
