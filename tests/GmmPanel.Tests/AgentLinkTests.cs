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

    // GameModeManager ends the link over a message past the limit, so one is refused before it's sent, whoever asks for it: a
    // signed-in player's name tag of a megabyte would keep the server off the panel. What comes after still arrives
    [Fact]
    public async Task ATooLongMessageIsNeverSent()
    {
        using WebSocket agent = await app.ConnectAsync("Alpha");
        AgentConnection link = app.Get<AgentRegistry>().Find("Alpha")!.Connection!;
        CommandResult refused = await link.RunAsync("skin_set", new() { ["nametag"] = new string('x', AgentProtocol.MaxMessageBytes) }, PanelApp.Player, "Penny");
        Assert.Equal((false, "That's too long to send to the server."), (refused.Ok, refused.Message));
        // Few characters, many bytes: what counts is what's sent
        Assert.False((await link.RunAsync("skin_set", new() { ["nametag"] = new string('é', AgentProtocol.MaxMessageBytes / 4) }, PanelApp.Player, "Penny")).Ok);

        Task<CommandResult> next = link.RunAsync("skin_set", new() { ["nametag"] = "Short" }, PanelApp.Player, "Penny");
        string? sent = await AgentConnection.ReceiveTextAsync(agent, CancellationToken.None);
        Assert.Contains("\"Short\"", sent);
        string id = System.Text.Json.JsonDocument.Parse(sent!).RootElement.GetProperty("id").GetString()!;
        await PanelApp.SendAsync(agent, $$"""{"type":"result","id":"{{id}}","ok":true,"message":"Saved."}""");
        Assert.True((await next).Ok);
        await agent.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
    }

    // The Skins form itself sends nothing near this
    [Theory]
    [InlineData("nametag")]
    [InlineData("stickers")]
    [InlineData("wear")]
    public async Task SkinsRefusesAFieldNoFormSends(string field)
    {
        var refused = await app.As(PanelApp.Player).PostAsync("/skins", $"weapon=7&{field}={new string('1', 1001)}");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);
        var taken = await app.As(PanelApp.Player).PostAsync("/skins", $"weapon=7&{field}={new string('1', 1000)}");
        Assert.NotEqual(System.Net.HttpStatusCode.BadRequest, taken.StatusCode);
    }

    // What an older panel wrote and wasn't imported (PanelDb.SetApart) is under Status, for the owner to find
    [Fact]
    public async Task StatusShowsRecordsThatWerentImported()
    {
        const string row = "Older panel's records";
        Assert.DoesNotContain(row, await app.As(PanelApp.Owner).ReadAsync("/site"));
        string folder = Path.Combine(app.Get<PanelStore>().DataDirectory, "not-imported-20261225-120000");
        Directory.CreateDirectory(folder);
        string page = await app.As(PanelApp.Owner).ReadAsync("/site");
        Directory.Delete(folder);
        Assert.Contains(row, page);
        Assert.Contains("not-imported-20261225-120000", page);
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
