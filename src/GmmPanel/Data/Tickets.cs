using System.Security.Cryptography;
using System.Text.Json;

namespace GmmPanel.Data;

// Ban appeals and player reports: the panel keeps them itself (data/tickets.json), as no supported plugin stores them.
// A signed-in player writes one on My profile; staff answer it under Moderate. Accepting an appeal unbans through
// CS2-SimpleAdmin (Moderate does that through the server, so it's checked and logged like any unban).
public sealed class Tickets
{
    public const int MaxText = 1000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly PanelStore _store;
    private readonly object _lock = new();
    private List<Ticket> _tickets;

    public Tickets(PanelStore store, ILogger<Tickets> logger)
    {
        _store = store;
        _path = Path.Combine(store.DataDirectory, "tickets.json");
        _tickets = JsonFile.Load<List<Ticket>>(_path, Json, logger);
    }

    public sealed class Ticket
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "";              // appeal or report
        public string Server { get; set; } = "";            // Reports: where it happened
        public List<string> Servers { get; set; } = new();  // Appeals: the servers whose bans it's about, whose staff answer it (empty: not known, all staff)
        public string SteamId { get; set; } = "";           // Who wrote it
        public string Name { get; set; } = "";
        public string TargetSteamId { get; set; } = "";     // Appeals: the writer; reports: who's reported
        public string TargetName { get; set; } = "";
        public string Text { get; set; } = "";
        public DateTimeOffset Created { get; set; }
        public string Status { get; set; } = "OPEN";        // OPEN, ACCEPTED, REJECTED, CLOSED
        public string HandledBy { get; set; } = "";
        public string HandledBySteamId { get; set; } = "";   // Their picture in the lists ("" on answers before it was kept)
        public DateTimeOffset? HandledAt { get; set; }
        public string Outcome { get; set; } = "";           // Reports: what staff did with the answer: CS2-SimpleAdmin's action label (Ban), "kick", "close" (no action), or "" (answered before this was kept)
        public int? OutcomeMinutes { get; set; }            // Its length, when it has one (0: permanent)
        public string OutcomeServer { get; set; } = "";     // A kick: where
        public List<Comment> Comments { get; set; } = new();   // Staff's comments; Public ones the writer sees on their profile
        public string Reason { get; set; } = "";            // Reports: cheating, griefing, abuse or other ("" before reasons existed)
        public bool? TargetWasOn { get; set; }              // Reports: whether they were on that server when it was sent (null: not known)
        public string ClaimedBy { get; set; } = "";         // "Looking at it": who, so two staff don't answer the same one
        public string ClaimedBySteamId { get; set; } = "";
        public DateTimeOffset? ClaimedAt { get; set; }

