using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Agents;

// What the panel knows about one server. Kept after a disconnect, so a page can say "offline since ...".
public sealed partial class ServerView
{
    private readonly object _lock = new();
    private readonly LinkedList<EventMessage> _events = new();

    public ServerView(string name)
    {
        Name = name;
    }

    public string Name { get; }
    public AgentConnection? Connection { get; private set; }
    public StatusSnapshot? Status { get; private set; }
    public DateTimeOffset? StatusAt { get; private set; }
    public DateTimeOffset? OfflineSince { get; private set; }

    // Goes up whenever anything a page shows changes, so a page polling with its last revision gets "no change" cheaply.
    // Not for who's on (SetStatus)
    public long Revision { get; private set; }

    public bool Online => Connection != null;

    // Since when this link is up (the public pages' "online for")
    public DateTimeOffset? OnlineSince { get; private set; }

    // Where players connect: what the server reports (Panel.PublicAddress, net_public_adr, a public ip), else the address its
    // agent connected from with its game port. A hosted server usually connects out from its own address.
    public string? ConnectAddress
    {
        get
        {
            if (Status?.Server?.Address is { } reported && IsAddress(reported))
                return reported;
            System.Net.IPAddress? ip = Connection?.RemoteAddress;
            int port = Status?.Server?.Port ?? 0;
            if (ip == null || port <= 0)
                return null;
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            bool isPrivate = ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || System.Net.IPAddress.IsLoopback(ip) || b[0] is 0 or 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
            return isPrivate ? null : $"{ip}:{port}";
        }
    }

    // A name or IP address, with or without a port. It goes into steam://connect links, where anything more could start the
    // game with other options
    internal static bool IsAddress(string text) => text.Length <= 255 && AddressPattern().IsMatch(text);

    [System.Text.RegularExpressions.GeneratedRegex(@"^([A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?|\[[0-9A-Fa-f:.]+\])(:[0-9]{1,5})?\z")]
    private static partial System.Text.RegularExpressions.Regex AddressPattern();

    public List<EventMessage> Events
    {
        get { lock (_lock) return _events.ToList(); }
    }

    // A link that comes back within a minute (the network cut it; GameModeManager reconnects in about a second) or replaces
    // a link still up is the same session: "online for" keeps counting from when it first came up
    private static readonly TimeSpan SameSession = TimeSpan.FromSeconds(60);
    private DateTimeOffset? _lastOnlineSince;

    // When new links took over from one still up, the last 3. A cut link does that now and then; 3 times in 5 minutes is two
    // servers with one token, each throwing the other out
    private const int Changes = 3;
    private static readonly TimeSpan ChangesWithin = TimeSpan.FromMinutes(5);
    private readonly Queue<DateTimeOffset> _changes = new();

    public bool KeepsChanging => KeepsChangingAt(DateTimeOffset.UtcNow);

    internal bool KeepsChangingAt(DateTimeOffset now)
    {
        lock (_lock)
            return _changes.Count == Changes && now - _changes.Peek() < ChangesWithin;
    }

    public void SetConnection(AgentConnection? connection)
    {
        lock (_lock)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (connection != null && Connection != null)
            {
                _changes.Enqueue(now);
                if (_changes.Count > Changes)
                    _changes.Dequeue();
            }
            if (connection == null)
            {
                _lastOnlineSince = OnlineSince ?? _lastOnlineSince;
                OnlineSince = null;
                OfflineSince = now;
            }
            else
            {
                bool same = Connection != null || OfflineSince is { } off && now - off <= SameSession;
                OnlineSince = same ? OnlineSince ?? _lastOnlineSince ?? now : now;
                OfflineSince = null;
            }
            Connection = connection;
            Revision++;
        }
    }

    // The agent resends its status every 30 s; only a real change moves the revision, so pages aren't redrawn under the mouse.
    // Who's on (the roster) is kept but moves nothing: its pings and scores change in nearly every status, and the pages that
    // poll with the revision don't show it (the lists of who's on and the server's own page read it as they're drawn)
    public void SetStatus(StatusSnapshot status, JsonElement json)
    {
        string shown = Shown(json);
        lock (_lock)
        {
            DateTimeOffset? previous = StatusAt;
            StatusAt = DateTimeOffset.UtcNow;
            if (shown == _shown)
            {
                Status = status;
                return;
            }
            _shown = shown;
            // A map change GameModeManager didn't make (changelevel from a console, the web console included) sends no
            // event, so the new map in the status is noted here, unless GMM's own "map" event came since the status before.
            // Both by when they reached the panel: the agent's own clock (an event's At) may be minutes off the panel's
            string before = Status?.Map.Name ?? "", after = status.Map.Name ?? "";
            if (before.Length > 0 && after.Length > 0 && !string.Equals(before, after, StringComparison.OrdinalIgnoreCase)
                && !(_mapToldAt is { } told && (previous == null || told >= previous)))
            {
                _events.AddFirst(new EventMessage { Name = "map", Text = $"Map changed to {after}", Map = after, At = StatusAt.Value });
                while (_events.Count > 30)
                    _events.RemoveLast();
            }
            Status = status;
            ChangedAt = StatusAt;
            Revision++;
        }
    }

    private string? _shown;
    private DateTimeOffset? _mapToldAt;   // When GMM's own last "map" event reached the panel

    // The status without its roster, to compare
    private static string Shown(JsonElement status)
    {
        if (status.ValueKind != JsonValueKind.Object)
            return status.GetRawText();
        var shown = new StringBuilder();
        foreach (JsonProperty property in status.EnumerateObject())
            if (!property.Name.Equals("roster", StringComparison.OrdinalIgnoreCase))
                shown.Append(property.Name).Append(':').Append(property.Value.GetRawText()).Append(',');
        return shown.ToString();
    }

    public DateTimeOffset? ChangedAt { get; private set; }

    public void AddEvent(EventMessage message)
    {
        lock (_lock)
        {
            if (message.Name == "map")
                _mapToldAt = DateTimeOffset.UtcNow;
            _events.AddFirst(message);
            while (_events.Count > 30)
                _events.RemoveLast();
            Revision++;
        }
    }
}

