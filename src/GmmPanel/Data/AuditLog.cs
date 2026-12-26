using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// The audit log, panel.db's audit table: one row per sign-in, refusal and command. Never holds tokens or secrets.
// Before panel.db it was audit.jsonl, one JSON line each: imported, then deleted.
public sealed record AuditEntry(DateTimeOffset At, string Who, string What, string? Server, bool Ok, string Detail);

// The audit page's search: entries since a time whose who, what (as written or as the page words it) or detail holds Text,
// on Server ("" any) with the result Ok (null any)
public sealed record AuditSearch(DateTimeOffset Since, string Text = "", string Server = "", bool? Ok = null);

public sealed class AuditLog
{
    private const string Columns = "at, who, what, server, ok, detail";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly PanelDb _db;
    private readonly ILogger<AuditLog> _logger;

    public AuditLog(PanelStore store, ILogger<AuditLog> logger)
    {
        _db = store.Db;
        _logger = logger;
        // Read by time (the page, newest first, and how far back), and by server (the page's filter)
        _db.Ensure("audit", """
            CREATE TABLE audit (id INTEGER PRIMARY KEY, at INTEGER NOT NULL, who TEXT NOT NULL, what TEXT NOT NULL, server TEXT, ok INTEGER NOT NULL, detail TEXT NOT NULL);
            CREATE INDEX audit_at ON audit (at);
            CREATE INDEX audit_server ON audit (server COLLATE NOCASE, at);
            """,
            // 2: the folded copy the search reads (Folded below); entries from before it are folded by DataCleanup
            "ALTER TABLE audit ADD COLUMN find TEXT NOT NULL DEFAULT '';");
        string file = Path.Combine(store.DataDirectory, "audit.jsonl");
        _db.Import("audit", "audit.jsonl", (c, t) => Import(c, t, file));
    }

    // What a search looks in: who, the action as written and as the page words it (AuditText, as it words it now: a new
    // wording for old entries needs a step that sets find back to ''), and the detail, folded
    internal static string Folded(string? who, string? what, string? detail) => PanelDb.Fold(who, what, AuditText.Text(what ?? ""), detail);

    internal int Refold(CancellationToken stop = default)
    {
        try
        {
            int done = _db.Refold("audit", "who, what, detail", row => Folded(row.GetString(1), row.GetString(2), row.GetString(3)), stop);
            if (done > 0)
                _logger.LogInformation("Audit log: {Count} older entries made searchable the new way", done);
            return done;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _logger.LogWarning("Audit log: older entries couldn't be made searchable yet ({Error}); tried again at the next start", error.Message);
            return 0;
        }
    }

    // Whether the last entry couldn't be saved (the disk is full, or the data folder can't be written to). Site settings →
    // Status says so until one is saved again
    public bool Failing { get { lock (_failure) return _failing; } }
    private readonly object _failure = new();
    private bool _failing;
    private long _failureLogged, _triedAgain;   // Environment.TickCount64
    private static readonly TimeSpan LogFailureEvery = TimeSpan.FromMinutes(10), TryAgainEvery = TimeSpan.FromMinutes(1);

    // The same, for a notice that goes once it's over: on a quiet panel nothing else is written to find that out, so while it
    // lasts a write is tried every minute, beside the page that asked
    public bool StillFailing()
    {
        lock (_failure)
        {
            if (!_failing || Environment.TickCount64 - _triedAgain < TryAgainEvery.TotalMilliseconds)
                return _failing;
            _triedAgain = Environment.TickCount64;
        }
        _ = Task.Run(TryAgain);
        return true;
    }

