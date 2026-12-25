using System.Net.WebSockets;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// A game server's link as it really comes in: over /agent, with its token
[Collection(AloneCollection.Name)]
public sealed class AgentLinkTests(PanelApp app) : IClassFixture<PanelApp>
{
    // A server that sends without end (a broken plugin, or someone with its token) can't fill the database or keep the panel
    // busy: chat past its limit isn't kept, and past the limit of everything the link is closed
    [Fact]
    public async Task AServerThatFloodsThePanelIsCutOff()
    {
        using WebSocket agent = await app.ConnectAsync("Alpha");
        AgentConnection link = app.Get<AgentRegistry>().Find("Alpha")!.Connection!;
        link.Chat.Time = link.Messages.Time = new FakeTime();
        for (int i = 0; i < AgentConnection.ChatPerMinute + 50; i++)
            await PanelApp.SendAsync(agent, $$"""{"type":"chat","steamId":"{{PanelApp.Player}}","name":"Penny","team":"CT","text":"line {{i}}","teamOnly":false}""");
        for (int i = AgentConnection.ChatPerMinute + 50; i <= AgentConnection.MessagesPerMinute; i++)
            await PanelApp.SendAsync(agent, """{"type":"heartbeat"}""");
        WebSocketReceiveResult end = await agent.ReceiveAsync(new byte[1024], CancellationToken.None);
        Assert.Equal((WebSocketMessageType.Close, WebSocketCloseStatus.PolicyViolation), (end.MessageType, end.CloseStatus!.Value));
        await agent.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        Assert.Equal(AgentConnection.ChatPerMinute, app.Get<History>().Chat(null, PanelApp.Player, "", 1, 25, null).Total);
    }

    // A game server with a wrong clock: its lines still go in the log when they were said, not years away where the log's
    // clean-up takes them or they stay on top for good
    [Fact]
    public async Task AChatLineHasThePanelsTime()
    {
        const string steamId = "76561198000000077";
        using WebSocket agent = await app.ConnectAsync("Beta");
        await PanelApp.SendAsync(agent, $$"""{"type":"chat","steamId":"{{steamId}}","name":"Clocky","team":"T","text":"what year is it","teamOnly":false,"at":"2019-01-01T00:00:00Z"}""");
        await agent.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        History.ChatLine said = app.Get<History>().Chat(null, steamId, "", 1, 25, null).Rows.Single();
        Assert.InRange(said.At, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
    }
}
