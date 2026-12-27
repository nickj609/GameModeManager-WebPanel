using System.Net.WebSockets;
using GmmPanel.Agents;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The panel's side of a close: it starts one on an open link, and answers the agent's (1000 when GameModeManager unloads)
// with the agent's own status, so the agent's close completes instead of waiting out its timeout
public sealed class AgentCloseTests
{
    [Fact]
    public async Task TheAgentsCloseIsAnsweredWithItsOwnStatus()
    {
        var socket = new ClosingSocket(WebSocketState.CloseReceived, WebSocketCloseStatus.NormalClosure);
        var connection = new AgentConnection("Production", socket, new HelloMessage(), "hash");

        await connection.CloseAsync(WebSocketCloseStatus.InternalServerError, "bye");

        Assert.Equal(WebSocketCloseStatus.NormalClosure, Assert.Single(socket.Sent));
    }

    [Fact]
    public async Task AnOpenLinkIsClosedWithThePanelsStatus()
    {
        var socket = new ClosingSocket(WebSocketState.Open, null);
        var connection = new AgentConnection("Production", socket, new HelloMessage(), "hash");

        await connection.CloseAsync(WebSocketCloseStatus.InvalidPayloadData, "invalid message");

        Assert.Equal(WebSocketCloseStatus.InvalidPayloadData, Assert.Single(socket.Sent));
    }

    [Fact]
    public async Task AClosedLinkSendsNothing()
    {
        var socket = new ClosingSocket(WebSocketState.Closed, WebSocketCloseStatus.NormalClosure);
        var connection = new AgentConnection("Production", socket, new HelloMessage(), "hash");

        await connection.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye");

        Assert.Empty(socket.Sent);
    }

    private sealed class ClosingSocket(WebSocketState state, WebSocketCloseStatus? received) : WebSocket
    {
        public List<WebSocketCloseStatus> Sent { get; } = new();

        public override WebSocketCloseStatus? CloseStatus => received;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => state;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            Sent.Add(closeStatus);
            return Task.CompletedTask;
        }
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => CloseAsync(closeStatus, statusDescription, cancellationToken);
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();
        public override void Dispose() { }
    }
}
