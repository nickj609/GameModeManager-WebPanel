using System.Net.WebSockets;
using System.Text.Json;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Agents;

// /agent: where GameModeManager's agent connects. Cloudflare Access has already checked the service token on the
// agent hostname; this checks the server's own token, then reads messages until the link closes.
public sealed class AgentHub
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly AuditLog _audit;
    private readonly ILogger<AgentHub> _logger;
    private readonly History _history;
    private readonly Discord _discord;
    private readonly CancellationToken _panelStops;

    public AgentHub(PanelStore store, AgentRegistry registry, AuditLog audit, History history, Discord discord, ILogger<AgentHub> logger, IHostApplicationLifetime? lifetime = null)
    {
        _history = history;
        _discord = discord;
        _store = store;
        _registry = registry;
        _audit = audit;
        _logger = logger;
        // A removed server, or one with a new token: its link ends now, not at its next connect
        _store.Changed += CloseRevoked;
        _panelStops = lifetime?.ApplicationStopping ?? default;
        _panelStops.Register(CloseAll);
    }

    // The panel is stopping: every link ends now, with a normal close, so GameModeManager connects again as soon as there's a
    // panel. A web request that never ends would hold up the stop for the host's 30 seconds, and Docker ends the panel after 10,
    // before what's stopped last (Discord's posts, panel.db) had its turn
    private void CloseAll()
    {
        foreach (ServerView view in _registry.All())
            if (view.Connection is { } connection)
                _ = EndAsync(connection);
    }

    private static async Task EndAsync(AgentConnection connection)
    {
        await connection.CloseAsync(WebSocketCloseStatus.NormalClosure, "the panel is stopping");
        connection.Abort();   // One that doesn't answer the close
    }

    private static async Task DropAsync(AgentConnection stale, bool shared)
    {
        if (shared)
            await stale.CloseAsync(WebSocketCloseStatus.PolicyViolation, "another server connected with the same token");
        stale.Abort();
    }

    private void CloseRevoked()
    {
        foreach (ServerView view in _registry.All())
            if (view.Connection is { } connection && !StillValid(connection))
            {
                _logger.LogInformation("Agent {Server}: its token was replaced or it was removed; the link is closed", connection.Server);
                connection.Abort();
            }
    }

    private bool StillValid(AgentConnection connection) => _store.Current.Servers.Any(s =>
        s.Name.Equals(connection.Server, StringComparison.OrdinalIgnoreCase) && s.TokenHash.Equals(connection.TokenHash, StringComparison.OrdinalIgnoreCase));

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        string header = context.Request.Headers.Authorization.ToString();
        string token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..].Trim() : "";
        ServerEntry? server = token.Length == 0 ? null : _store.FindServerByToken(token);
        string from = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (server == null)
        {
            // Anyone who gets past Cloudflare Access can knock: each one is logged, but the audit log hears from an address
            // at most every 10 minutes
            _logger.LogWarning("Agent connect from {From} refused: unknown or missing server token", from);
            if (_refused.First(LimitKey.Of(context.Connection.RemoteIpAddress)))
                _audit.Write($"agent from {from}", "connect", null, false, "unknown or missing server token");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            KeepAliveInterval = TimeSpan.FromSeconds(30),
            KeepAliveTimeout = TimeSpan.FromSeconds(75)
        });

        CancellationToken stopping = context.RequestAborted;
        using var greeting = CancellationTokenSource.CreateLinkedTokenSource(stopping, _panelStops);
        HelloMessage? hello = await ReadHelloAsync(socket, greeting.Token);
        if (hello == null)
        {
            await SendErrorAsync(socket, "Expected hello first.", stopping);
            return;
        }
        if (hello.Protocol is < AgentProtocol.MinVersion or > AgentProtocol.Version)
        {
            string text = hello.Protocol > AgentProtocol.Version
                ? $"GameModeManager speaks protocol {hello.Protocol}; this panel speaks {AgentProtocol.Spoken}. Update the panel."
                : $"GameModeManager speaks protocol {hello.Protocol}; this panel speaks {AgentProtocol.Spoken}. Update GameModeManager.";
            _audit.Write($"agent {server.Name}", "connect", server.Name, false, text);
            await SendErrorAsync(socket, text, stopping);
            return;
        }

        var connection = new AgentConnection(server.Name, socket, hello, server.TokenHash) { RemoteAddress = context.Connection.RemoteIpAddress };
        connection.HoldForWelcome();
        // A server reconnecting while the panel still has its old link (the network cut it without a close, so the panel
        // only notices after the keep-alive timeout) gets in at once: the old link is dropped, the server stays online. Again
        // and again, it's two servers with one token (a copied folder): each throws the other out, and both logs say so
        if (_registry.Claim(server.Name, connection) is { } stale)
        {
            bool shared = _registry.Get(server.Name).KeepsChanging;
            if (shared)
                _logger.LogWarning("Agent {Server}: its link keeps being replaced by a new one. Check that no other server uses its token", server.Name);
            else
                _logger.LogInformation("Agent {Server} reconnected; its previous link is closed", server.Name);
            _ = DropAsync(stale, shared);
        }
        // The token may have been replaced while this link was saying hello
        if (!StillValid(connection))
            connection.Abort();
        if (_panelStops.IsCancellationRequested)   // Too late for CloseAll
            _ = EndAsync(connection);

        _logger.LogInformation("Agent {Server} connected from {From}: GameModeManager {Gmm}, CounterStrikeSharp {Css}",
            server.Name, from, hello.GmmVersion, hello.CssVersion);
        if (ServerNote.Another(server.Name, hello, _store.Current.Servers) is { } other)
            _logger.LogWarning("Agent {Server}: Panel.ServerName on that server is {Other}, which is another server here. Check that each has its own token", server.Name, other);
        if (AgentVersion.Parse(hello.GmmVersion) > AgentVersion.Expected)
            _logger.LogInformation("Agent {Server}: its GameModeManager is newer than the one this panel was made for ({Expected}). If a page misses something, update the panel", server.Name, AgentVersion.Expected);
        ServerView view = _registry.Get(server.Name);
        try
        {
            // Back after a short drop (a restart, the network) says nothing; back after an "offline" post says so
            if (_reportedOffline.TryRemove(server.Name, out _))
                _discord.Server(server.Name, true);
            await connection.WelcomeAsync(new WelcomeMessage { Server = server.Name, Protocol = hello.Protocol }, stopping);
            await ReadLoopAsync(socket, connection, view, server.Name, stopping);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or InvalidDataException or JsonException)
        {
            _logger.LogInformation("Agent {Server} link ended: {Reason}", server.Name, exception.Message);
        }
        finally
        {
            connection.FailAll();
            // A link replaced by a newer one leaves the server online: no offline note, no Discord post. One that ends because
            // the panel stops says nothing about the server either (History ends what's running by itself)
            if (_registry.Release(server.Name, connection) && !_panelStops.IsCancellationRequested)
            {
                _history.OnOffline(server.Name);
                _ = ReportIfStillOfflineAsync(server.Name);
                _logger.LogInformation("Agent {Server} disconnected", server.Name);
            }
            await connection.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye");
        }
    }

    private static async Task<HelloMessage?> ReadHelloAsync(WebSocket socket, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            string? text = await AgentConnection.ReceiveTextAsync(socket, timeout.Token);
            return text == null ? null : Read(text) as HelloMessage;
        }
        catch (Exception exception) when (exception is OperationCanceledException or JsonException or InvalidDataException or WebSocketException)
        {
            return null;
        }
    }

    // One message from the agent, checked before anything uses it: an object with a string type, no null in a list, and
    // what its type needs (a status object; a result's string id and true or false ok). Null: a type this panel doesn't
    // know (from a newer agent). A message of the wrong shape throws InvalidDataException or JsonException
    internal static object? Read(string text) => Read(text, out _);

    internal static object? Read(string text, out JsonElement status)
    {
        status = default;
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || TypeOf(root) is not string type)
            throw new InvalidDataException("a message without a type");
        NoNullItems(root);
        switch (type)
        {
            case "hello":
                return Typed<HelloMessage>(root);
            case "status":
                if (!root.TryGetProperty("status", out JsonElement snapshot) || snapshot.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("a status without its snapshot");
                status = snapshot.Clone();
                return Typed<StatusMessage>(root);
            case "event":
                return Typed<EventMessage>(root);
            case "chat":
                return Typed<ChatMessage>(root);
            case "result":
                if (!root.TryGetProperty("id", out JsonElement id) || id.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("ok", out JsonElement ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("a result without its id or ok");
                return Typed<ResultMessage>(root);
            default:
                return null;
        }
    }

    private static T Typed<T>(JsonElement root) =>
        root.Deserialize<T>(AgentProtocol.Read) ?? throw new InvalidDataException("an empty " + typeof(T).Name);

    // Lists never hold null in this protocol (the reader's null checks don't reach inside lists)
    private static void NoNullItems(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in element.EnumerateObject())
                NoNullItems(property.Value);
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Null)
                    throw new InvalidDataException("a null in a list");
                NoNullItems(item);
            }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _reportedOffline = new(StringComparer.OrdinalIgnoreCase);

    internal static TimeSpan ReportAfter { get; set; } = TimeSpan.FromMinutes(2);

    // Discord hears about a server only when it stays away 2 minutes: a restart drops the link briefly. Away in one go: one
    // that came back and left again meanwhile has its own 2 minutes, from then
    private async Task ReportIfStillOfflineAsync(string server)
    {
        DateTimeOffset? since = _registry.Find(server)?.OfflineSince;
        await Task.Delay(ReportAfter);
        if (_registry.Find(server) is { Online: false } view && view.OfflineSince == since && _reportedOffline.TryAdd(server, true))
            _discord.Server(server, false);
    }

    private async Task ReadLoopAsync(WebSocket socket, AgentConnection connection, ServerView view, string server, CancellationToken stopping)
    {
        while (true)
        {
            string? text = await AgentConnection.ReceiveTextAsync(socket, stopping);
            if (text == null)
                return;
            // Also seen here (a status comes every 30 s): a token replaced or a server removed from the command line
            if (!StillValid(connection))
                return;
            if (!connection.Messages.Take())
            {
                _logger.LogWarning("Agent {Server} sent over {Count} messages in a minute; the link is closed", server, AgentConnection.MessagesPerMinute);
                await connection.CloseAsync(WebSocketCloseStatus.PolicyViolation, "too many messages");
                return;
            }

            // A message of the wrong shape, or one that trips the panel up: logged, and the link closes as invalid data (1007);
            // the agent connects again, and the panel's other links carry on
            try
            {
                switch (Read(text, out JsonElement raw))
                {
                    case StatusMessage status:
                        view.SetStatus(status.Status, raw);
                        _history.OnStatus(server, status.Status);
                        break;
                    case EventMessage message:
                        view.AddEvent(message);
                        break;
                    case ChatMessage chat:
                        chat.At = DateTimeOffset.UtcNow;   // The game server's clock may be off, and lines go by time in the log
                        if (connection.Chat.Take(out bool first))
                            _history.OnChat(server, chat);
                        else if (first)
                            _logger.LogWarning("Agent {Server} sent over {Count} chat lines in a minute; the rest of them aren't kept", server, AgentConnection.ChatPerMinute);
                        break;
                    case ResultMessage result:
                        connection.Complete(result);
                        break;
                    // A second hello means nothing now; anything else is from a newer agent. Ignored, not fatal
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning("Agent {Server} sent a message the panel can't use ({Problem}); the link is closed", server, exception.Message);
                await connection.CloseAsync(WebSocketCloseStatus.InvalidPayloadData, "invalid message");
                return;
            }
        }
    }

    private static string? TypeOf(JsonElement root) =>
        root.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null;

    // Agent connects refused for a wrong token: when each address was last written to the audit log
    private readonly Refusals _refused = new(TimeProvider.System);

    internal sealed class Refusals(TimeProvider time)
    {
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
        public const int MaxAddresses = 10_000;   // Past this many at once, new addresses are only logged
        private readonly Dictionary<string, DateTimeOffset> _last = new();
        private DateTimeOffset _pruned;

        // Whether this refusal goes in the audit log: the address's first in the window
        public bool First(string from)
        {
            DateTimeOffset now = time.GetUtcNow();
            lock (_last)
            {
                if (now - _pruned > TimeSpan.FromMinutes(1))
                {
                    foreach (var (address, at) in _last.ToList())
                        if (now - at >= Window)
                            _last.Remove(address);
                    _pruned = now;
                }
                if (_last.TryGetValue(from, out DateTimeOffset last) && now - last < Window)
                    return false;
                if (!_last.ContainsKey(from) && _last.Count >= MaxAddresses)
                    return false;
                _last[from] = now;
                return true;
            }
        }
    }

    private static async Task SendErrorAsync(WebSocket socket, string text, CancellationToken stopping)
    {
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new ErrorMessage { Message = text }, AgentProtocol.Json);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, stopping);
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "refused", stopping);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
        }
    }
}