public sealed class AgentRegistry
{
    private static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, ServerView> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly PanelStore? _store;
    private readonly ILogger<AgentRegistry>? _logger;
    private long _sweptAt;   // Environment.TickCount64 of the last sweep

    // store: panel.json's servers, so a server removed there (Site settings or the command line) doesn't stay here
    public AgentRegistry(PanelStore? store = null, ILogger<AgentRegistry>? logger = null)
    {
        _store = store;
        _logger = logger;
    }

    // What visitors choose the words of (a search, a page further on, a player) goes to a game server's database, so it's
    // limited twice. Each address has its share, over all servers: a third of what one server takes from everyone together
    // (AgentConnection.VisitorsPerMinute), so one visitor can't use that up. It's enough for a dozen players' profiles a minute
    public const int SharePerMinute = AgentConnection.VisitorsPerMinute / 3;
    internal PerMinuteEach Shares { get; } = new(SharePerMinute);

    // For a question, once, whichever servers it goes to
    public bool TakeShare() => Visitor.Address is not { } address || Shares.Take(address);

    // For each server it's asked of
    public bool TakeVisitor(AgentConnection connection)
    {
        if (Visitor.Address == null || connection.Visitors.Take(out bool first))
            return true;
        if (first)
            _logger?.LogWarning("Visitors' searches and profiles asked {Server} more than {Limit} questions this minute, so new ones have to wait for the next minute", connection.Server, AgentConnection.VisitorsPerMinute);
        return false;
    }

    public ServerView Get(string name) => _servers.GetOrAdd(name, key => new ServerView(key));

    public ServerView? Find(string name) => _servers.TryGetValue(name, out var view) ? view : null;

    public IEnumerable<ServerView> All()
    {
        SweepRemoved();
        return _servers.Values;
    }

    // A server taken off the list: its view goes once no link holds it (a link still up closes at its next message, as its
    // token no longer works, and goes then). True when it went
    public bool Forget(string name)
    {
        if (Find(name) is not { } view)
            return false;
        lock (view)
            return !view.Online && _servers.TryRemove(KeyValuePair.Create(view.Name, view));
    }

    // At most once a minute, as All is read: the views of servers panel.json no longer lists
    private void SweepRemoved()
    {
        long now = Environment.TickCount64;
        if (_store == null || now - Interlocked.Read(ref _sweptAt) < SweepEvery.TotalMilliseconds)
            return;
        Interlocked.Exchange(ref _sweptAt, now);
        foreach (string name in _servers.Keys.Where(name => !Listed(name)).ToList())
            Forget(name);
    }

    // A server's new link takes over. The link it replaces, if the panel still thought one was up (the network dropped it
    // without telling the panel), is returned to be closed. Only the server's own token gets here. A view a sweep took away
    // meanwhile (the server was removed and added again) is made again
    public AgentConnection? Claim(string name, AgentConnection connection)
    {
        while (true)
        {
            ServerView view = Get(name);
            lock (view)
            {
                if (Find(name) != view)
                    continue;
                AgentConnection? stale = view.Connection;
                view.SetConnection(connection);
                return stale;
            }
        }
    }

    // True when this link was still the server's: a link already replaced by a newer one leaves the server online. A server
    // no longer listed goes once its last link has
    public bool Release(string name, AgentConnection connection)
    {
        ServerView view = Get(name);
        bool released;
        lock (view)
        {
            if (view.Connection != connection)
                return false;
            view.SetConnection(null);
            released = true;
        }
        if (!Listed(name))
            Forget(name);
        return released;
    }

    // Whether panel.json lists the server (true when there's no store, or panel.json can't be read just now)
    private bool Listed(string name)
    {
        try
        {
            return _store == null || _store.Current.Servers.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }
}
