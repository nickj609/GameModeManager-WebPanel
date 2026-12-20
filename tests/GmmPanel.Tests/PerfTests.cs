using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The panel's speed-ups: a page may get its answer sooner, never a different one, and never more rights
public sealed class PerfTests
{
    private readonly AgentRegistry _registry = new();

    // ---------- The Manage page's revision ----------

    [Fact]
    public void WhoIsOnMovesNoRevisionButIsKept()
    {
        ServerView view = _registry.Get("Test");
        Send(view, Status(players: 1, ping: 20, score: 3));
        long before = view.Revision;

        Send(view, Status(players: 1, ping: 35, score: 5));

        Assert.Equal(before, view.Revision);
        Assert.Equal(35, view.Status!.Roster![0].Ping);
        Assert.Equal(5, view.Status.Roster[0].Score);
    }

    [Fact]
    public void WhatManageShowsMovesTheRevision()
    {
        ServerView view = _registry.Get("Test");
        Send(view, Status(players: 1, ping: 20, score: 3));
        long before = view.Revision;

        Send(view, Status(players: 2, ping: 20, score: 3));
        Assert.Equal(before + 1, view.Revision);

        Send(view, Status(players: 2, ping: 20, score: 3, map: "de_mirage"));
        Assert.Equal(before + 2, view.Revision);
        Assert.Contains(view.Events, e => e.Name == "map");
    }

    // The page also redraws when what the viewer may do there changes
    [Fact]
    public void StampFollowsWhatTheRightsAllow()
    {
        var one = new Access(true, false, new HashSet<string> { "@css/generic", "@css/ban" }, new List<string> { "#mod" });
        var same = new Access(true, false, new HashSet<string> { "@css/ban", "@css/generic" }, new List<string> { "#mod" });
        var more = new Access(true, false, new HashSet<string> { "@css/generic", "@css/ban", "@css/kick" }, new List<string> { "#mod" });

        Assert.Equal(one.Stamp, same.Stamp);
        Assert.NotEqual(one.Stamp, more.Stamp);
        Assert.NotEqual(Access.Visitor.Stamp, new Access(true, false, new(), new()).Stamp);
    }

    // ---------- Helpers ----------

    private static string Status(int players, int ping, int score, string map = "de_dust2") =>
        $$"""{"players":{{players}},"maxPlayers":10,"map":{"name":"{{map}}"},"roster":[{"steamId":"76561198000000010","name":"A","team":"CT","score":{{score}},"ping":{{ping}}}]}""";

    private static void Send(ServerView view, string status)
    {
        using JsonDocument document = JsonDocument.Parse(status);
        view.SetStatus(document.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, document.RootElement);
    }
}
