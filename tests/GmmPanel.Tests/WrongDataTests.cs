using System.Net;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace GmmPanel.Tests;

// What a hacked game server, a moderator or a stalled visitor can send stays theirs: no page breaks on it, the audit log
// keeps its size, and the panel still stops in time
[Collection(AloneCollection.Name)]
public sealed class WrongDataTests(PanelApp app) : IClassFixture<PanelApp>
{
    // Added up over the servers, a huge one failed every page for everyone
    [Fact]
    public async Task AnAbsurdPlayerCountBreaksNoPage()
    {
        AgentRegistry registry = app.Get<AgentRegistry>();
        SilentPagesTests.SetStatus(registry, "Alpha", """{"players":2147483647,"maxPlayers":-2147483648,"map":{"name":"de_dust2"},"roster":[]}""");
        SilentPagesTests.SetStatus(registry, "Beta", """{"players":2147483647,"maxPlayers":10,"map":{"name":"de_dust2"},"roster":[]}""");
        Assert.Equal((1024, 0), (registry.Get("Alpha").Status!.Players, registry.Get("Alpha").Status!.MaxPlayers));
        foreach (string page in new[] { "/", "/stats", "/report", "/overview", "/site", "/audit" })
            Assert.Equal((page, HttpStatusCode.OK), (page, (await app.As(PanelApp.Owner).GetAsync(page)).StatusCode));
    }

    // A store item, a mission or a VIP that ends in no year there is
    [Theory]
    [InlineData("1766750400", 2025)]
    [InlineData("99999999999999", null)]
    [InlineData("9223372036854775807", null)]
    [InlineData("-1", null)]
    [InlineData("0", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ATimeNoDateHasIsNone(string? sent, int? year) => Assert.Equal(year, GmmPanel.Protocol.UnixTime.Read(sent)?.Year);

    [Fact]
    public async Task ARefusedCommandIsLoggedCutShort()
    {
        var commands = app.Get<CommandService>();
        PanelUser moderator = PanelUser.ForTask(PanelApp.ModAlpha, "Mod", app.Get<PanelStore>());
        string text = new('a', 300_000);
        Assert.False((await commands.RunAsync(moderator, "Alpha", "map", new() { ["map"] = text })).Ok);
        Assert.False((await commands.RunAsync(moderator, "Alpha", text, new() { ["map"] = "de_dust2" })).Ok);
        List<AuditEntry> logged = app.Get<AuditLog>().Latest(2);
        Assert.All(logged, entry => Assert.InRange(entry.What.Length + entry.Detail.Length, 200, 1000));
        Assert.Contains(logged, entry => entry.What.StartsWith("map map=aaa", StringComparison.Ordinal));
    }

    // Docker kills after 10 seconds; what waits for Discord takes up to 3 of them
    [Fact]
    public void AStopWaitsAFewSecondsForVisitors() =>
        Assert.Equal(TimeSpan.FromSeconds(5), app.Get<IOptions<HostOptions>>().Value.ShutdownTimeout);
}
