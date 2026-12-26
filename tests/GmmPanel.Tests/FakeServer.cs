using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// A game server for the tests, connected without a network: it answers each command as told, and can go quiet (Hung), as one
// that's loading a map or has hung, or leave (Disconnect)
internal sealed class FakeServer : WebSocket
{
    // CS2-SimpleAdmin's three lists and VIPCore's one
    public const string Plugins = """
        "data":[
          {"id":"simpleadmin","name":"CS2-SimpleAdmin","available":true,"lists":[
            {"id":"bans","label":"Bans","search":true,"flag":"@css/ban","filters":["active","all"],"actions":[]},
            {"id":"mutes","label":"Mutes","search":true,"flag":"@css/chat","filters":["active","all"],"actions":[]},
            {"id":"warns","label":"Warnings","search":true,"flag":"@css/kick","filters":["active","all"],"actions":[]}]},
          {"id":"vipcore","name":"VIPCore","available":true,"lists":[{"id":"vips","label":"VIPs","search":true,"flag":"@css/root","filters":[],"actions":[]}]}]
        """;

    private readonly AgentRegistry _registry;
    private readonly string _name;
    private readonly ConcurrentQueue<CommandMessage> _sent = new();
    private readonly ConcurrentQueue<CommandMessage> _waiting = new();
    public AgentConnection Connection { get; }
    public bool Hung { get; set; }
    public Exception? Broken { get; set; }   // What sending throws: a socket that closed a moment ago
    public Func<CommandMessage, ResultMessage> Answers { get; set; }

    // players: "SteamID=name" for each one on
    public FakeServer(AgentRegistry registry, string name, Func<CommandMessage, ResultMessage>? answers = null, string plugins = Plugins, string version = "")
    {
        (_registry, _name) = (registry, name);
        Answers = answers ?? (_ => Rows());
        Connection = new AgentConnection(name, this, new HelloMessage { Protocol = 1, Server = name, GmmVersion = version }, "hash");
        _registry.Claim(name, Connection);
        using JsonDocument document = JsonDocument.Parse($$"""{"players":0,"maxPlayers":10,"map":{"name":"de_dust2"},"roster":[],{{plugins}}}""");
        _registry.Get(name).SetStatus(document.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, document.RootElement);
    }

    // An answer with these rows
    public static ResultMessage Rows(params Dictionary<string, string?>[] rows) =>
        new() { Ok = true, Message = "", Data = new DataPage { Rows = rows.ToList(), Page = 1, PageSize = 25, Total = rows.Length } };

    public int Asked(string name) => _sent.Count(c => c.Name == name);

    public CommandMessage Last(string name) => _sent.Last(c => c.Name == name);

    public void Disconnect() => _registry.Release(_name, Connection);

    // What it was asked and didn't answer is answered now, so a test doesn't wait for the timeout
    public void Release()
    {
        while (_waiting.TryDequeue(out CommandMessage? command))
            Connection.Complete(new ResultMessage { Id = command.Id, Ok = false, Message = "Gone." });
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        if (Broken != null)
            throw Broken;
        CommandMessage command = JsonSerializer.Deserialize<CommandMessage>(buffer.AsSpan(), AgentProtocol.Json)!;
        _sent.Enqueue(command);
        if (Hung)
            _waiting.Enqueue(command);
        else
            _ = Task.Run(() =>
            {
                ResultMessage said = Answers(command);
                Connection.Complete(new ResultMessage { Id = command.Id, Ok = said.Ok, Message = said.Message, Data = said.Data });
            });
        return Task.CompletedTask;
    }

    public override WebSocketCloseStatus? CloseStatus => null;
    public override string? CloseStatusDescription => null;
    public override WebSocketState State => WebSocketState.Open;
    public override string? SubProtocol => null;
    public override void Abort() { }
    public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
    public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
    public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();
    public override void Dispose() { }
}
