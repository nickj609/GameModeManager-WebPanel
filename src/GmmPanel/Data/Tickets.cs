using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// Ban appeals and player reports: the panel keeps them itself (data/panel.db, tables tickets and tickets_comments), as no
// supported plugin stores them. A signed-in player writes one on My profile; staff answer it under Moderate. Accepting an
// appeal unbans through CS2-SimpleAdmin (Moderate does that through the server, so it's checked and logged like any unban).
// All of them are in memory too, read from panel.db when the panel starts; each change writes only its own rows.
public sealed class Tickets
{
    public const int MaxText = 1000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly PanelStore _store;
    private readonly object _lock = new();
    private List<Ticket> _tickets;

    // Steps only ever get added at the end (PanelDb.Ensure). Text columns may be NULL (read as ""): an old file's hand-edited null
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE tickets (
            id TEXT NOT NULL PRIMARY KEY,
            kind TEXT,
            server TEXT,
            servers TEXT,                  -- JSON list
            steam_id TEXT,
            name TEXT,
            target_steam_id TEXT,
            target_name TEXT,
            text TEXT,
            created INTEGER NOT NULL,      -- Unix milliseconds, UTC (the times below too)
            status TEXT,
            handled_by TEXT,
            handled_by_steam_id TEXT,
            handled_at INTEGER,
            outcome TEXT,
            outcome_minutes INTEGER,
            outcome_server TEXT,
            reason TEXT,
            target_was_on INTEGER,
            claimed_by TEXT,
            claimed_by_steam_id TEXT,
            claimed_at INTEGER
        );
        CREATE TABLE tickets_comments (
            id INTEGER PRIMARY KEY,        -- Their order
            ticket TEXT NOT NULL REFERENCES tickets (id) ON DELETE CASCADE,
            name TEXT,
            steam_id TEXT,
            at INTEGER NOT NULL,
            text TEXT,
            public INTEGER NOT NULL
        );
        CREATE INDEX tickets_comments_ticket ON tickets_comments (ticket);
        """,
        // 2: a report's evidence link
        "ALTER TABLE tickets ADD COLUMN evidence TEXT;"
    };

    private static readonly string[] Columns =
    {
        "id", "kind", "server", "servers", "steam_id", "name", "target_steam_id", "target_name", "text", "created", "status", "handled_by",
        "handled_by_steam_id", "handled_at", "outcome", "outcome_minutes", "outcome_server", "reason", "target_was_on", "claimed_by",
        "claimed_by_steam_id", "claimed_at", "evidence"
    };

    private static readonly string Upsert = $"INSERT INTO tickets ({string.Join(", ", Columns)}) VALUES ({string.Join(", ", Columns.Select(c => "@" + c))}) " +
        $"ON CONFLICT (id) DO UPDATE SET {string.Join(", ", Columns.Skip(1).Select(c => $"{c} = excluded.{c}"))}";

    public Tickets(PanelStore store, ILogger<Tickets> logger)
    {
        _store = store;
        store.Db.Ensure("tickets", Schema);
        // tickets.json from before panel.db (or an old backup restored): it replaces what's here
        store.Db.Import("tickets", "tickets.json", (c, t) =>
        {
            List<Ticket> old = JsonFile.Load<List<Ticket>>(Path.Combine(store.DataDirectory, "tickets.json"), Json, logger);
            PanelDb.Execute(c, t, "DELETE FROM tickets_comments");
            PanelDb.Execute(c, t, "DELETE FROM tickets");
            foreach (Ticket ticket in old)
                Write(c, t, ticket, withComments: true);
        });
        _tickets = Load(store.Db);
    }

    private static List<Ticket> Load(PanelDb db) => db.Read(c =>
    {
        List<Ticket> tickets = StoreRows.Query(c, "SELECT * FROM tickets ORDER BY created, rowid", row => new Ticket
        {
            Id = row.Text("id"), Kind = row.Text("kind"), Server = row.Text("server"), Servers = row.FromJson<List<string>>("servers"),
            SteamId = row.Text("steam_id"), Name = row.Text("name"), TargetSteamId = row.Text("target_steam_id"), TargetName = row.Text("target_name"),
            Text = row.Text("text"), Created = row.Time("created"), Status = row.Text("status"), HandledBy = row.Text("handled_by"),
            HandledBySteamId = row.Text("handled_by_steam_id"), HandledAt = row.TimeOrNull("handled_at"), Outcome = row.Text("outcome"),
            OutcomeMinutes = row.NumberOrNull("outcome_minutes") is long minutes ? (int)minutes : null, OutcomeServer = row.Text("outcome_server"),
            Reason = row.Text("reason"), TargetWasOn = row.NumberOrNull("target_was_on") is long on ? on != 0 : null, ClaimedBy = row.Text("claimed_by"),
            ClaimedBySteamId = row.Text("claimed_by_steam_id"), ClaimedAt = row.TimeOrNull("claimed_at"), Evidence = row.Text("evidence")
        });
        var byId = tickets.ToDictionary(t => t.Id);
        foreach (var (id, comment) in StoreRows.Query(c, "SELECT * FROM tickets_comments ORDER BY id", row =>
            (row.Text("ticket"), new Comment(row.Text("name"), row.Text("steam_id"), row.Time("at"), row.Text("text"), row.Flag("public")))))
            byId[id].Comments.Add(comment);
        return tickets;
    });

    // One ticket's row, and with its comments when it's new
    private static void Write(SqliteConnection c, SqliteTransaction t, Ticket x, bool withComments = false)
    {
        PanelDb.Execute(c, t, Upsert,
            ("@id", x.Id), ("@kind", x.Kind), ("@server", x.Server), ("@servers", StoreRows.ToJson(x.Servers)), ("@steam_id", x.SteamId),
            ("@name", x.Stored.Name), ("@target_steam_id", x.TargetSteamId), ("@target_name", x.Stored.TargetName), ("@text", x.Stored.Text), ("@created", StoreRows.Ms(x.Created)),
            ("@status", x.Status), ("@handled_by", x.Stored.HandledBy), ("@handled_by_steam_id", x.HandledBySteamId), ("@handled_at", StoreRows.Ms(x.HandledAt)),
            ("@outcome", x.Outcome), ("@outcome_minutes", x.OutcomeMinutes), ("@outcome_server", x.OutcomeServer), ("@reason", x.Reason),
            ("@target_was_on", x.TargetWasOn), ("@claimed_by", x.ClaimedBy), ("@claimed_by_steam_id", x.ClaimedBySteamId), ("@claimed_at", StoreRows.Ms(x.ClaimedAt)),
            ("@evidence", x.Evidence));
        if (withComments)
            foreach (Comment comment in x.Comments ?? new())
                Write(c, t, x.Id, comment);
    }

    private static void Write(SqliteConnection c, SqliteTransaction t, string ticket, Comment x) =>
        PanelDb.Execute(c, t, "INSERT INTO tickets_comments (ticket, name, steam_id, at, text, public) VALUES (@ticket, @name, @steam_id, @at, @text, @public)",
            ("@ticket", ticket), ("@name", x.Name), ("@steam_id", x.SteamId), ("@at", StoreRows.Ms(x.At)), ("@text", x.Text), ("@public", x.Public));

    public sealed class Ticket
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "";              // appeal or report
        public string Server { get; set; } = "";            // Reports: where it happened
        public List<string> Servers { get; set; } = new();  // Appeals: the servers whose bans it's about, whose staff answer it (empty: not known, all staff)
        public string SteamId { get; set; } = "";           // Who wrote it
        public string Name { get => Known(_name, SteamId.Length > 0); set => _name = value; }
        public string TargetSteamId { get; set; } = "";     // Appeals: the writer; reports: who's reported
        public string TargetName { get => Known(_targetName, TargetSteamId.Length > 0); set => _targetName = value; }
        public string Text { get => Known(_text, TargetSteamId.Length > 0, "Removed"); set => _text = value; }
        public DateTimeOffset Created { get; set; }
        public string Status { get; set; } = "OPEN";        // OPEN, ACCEPTED, REJECTED, CLOSED
        public string HandledBy { get => Known(_handledBy, HandledAt == null || HandledBySteamId.Length > 0); set => _handledBy = value; }
        public string HandledBySteamId { get; set; } = "";   // Their picture in the lists ("" on answers before it was kept)
        public DateTimeOffset? HandledAt { get; set; }
        public string Outcome { get; set; } = "";           // Reports: what staff did with the answer: CS2-SimpleAdmin's action label (Ban), "kick", "close" (no action), or "" (answered before this was kept)
        public int? OutcomeMinutes { get; set; }            // Its length, when it has one (0: permanent)
        public string OutcomeServer { get; set; } = "";     // A kick: where
        public List<Comment> Comments { get; set; } = new();   // Staff's comments; Public ones the writer sees on their profile
        public string Reason { get; set; } = "";            // Reports: cheating, griefing, abuse or other ("" before reasons existed)
        public bool? TargetWasOn { get; set; }              // Reports: whether they were on that server when it was sent (null: not known)
        public string ClaimedBy { get; set; } = "";         // Claimed by: who, so two staff don't answer the same one
        public string ClaimedBySteamId { get; set; } = "";
        public DateTimeOffset? ClaimedAt { get; set; }
        public string Evidence { get; set; } = "";          // Reports: a link the writer gave (a clip, demo or screenshot; EvidenceLink), "" for none

        // A saved one that names nobody where it did is about someone whose data was deleted since (PlayerData): said in the
        // reader's language. Stored: what the row holds
        private string _name = "", _targetName = "", _handledBy = "", _text = "";
        private string Known(string kept, bool someone, string gone = "Deleted player") => string.IsNullOrEmpty(kept) && !someone && Id.Length > 0 ? Lang.T(gone) : kept;
        internal (string Name, string TargetName, string HandledBy, string Text) Stored => (_name, _targetName, _handledBy, _text);

        // Who has it now: an open one claimed in the last 2 hours (an older claim lapses, as Claim treats it), else null
        public string? ClaimedNow => Status == "OPEN" && ClaimedBySteamId.Length > 0 && ClaimedAt > DateTimeOffset.UtcNow - ClaimFor ? ClaimedBy : null;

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
    // one that names none (sent before 2.7.0, or about a ban from a server not on this panel) is for all staff. One about the
    // reader themselves never shows (self: PanelUser.Self): whoever reported a moderator isn't named to them. Every list,
    // count, export and page asks this, so none can show more than another.
    public static bool Visible(Ticket ticket, Func<string, bool>? allow, string? self) =>
        ticket.TargetSteamId != self && (allow == null || (ticket.Kind == "appeal" ? ticket.Servers.Count == 0 || ticket.Servers.Any(allow) : allow(ticket.Server)));

    // The panel's servers that issued these active bans: each ban's origin (sa_servers' "ip:port", GameModeManager 2.7.0+)
    // matched with the server whose CS2-SimpleAdmin names itself that (its ServerKey)
    public static List<string> Issuers(IEnumerable<Dictionary<string, string?>> bans, IEnumerable<(string Server, string? Key)> servers)
    {
        var origins = bans.Where(b => GmmPanel.Pages.Format.InForce(b))
            .Select(b => b.GetValueOrDefault("origin")).OfType<string>().Where(o => o.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return servers.Where(s => s.Key is { Length: > 0 } key && origins.Contains(key)).Select(s => s.Server)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public sealed record Comment(string Name, string SteamId, DateTimeOffset At, string Text, bool Public);

    public const int MaxComment = 500;
    public const int MaxComments = 50, MaxReplies = 20;

    // A comment on an appeal or report, open or answered: 50 at most, 20 of them the writer's own replies, so they can't fill
    // it and leave staff without a word. Staff's comment with their answer is always kept: it's what the writer waits for
    public bool AddComment(string id, Comment comment, bool answer = false)
    {
        lock (_lock)
        {
            Ticket? ticket = _tickets.FirstOrDefault(t => t.Id == id);
            if (ticket == null || !answer && ticket.Comments.Count >= MaxComments)
                return false;
            if (!answer && comment.SteamId == ticket.SteamId && ticket.Comments.Count(c => c.SteamId == ticket.SteamId) >= MaxReplies)
                return false;
            Ticket changed = ticket.Clone();
            changed.Comments.Add(comment);
            Save((c, t) => Write(c, t, id, comment), changed);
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

    public const int MaxEvidence = 300;

    // A report's evidence link, as typed: "" for none, null when it isn't one. Only a whole http or https address with a host,
    // no spaces and no user name or password in it (they make a link read as another site's), up to MaxEvidence characters;
    // kept as .NET writes it out, escaped, so it's safe in a page's link and in Discord's button
    public static string? EvidenceLink(string? text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0)
            return "";
        if (text.Length > MaxEvidence || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
            return null;
        return uri.AbsoluteUri.Length <= MaxEvidence ? uri.AbsoluteUri : null;
    }

    // Where an evidence link goes, to show with it ("youtube.com")
    public static string EvidenceHost(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) ? (uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host) : "";

    // How long a claim holds: after that, anyone may claim it
    public static readonly TimeSpan ClaimFor = TimeSpan.FromHours(2);

    // Claim it (other staff see who has it), or let it go (only whoever claimed it, unless it's over 2 hours old)
    public bool Claim(string id, string name, string steamId, bool claim)
    {
        lock (_lock)
        {
            Ticket? ticket = _tickets.FirstOrDefault(t => t.Id == id);
            if (ticket == null || ticket.Status != "OPEN")
                return false;
            bool stale = ticket.ClaimedAt is { } at && at < DateTimeOffset.UtcNow - ClaimFor;
            if (ticket.ClaimedBySteamId.Length > 0 && ticket.ClaimedBySteamId != steamId && !stale)
                return false;
            Ticket changed = ticket.Clone();
            changed.ClaimedBy = claim ? name : "";
            changed.ClaimedBySteamId = claim ? steamId : "";
            changed.ClaimedAt = claim ? DateTimeOffset.UtcNow : null;
            Save((c, t) => Write(c, t, changed), changed);
            return true;
        }
    }

    // A player's other reports (newest first), for the report page
    public List<Ticket> ReportsAbout(string targetSteamId, string exceptId, Func<string, bool>? allow)
    {
        if (targetSteamId.Length == 0)
            return new();   // Players whose data was deleted: not all the same one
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
    public int Open(string kind, Func<string, bool>? allow, string? self)
    {
        lock (_lock)
            return _tickets.Count(t => t.Kind == kind && t.Status == "OPEN" && Visible(t, allow, self));
    }

    // One staff member answers at a time: the punishment goes out before the ticket is marked, so two answers sent at once
    // would both punish. Null while someone else's is on its way; dispose it when done
    public IDisposable? Answering(string id)
    {
        lock (_lock)
            return _answering.Add(id) ? new Hold(this, id) : null;
    }

    private readonly HashSet<string> _answering = new();   // Under _lock

    private sealed class Hold(Tickets tickets, string id) : IDisposable
    {
        public void Dispose()
        {
            lock (tickets._lock)
                tickets._answering.Remove(id);
        }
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
            Save((c, t) => Write(c, t, ticket, withComments: true), ticket);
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
            Ticket changed = ticket.Clone();
            changed.Status = status;
            changed.HandledBy = by;
            changed.HandledBySteamId = bySteamId;
            changed.HandledAt = DateTimeOffset.UtcNow;
            changed.Outcome = outcome;
            changed.OutcomeMinutes = minutes;
            changed.OutcomeServer = server;
            Save((c, t) => Write(c, t, changed), changed);
            return true;
        }
    }

    // Answering one report can close the player's other open ones with it (the same answer, noted as such). allow: the servers
    // whose reports the viewer may answer (null: all)
    public int CloseOthers(string targetSteamId, string exceptId, string by, string bySteamId, string note, Func<string, bool>? allow)
    {
        lock (_lock)
        {
            var others = _tickets.Where(t => t.Kind == "report" && t.TargetSteamId == targetSteamId && t.Id != exceptId && t.Status == "OPEN" && allow?.Invoke(t.Server) != false)
                .Select(t => t.Clone()).ToList();
            foreach (Ticket t in others)
            {
                t.Status = "CLOSED";
                t.HandledBy = by;
                t.HandledBySteamId = bySteamId;
                t.HandledAt = DateTimeOffset.UtcNow;
                t.Comments.Add(new Comment(by, bySteamId, DateTimeOffset.UtcNow, note, false));
            }
            if (others.Count > 0)
                Save((c, t) =>
                {
                    foreach (Ticket other in others)
                    {
                        Write(c, t, other);
                        Write(c, t, other.Id, other.Comments[^1]);
                    }
                }, others.ToArray());
            return others.Count;
        }
    }

    // The cleanup's call: saving applies the retention
    public void Prune()
    {
        lock (_lock)
            Save((c, t) => { });
    }

    // Writes one change, in one transaction with the retention: answered tickets older than Retention.TicketDays go (0 keeps
    // them). Only then is it kept here, the changed tickets (copies, or a new one) in place of theirs, so a failed write
    // changes nothing
    private void Save(Action<SqliteConnection, SqliteTransaction> write, params Ticket[] changed)
    {
        List<Ticket> kept = _tickets.Select(t => changed.FirstOrDefault(n => n.Id == t.Id) ?? t).ToList();
        kept.AddRange(changed.Where(n => !_tickets.Any(t => t.Id == n.Id)));
        int days = _store.Current.Retention.TicketDays;
        var expired = days > 0 ? kept.Where(t => t.Status != "OPEN" && (t.HandledAt ?? t.Created) < DateTimeOffset.UtcNow.AddDays(-days)).ToList() : new();
        _store.Db.Write((c, t) =>
        {
            write(c, t);
            foreach (Ticket old in expired)
            {
                PanelDb.Execute(c, t, "DELETE FROM tickets_comments WHERE ticket = @id", ("@id", old.Id));
                PanelDb.Execute(c, t, "DELETE FROM tickets WHERE id = @id", ("@id", old.Id));
            }
        });
        kept.RemoveAll(expired.Contains);
        _tickets = kept;
    }

    private static Ticket Copy(Ticket t) => t.Clone();
}
