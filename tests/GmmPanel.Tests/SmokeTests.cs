using GmmPanel.Data;

namespace GmmPanel.Tests;

public class SmokeTests
{
    [Theory]
    [InlineData("76561197960265728", true)]     // The first real account
    [InlineData("76561197960265727", false)]    // One below it
    [InlineData("7656119796026572", false)]     // 16 digits
    [InlineData("7656119796026572x", false)]
    public void IsSteamId(string value, bool expected) => Assert.Equal(expected, History.IsSteamId(value));
}
