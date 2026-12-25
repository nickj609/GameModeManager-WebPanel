using System.Net.WebSockets;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// What Site settings says about a server whose link is up and still isn't right (Agents/ServerNote.cs)
public class ServerNoteTests
{
    private static readonly ServerEntry[] Servers = { new() { Name = "Alpha" }, new() { Name = "Beta" } };

    // The link stays up while nothing comes over it: an empty server asleep with an older GameModeManager, or a frozen one.
    // From 2.7.0 the agent works on an empty server too, so there it's never sleep
    [Theory]
    [InlineData("2.6.0", "asleep")]
    [InlineData("2.7.0", "frozen")]
    public void AServerThatWentQuietSaysWhy(string version, string why)
    {
        ServerView view = Connected("Alpha", "Alpha", version);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Assert.Null(ServerNote.Of(view, Servers, now + TimeSpan.FromMinutes(1)));                 // Connected, and its first status is on its way
        Assert.Contains(why, ServerNote.Of(view, Servers, now + TimeSpan.FromMinutes(4)));

        using JsonDocument document = JsonDocument.Parse("""{"players":0}""");
        view.SetStatus(document.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, document.RootElement);
        Assert.Null(ServerNote.Of(view, Servers));
        Assert.Contains(why, ServerNote.Of(view, Servers, view.StatusAt!.Value + ServerNote.Silent));
    }

    [Fact]
    public void AnOfflineServerHasNoNote() => Assert.Null(ServerNote.Of(new AgentRegistry().Get("Alpha"), Servers));

    // Two servers with each other's token show as each other. Only a name that's another server's says that: the agent's own
    // default ("Production") or a name of the owner's says nothing
    [Theory]
    [InlineData("Beta", true)]
    [InlineData("beta", true)]
    [InlineData("Alpha", false)]
    [InlineData("ALPHA", false)]
    [InlineData("Production", false)]
    [InlineData("", false)]
    public void AServerThatSaysItsAnotherIsNoted(string says, bool noted)
    {
        string? note = ServerNote.Of(Connected("Alpha", says, "2.7.0"), Servers);
        Assert.Equal(noted, note != null);
        if (noted)
            Assert.Contains("Beta", note);
    }

    private static ServerView Connected(string name, string says, string version)
    {
        var registry = new AgentRegistry();
        registry.Claim(name, new AgentConnection(name, new ClientWebSocket(), new HelloMessage { Protocol = 1, Server = says, GmmVersion = version }, "hash"));
        return registry.Get(name);
    }
}
