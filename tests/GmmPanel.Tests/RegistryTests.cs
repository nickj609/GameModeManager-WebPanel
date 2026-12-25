using System.Net.WebSockets;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The servers the panel knows: one removed from panel.json goes once its link is down, and a map change GameModeManager didn't
// announce is noted whatever the agent's clock says
public sealed class RegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTime _time = new();

    public void Dispose() => TestFolder.Delete(_dir);

    private PanelStore Store(params string[] servers)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), JsonSerializer.Serialize(new PanelData { Servers = servers.Select(s => new ServerEntry { Name = s }).ToList() }));
        return new PanelStore(_dir, _time);
    }

    private static AgentConnection Link(string server) => new(server, WebSocket.CreateFromStream(new MemoryStream(), new WebSocketCreationOptions()), new HelloMessage(), "");

    [Fact]
    public void ARemovedServerGoesOnceItsLinkIsDown()
    {
        var registry = new AgentRegistry(Store("Surf", "Retakes"));
        registry.Get("Retakes");
        AgentConnection link = Link("Surf");
        registry.Claim("Surf", link);

        File.WriteAllText(Path.Combine(_dir, "panel.json"), JsonSerializer.Serialize(new PanelData()));   // Both removed (the CLI, say)
        _time.Advance(TimeSpan.FromSeconds(2));   // PanelStore rereads panel.json at most every 2 seconds
        Assert.False(registry.Forget("Surf"));   // Its link is still up
        Assert.True(registry.Forget("Retakes"));
        Assert.Null(registry.Find("Retakes"));

        Assert.True(registry.Release("Surf", link));
        Assert.Null(registry.Find("Surf"));   // Gone with its last link
        Assert.Empty(registry.All());
    }

    [Fact]
    public void AListedServerStaysAfterItsLinkCloses()
    {
        var registry = new AgentRegistry(Store("Surf"));
        AgentConnection link = Link("Surf");
        registry.Claim("Surf", link);
        Assert.True(registry.Release("Surf", link));
        Assert.NotNull(registry.Find("Surf"));
        Assert.False(registry.Find("Surf")!.Online);
    }

    private static StatusSnapshot On(string map) => new() { Map = new NamedItem { Name = map } };

    private static void Status(ServerView view, string map) =>
        view.SetStatus(On(map), JsonSerializer.SerializeToElement(new { map = new { name = map } }));

    // GameModeManager's own "map" event comes with the agent's time, which may be far off the panel's: it still counts
    [Fact]
    public void AnAnnouncedMapChangeIsntNotedTwiceWhateverTheAgentsClock()
    {
        var view = new ServerView("Surf");
        Status(view, "de_dust2");
        view.AddEvent(new EventMessage { Name = "map", Text = "Map changed to de_mirage", At = DateTimeOffset.UtcNow.AddHours(-5) });
        Status(view, "de_mirage");
        Assert.Single(view.Events);

        // A console changelevel: no event, so the panel notes it
        Status(view, "de_inferno");
        Assert.Equal(2, view.Events.Count);
        Assert.Equal("Map changed to de_inferno", view.Events[0].Text);
    }
}