    internal void TryAgain()
    {
        try
        {
            _db.Write((c, t) => PanelDb.Execute(c, t, "UPDATE schema SET store = store"));
            Saved();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Saved()
    {
        lock (_failure)
        {
            if (_failing)
                _logger.LogInformation("Audit log: entries are saved again");
            _failing = false;
        }
    }

    // Never throws for a database that can't be written: the sign-in or the command it's about goes on (a command has been
    // carried out by then), and the entry is still in the server log
    public void Write(string who, string what, string? server, bool ok, string detail)
    {
        var entry = new AuditEntry(DateTimeOffset.UtcNow, who, what, server, ok, detail);
        // One line each in the server log: a line break typed into a name or detail can't forge another entry
        _logger.LogInformation("Audit: {Who} {What} on {Server}: {Ok} {Detail}", OneLine(who), OneLine(what), OneLine(server ?? "-"), ok ? "ok" : "refused", OneLine(detail));
        try
        {
            _db.Write((c, t) =>
            {
                using SqliteCommand insert = Insert(c, t);
                Add(insert, entry);
            });
            Saved();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            lock (_failure)
            {
                // Once, then every 10 minutes while it lasts
                if (!_failing || Environment.TickCount64 - _failureLogged >= LogFailureEvery.TotalMilliseconds)
                {
                    _failureLogged = Environment.TickCount64;
                    _logger.LogError("Audit log: entries can't be saved to the database, only to this log ({Error}). Check the disk's free space and the data folder's permissions", error.Message);
                }
                if (!_failing)
                    _triedAgain = Environment.TickCount64;
                _failing = true;
            }
        }
    }

    private static string OneLine(string text) => text.Replace("\r", " ").Replace("\n", " ");

    // Drops entries older than the cut (DataCleanup, from Retention.AuditDays), in chunks. Returns how many went.
    public int Prune(DateTimeOffset cut) => _db.DeleteInChunks("audit", "rowid", "at < @cut", ("@cut", cut.ToUnixTimeMilliseconds()));

    // Everything since a time, oldest first
    public List<AuditEntry> Since(DateTimeOffset since) => Find(new AuditSearch(since));

    public List<AuditEntry> Latest(int count) => _db.Read(c =>
    {
        using SqliteCommand command = PanelDb.Command(c, null, $"SELECT {Columns} FROM audit ORDER BY at DESC, id DESC LIMIT @count", ("@count", count));
        return Entries(command);
    });

    // The Features saves written as the whole list (before only the changes were written), oldest first: the audit page
    // says what each changed from the one before it (AuditText.Describe)
    public List<AuditEntry> WholeFeatureSaves() => _db.Read(c =>
    {
        using SqliteCommand command = PanelDb.Command(c, null, $"SELECT {Columns} FROM audit WHERE what LIKE 'features: %' ORDER BY at, id");
        return Entries(command);
    });

    // How many entries the search finds (the audit page's total)
    public int Count(AuditSearch search) => _db.Read(c =>
    {
        var (where, args) = Where(c, search);
        // A text search reads every entry's text, so it counts up to the cap; the rest, through the indexes, in full
        return search.Text.Trim().Length > 0 ? PanelDb.CountUpTo(c, $"FROM audit WHERE {where}", args)
            : (int)PanelDb.Scalar<long>(c, null, $"SELECT COUNT(*) FROM audit WHERE {where}", args);
    });

    // The entries the search finds, oldest or newest first, from skip on and at most take of them (-1: all). Entries written in
    // the same millisecond keep the order they were written in
    public List<AuditEntry> Find(AuditSearch search, bool newestFirst = false, int skip = 0, int take = -1) => _db.Read(c =>
    {
        var (where, args) = Where(c, search);
        string order = newestFirst ? "at DESC, id DESC" : "at, id";
        using SqliteCommand command = PanelDb.Command(c, null, $"SELECT {Columns} FROM audit WHERE {where} ORDER BY {order} LIMIT @take OFFSET @skip",
            [.. args, ("@take", take), ("@skip", Math.Max(0, skip))]);
        return Entries(command);
    });

    // A page of the search by time, newest or oldest first: the first, or on from an entry toward older or newer ones
    // (Keyset), so a deep page reads only its own entries
    public KeysetPage<AuditEntry> Page(AuditSearch search, bool newestFirst, int size, Keyset? older = null, Keyset? newer = null) => _db.Read(c =>
    {
        var (where, args) = Where(c, search);
        return KeysetPage<AuditEntry>.Read((from, towardOlder, take) =>
        {
            string past = from is { } key ? " AND " + key.Past(towardOlder) : "";
            using SqliteCommand command = PanelDb.Command(c, null, $"SELECT {Columns}, id FROM audit WHERE {where}{past} ORDER BY {Keyset.Order(towardOlder)} LIMIT @take",
                [.. args, .. from?.Args ?? [], ("@take", take)]);
            var rows = new List<(Keyset, AuditEntry)>();
            using SqliteDataReader row = command.ExecuteReader();
            while (row.Read())
                rows.Add((new Keyset(row.GetInt64(0), row.GetInt64(6)), Entry(row)));
            return rows;
        }, newestFirst, size, older, newer);
    });

    // The search as SQL. Its text is matched as the page always matched it (any case, any language, and the page's own
    // wording of the action) through the folded copy, by SQLite's own instr; an entry not folded yet, by LIKE. Server names
    // are letters, digits, - and _, so NOCASE is enough
    private static (string Where, (string, object?)[] Args) Where(SqliteConnection c, AuditSearch search)
    {
        var where = new List<string> { "at >= @since" };
        var args = new List<(string, object?)> { ("@since", search.Since.ToUnixTimeMilliseconds()) };
        if (search.Server.Length > 0)
        {
            where.Add("server = @server COLLATE NOCASE");
            args.Add(("@server", search.Server));
        }
        if (search.Ok is bool ok)
        {
            where.Add("ok = @ok");
            args.Add(("@ok", ok));
        }
        string text = search.Text.Trim();
        if (text.Length > 0)
        {
            where.Add("(instr(find, @folded) > 0 OR (find = '' AND (who LIKE @like ESCAPE '\\' OR what LIKE @like ESCAPE '\\' OR detail LIKE @like ESCAPE '\\')))");
            args.Add(("@folded", PanelDb.Fold(text)));
            args.Add(("@like", PanelDb.Like(text)));
        }
        return (string.Join(" AND ", where), args.ToArray());
    }

    private static List<AuditEntry> Entries(SqliteCommand command)
    {
        var entries = new List<AuditEntry>();
        using SqliteDataReader row = command.ExecuteReader();
        while (row.Read())
            entries.Add(Entry(row));
        return entries;
    }

    private static AuditEntry Entry(SqliteDataReader row) => new(DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(0)), row.GetString(1), row.GetString(2),
        row.IsDBNull(3) ? null : row.GetString(3), row.GetBoolean(4), row.GetString(5));

    // One command for many rows (an import), its values set for each
    private static SqliteCommand Insert(SqliteConnection c, SqliteTransaction t) =>
        PanelDb.Command(c, t, $"INSERT INTO audit ({Columns}, find) VALUES (@at, @who, @what, @server, @ok, @detail, @find)",
            ("@at", 0L), ("@who", ""), ("@what", ""), ("@server", null), ("@ok", false), ("@detail", ""), ("@find", ""));

    private static void Add(SqliteCommand insert, AuditEntry entry)
    {
        insert.Parameters["@at"].Value = entry.At.ToUnixTimeMilliseconds();
        insert.Parameters["@who"].Value = entry.Who ?? "";
        insert.Parameters["@what"].Value = entry.What ?? "";
        insert.Parameters["@server"].Value = (object?)entry.Server ?? DBNull.Value;
        insert.Parameters["@ok"].Value = entry.Ok;
        insert.Parameters["@detail"].Value = entry.Detail ?? "";
        insert.Parameters["@find"].Value = Folded(entry.Who, entry.What, entry.Detail);
        insert.ExecuteNonQuery();
    }

    // audit.jsonl, in its order, replaces the table's rows. A line that doesn't read is skipped, as it always was
    private static void Import(SqliteConnection c, SqliteTransaction t, string file)
    {
        PanelDb.Execute(c, t, "DELETE FROM audit");
        using SqliteCommand insert = Insert(c, t);
        foreach (string line in File.ReadLines(file))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            AuditEntry? entry;
            try { entry = JsonSerializer.Deserialize<AuditEntry>(line, Json); }
            catch (JsonException) { continue; }
            if (entry != null)
                Add(insert, entry);
        }
    }
}
