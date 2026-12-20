using GmmPanel.Auth;

namespace GmmPanel.Tests;

// Which admin flag each part of the panel needs (Auth/PanelPermissions.cs)
public class PanelPermissionsTests
{
    [Theory]
    [InlineData("@css/root")]
    [InlineData("@css/changemap")]
    [InlineData("@my_plugin/vip-1")]
    public void TakesFlags(string flag) => Assert.True(PanelPermissions.IsFlag(flag));

    // Only something shaped like a flag is used from panel.json
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("css/root")]     // No @
    [InlineData("@css")]         // No /
    [InlineData("@/root")]       // Nothing before the /
    [InlineData("@css/ro ot")]
    [InlineData("@css/<b>")]
    [InlineData("#admin")]       // A group, not a flag
    public void RefusesAnythingElse(string? flag) => Assert.False(PanelPermissions.IsFlag(flag));

    [Fact]
    public void RefusesVeryLongFlags() => Assert.False(PanelPermissions.IsFlag("@css/" + new string('a', 60)));

    [Fact]
    public void AreasAndChoicesAreValid()
    {
        Assert.Equal(PanelPermissions.Areas.Length, PanelPermissions.Areas.Select(area => area.Id).Distinct().Count());
        Assert.All(PanelPermissions.Areas, area => Assert.True(PanelPermissions.IsFlag(area.Default), area.Id));
        Assert.All(PanelPermissions.Choices, flag => Assert.True(PanelPermissions.IsFlag(flag), flag));
    }

    // The riskiest areas need what the game asks for by default
    [Theory]
    [InlineData("console", "@css/rcon")]
    [InlineData("plugins", "@css/root")]
    [InlineData("appeals", "@css/unban")]
    public void RiskyAreasKeepTheirDefaults(string area, string flag) =>
        Assert.Equal(flag, PanelPermissions.Areas.Single(a => a.Id == area).Default);

    // An area the panel doesn't know needs @css/root: a typo never opens anything up
    [Fact]
    public void UnknownAreasNeedRoot() => Assert.Equal("@css/root", PanelPermissions.Need("no-such-area"));
}
