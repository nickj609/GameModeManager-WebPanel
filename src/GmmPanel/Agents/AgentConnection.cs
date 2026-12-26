using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Agents;

// Partly: done on some of the servers or players, not on all (its toast is amber, not red)
public sealed record CommandResult(bool Ok, string Message, FollowUp? FollowUp = null, string? Output = null, DataPage? Data = null, bool Partly = false);

// One game server's live link. Reading happens in AgentHub's loop; sending is locked so frames never interleave.
public sealed class AgentConnection
{
    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<CommandResult>> _pending = new();

    // A link that dropped while commands waited: each one says so in its own request's language (RunAsync), not the language
    // of the request that noticed the drop
    private static readonly CommandResult Dropped = new(false, "");

    public AgentConnection(string server, WebSocket socket, HelloMessage hello, string tokenHash)
    {
        TokenHash = tokenHash;
        Server = server;
        _socket = socket;
        Hello = hello;
    }

    public string Server { get; }

    // The token this link signed in with (its hash): once panel.json has another, or the server is gone, the link ends
    public string TokenHash { get; }

    // Where the agent connected from (cloudflared passes the real address): the Connect fallback when the server reports none
    public System.Net.IPAddress? RemoteAddress { get; set; }
    public HelloMessage Hello { get; }
    public DateTimeOffset Since { get; } = DateTimeOffset.UtcNow;