        public Ticket Clone()
        {
            var copy = (Ticket)MemberwiseClone();
            copy.Comments = Comments.ToList();
            copy.Servers = Servers.ToList();
            return copy;
        }
    }

    // Whether staff who have the list's flag on the servers allow lets through see this one (allow null: every server, panel
    // admins). A report is about the server it was sent from; an appeal about the servers whose bans it asks to lift, and
    // one that names none (sent before 2.7.0, or about a ban from a server not on this panel) is for all staff.
    public static bool Visible(Ticket ticket, Func<string, bool>? allow) =>
        allow == null || (ticket.Kind == "appeal" ? ticket.Servers.Count == 0 || ticket.Servers.Any(allow) : allow(ticket.Server));

    // The panel's servers that issued these active bans: each ban's origin (sa_servers' "ip:port", GameModeManager 2.7.0+)
    // matched with the server whose CS2-SimpleAdmin names itself that (its ServerKey)
    public static List<string> Issuers(IEnumerable<Dictionary<string, string?>> bans, IEnumerable<(string Server, string? Key)> servers)
    {
        var origins = bans.Where(b => string.Equals(b.GetValueOrDefault("status"), "ACTIVE", StringComparison.OrdinalIgnoreCase))
            .Select(b => b.GetValueOrDefault("origin")).OfType<string>().Where(o => o.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return servers.Where(s => s.Key is { Length: > 0 } key && origins.Contains(key)).Select(s => s.Server)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public sealed record Comment(string Name, string SteamId, DateTimeOffset At, string Text, bool Public);

    public const int MaxComment = 500;

    // A staff comment on an appeal or report, open or answered (50 at most)
    public bool AddComment(string id, Comment comment)
    {
        lock (_lock)
        {
            Ticket? ticket = _tickets.FirstOrDefault(t => t.Id == id);
            if (ticket == null || ticket.Comments.Count >= 50)
                return false;
            ticket.Comments.Add(comment);
            Save();
            return true;
        }
    }

    public static readonly string[] Reasons = { "cheating", "griefing", "abuse", "other" };

    // The words for a report's reason (translated where shown)
    public static string ReasonLabel(string reason) => reason switch
    {
        "cheating" => "Cheating",
        "griefing" => "Griefing",
        "abuse" => "Abuse or spam",
        "other" => "Other",
        _ => ""
    };

    // "Looking at it": claim it, or let it go (only whoever claimed it, unless it's over 2 hours old)
    public bool Claim(string id, string name, string steamId, bool claim)
    {
        lock (_lock)
        {
            Ticket? ticket = _tickets.FirstOrDefault(t => t.Id == id);
            if (ticket == null || ticket.Status != "OPEN")
                return false;
            bool stale = ticket.ClaimedAt is { } at && at < DateTimeOffset.UtcNow.AddHours(-2);
            if (ticket.ClaimedBySteamId.Length > 0 && ticket.ClaimedBySteamId != steamId && !stale)
                return false;
            ticket.ClaimedBy = claim ? name : "";
            ticket.ClaimedBySteamId = claim ? steamId : "";
            ticket.ClaimedAt = claim ? DateTimeOffset.UtcNow : null;
            Save();
            return true;
        }
    }

    // A player's other reports (newest first), for the report page
    public List<Ticket> ReportsAbout(string targetSteamId, string exceptId, Func<string, bool>? allow)
    {
        lock (_lock)
            return _tickets.Where(t => t.Kind == "report" && t.TargetSteamId == targetSteamId && t.Id != exceptId && allow?.Invoke(t.Server) != false)
                .OrderByDescending(t => t.Created).Select(Copy).ToList();
    }

    public List<Ticket> List(string kind, string filter, string search)
    {
        lock (_lock)
            return _tickets.Where(t => t.Kind == kind && (filter == "all" || t.Status == "OPEN"))
                .Where(t => search.Length == 0 || t.SteamId == search || t.TargetSteamId == search
                    || t.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || t.TargetName.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t => t.Created).Select(Copy).ToList();
    }

    public List<Ticket> By(string steamId)
    {
        lock (_lock)
            return _tickets.Where(t => t.SteamId == steamId || t.TargetSteamId == steamId).OrderByDescending(t => t.Created).Select(Copy).ToList();
    }

    public Ticket? Find(string id)
    {
        lock (_lock)
            return _tickets.FirstOrDefault(t => t.Id == id) is { } t ? Copy(t) : null;
    }

    // Open ones the viewer may read (Visible): allow null for every server
    public int Open(string kind, Func<string, bool>? allow = null)
    {
        lock (_lock)
            return _tickets.Count(t => t.Kind == kind && t.Status == "OPEN" && Visible(t, allow));
    }

    // Null when added; otherwise why not
    public string? Add(Ticket ticket)
    {
        lock (_lock)
        {
            if (ticket.Kind == "appeal" && _tickets.Any(t => t.Kind == "appeal" && t.SteamId == ticket.SteamId && t.Status == "OPEN"))
                return "You already have an open appeal. Staff will answer it here.";
            if (_tickets.Count(t => t.SteamId == ticket.SteamId && t.Created > DateTimeOffset.UtcNow.AddDays(-1)) >= 5)
                return "That's 5 in a day. Try again tomorrow.";
            ticket.Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
            ticket.Created = DateTimeOffset.UtcNow;
            ticket.Status = "OPEN";
            _tickets.Add(ticket);
            Save();
            return null;
        }
    }

    public bool SetStatus(string id, string status, string by, string bySteamId, string outcome = "", int? minutes = null, string server = "")
    {
        lock (_lock)
        {
            Ticket? ticket = _tickets.FirstOrDefault(t => t.Id == id);
            if (ticket == null || ticket.Status != "OPEN")
                return false;
            ticket.Status = status;
            ticket.HandledBy = by;
            ticket.HandledBySteamId = bySteamId;
            ticket.HandledAt = DateTimeOffset.UtcNow;
            ticket.Outcome = outcome;
            ticket.OutcomeMinutes = minutes;
            ticket.OutcomeServer = server;
            Save();
            return true;
        }
    }

    // allow: the servers whose reports the viewer may answer (null: all)
    // Answering one report can close the player's other open ones with it (the same answer, noted as such)
    public int CloseOthers(string targetSteamId, string exceptId, string by, string bySteamId, string note, Func<string, bool>? allow)
    {
        lock (_lock)
        {
            var others = _tickets.Where(t => t.Kind == "report" && t.TargetSteamId == targetSteamId && t.Id != exceptId && t.Status == "OPEN" && allow?.Invoke(t.Server) != false).ToList();
            foreach (Ticket t in others)
            {
                t.Status = "CLOSED";
                t.HandledBy = by;
                t.HandledBySteamId = bySteamId;
                t.HandledAt = DateTimeOffset.UtcNow;
                t.Comments.Add(new Comment(by, bySteamId, DateTimeOffset.UtcNow, note, false));
            }
            if (others.Count > 0)
                Save();
            return others.Count;
        }
    }

    // The cleanup's call: saving applies the retention
    public void Prune()
    {
        lock (_lock)
            Save();
    }

    private void Save()
    {
        // Answered tickets older than Retention.TicketDays go (0 keeps them)
        int days = _store.Current.Retention.TicketDays;
        if (days > 0)
            _tickets.RemoveAll(t => t.Status != "OPEN" && (t.HandledAt ?? t.Created) < DateTimeOffset.UtcNow.AddDays(-days));
        JsonFile.Save(_path, _tickets, Json);
    }

    private static Ticket Copy(Ticket t) => t.Clone();
}