    public Task SendAsync<T>(T message, CancellationToken cancel) => SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, AgentProtocol.Json), cancel);

    // The welcome goes first: GameModeManager takes any other first message for a refusal and stays away for 5 minutes. Held
    // before pages can see the link, so what one asks meanwhile waits behind it
    public void HoldForWelcome() => _sendLock.Wait();

    public Task WelcomeAsync(WelcomeMessage welcome, CancellationToken cancel) => SendHeldAsync(JsonSerializer.SerializeToUtf8Bytes(welcome, AgentProtocol.Json), cancel);

    private async Task SendAsync(byte[] bytes, CancellationToken cancel)
    {
        await _sendLock.WaitAsync(cancel);
        await SendHeldAsync(bytes, cancel);
    }

    private async Task SendHeldAsync(byte[] bytes, CancellationToken cancel)
    {
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancel);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    // How long a command waits for its answer, and how long after a question went unanswered the next ones aren't asked: a
    // page asks several things of a server, and a hung one would cost each its own 15 seconds. Clearly longer than the wait,
    // or a server that stays hung would cost it again and again. Reads only: a person's command is always sent. Any answer
    // ends it early, a late one too, and a server that answered something meanwhile is slow with one question, not hung
    internal static TimeSpan AnswerWait { get; set; } = TimeSpan.FromSeconds(15);
    internal static TimeSpan QuietFor { get; set; } = TimeSpan.FromSeconds(60);
    private long _quietUntil, _answeredAt;   // Environment.TickCount64
    public bool Quiet => Environment.TickCount64 < Interlocked.Read(ref _quietUntil);

    // Searches, pages and players that visitors ask for (PublicData, Ranks): they choose the words, so what's kept for a
    // minute doesn't hold them back. All of them together get this many a minute from one server, more than a busy site
    // needs and little for the server, and one address a third of it (AgentRegistry.TakeShare). Past it the page says to wait
    internal const int VisitorsPerMinute = 300;
    public PerMinute Visitors { get; } = new(VisitorsPerMinute);
    public const string TooMany = "Too many requests. Wait a moment.";

    // What the server may send: far more than a full one does. Chat lines past theirs aren't kept (each is written to
    // panel.db), and a link past Messages is closed
    internal const int ChatPerMinute = 600, MessagesPerMinute = 3000;
    public PerMinute Chat { get; } = new(ChatPerMinute);
    public PerMinute Messages { get; } = new(MessagesPerMinute);

    // Send a command and wait for GameModeManager's answer. It runs on the next game frame, so this is quick unless
    // the server is hung or the link dropped.
    public async Task<CommandResult> RunAsync(string name, Dictionary<string, string> args, string adminSteamId, string adminName)
    {
        bool reads = name is "query" or "store" or "skins";
        if (reads && Quiet)
            return new CommandResult(false, Lang.T("The server isn't answering. Try again in a moment."));
        long asked = Environment.TickCount64;
        CommandResult Late()
        {
            if (Interlocked.Read(ref _answeredAt) <= asked)
                Interlocked.Exchange(ref _quietUntil, Environment.TickCount64 + (long)QuietFor.TotalMilliseconds);
            return new CommandResult(false, Lang.T(reads ? "The server isn't answering. Try again in a moment." : "The server didn't answer within 15 seconds. The command may still run, so check before trying again."));
        }
        string id = Guid.NewGuid().ToString("N");
        // GameModeManager ends the link over a message past the limit (its own is the same), so one is never sent: anyone
        // signed in could keep their server off the panel with it
        byte[] message = JsonSerializer.SerializeToUtf8Bytes(new CommandMessage { Id = id, Name = name, Args = args, AdminSteamId = adminSteamId, AdminName = adminName }, AgentProtocol.Json);
        if (message.Length > AgentProtocol.MaxMessageBytes)
            return new CommandResult(false, Lang.T("That's too long to send to the server."));
        var waiting = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiting;
        try
        {
            using var timeout = new CancellationTokenSource(AnswerWait);
            await SendAsync(message, timeout.Token);
            Task finished = await Task.WhenAny(waiting.Task, Task.Delay(Timeout.Infinite, timeout.Token));
            if (finished != waiting.Task)
                return Late();
            CommandResult result = await waiting.Task;
            return ReferenceEquals(result, Dropped) ? new CommandResult(false, Lang.T("The link to the server dropped. Check the status before trying again.")) : result;
        }
        catch (OperationCanceledException)
        {
            return Late();
        }
        // InvalidOperationException: a socket that closed between the page taking the link and this command's turn to be sent
        catch (Exception error) when (error is WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            return new CommandResult(false, Lang.T("The link to the server dropped before the command was sent."));
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public void Complete(ResultMessage result)
    {
        Interlocked.Exchange(ref _answeredAt, Environment.TickCount64);
        Interlocked.Exchange(ref _quietUntil, 0);
        if (_pending.TryRemove(result.Id, out var waiting))
            waiting.TrySetResult(new CommandResult(result.Ok, result.Message, result.FollowUp, result.Output, result.Data));
    }

    public void FailAll()
    {
        foreach (var id in _pending.Keys)
            if (_pending.TryRemove(id, out var waiting))
                waiting.TrySetResult(Dropped);
    }

    // Ends a link at once, without a close handshake: a stale one, replaced by the server's new link, whose other end is gone
    public void Abort() => _socket.Abort();

    public async Task CloseAsync(WebSocketCloseStatus status, string reason)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            // Open: ours goes first. CloseReceived: the agent closed (1000 when GameModeManager unloads), so its own status is
            // sent back and its close completes instead of waiting out its timeout
            WebSocketState state = _socket.State;
            if (state is WebSocketState.Open or WebSocketState.CloseReceived)
                await _socket.CloseAsync(state == WebSocketState.CloseReceived ? _socket.CloseStatus ?? status : status, reason, timeout.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
        }
    }

    public static async Task<string?> ReceiveTextAsync(WebSocket socket, CancellationToken cancel)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, cancel);
            if (received.MessageType == WebSocketMessageType.Close)
                return null;
            if (received.MessageType != WebSocketMessageType.Text)
                throw new InvalidDataException("Only text messages are allowed.");
            message.Write(buffer, 0, received.Count);
            if (message.Length > AgentProtocol.MaxMessageBytes)
                throw new InvalidDataException("Message too large.");
            if (received.EndOfMessage)
                return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
        }
    }
}
