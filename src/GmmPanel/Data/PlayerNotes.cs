using System.Security.Cryptography;
using System.Text.Json;

namespace GmmPanel.Data;

// Staff's private notes on a player ("warned about mic spam"), in data/panel.db (table notes) by SteamID. Only staff who can
// open the player page see them, and only notes from servers where they read player history; the player never does. The
// writer, or a panel admin, can delete one. All of them are in memory too, read from panel.db when the panel starts.
public sealed class PlayerNotes
{
    public const int MaxText = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly PanelStore _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<Note>> _notes;

    // Steps only ever get added at the end (PanelDb.Ensure). Text columns may be NULL (read as ""): an old file's hand-edited null
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE notes (
            steam_id TEXT NOT NULL,        -- The player it's about
            id TEXT NOT NULL,
            at INTEGER NOT NULL,           -- Unix milliseconds, UTC
            by_steam_id TEXT,
            by_name TEXT,
            text TEXT,
            server TEXT,
            PRIMARY KEY (steam_id, id)
        );
        """
    };

    public PlayerNotes(PanelStore store, ILogger<PlayerNotes> logger)
    {
        _store = store;
        store.Db.Ensure("notes", Schema);
        // notes.json from before panel.db (or an old backup restored): it replaces what's here
        store.Db.Import("notes", "notes.json", (c, t) =>
        {
            var old = JsonFile.Load<Dictionary<string, List<Note>>>(Path.Combine(store.DataDirectory, "notes.json"), Json, logger);
            PanelDb.Execute(c, t, "DELETE FROM notes");
            foreach (var (steamId, notes) in old)
                foreach (Note note in notes ?? new())
                    PanelDb.Execute(c, t, "INSERT OR REPLACE INTO notes (steam_id, id, at, by_steam_id, by_name, text, server) VALUES (@steam_id, @id, @at, @by_steam_id, @by_name, @text, @server)",
                        ("@steam_id", steamId), ("@id", note.Id), ("@at", StoreRows.Ms(note.At)), ("@by_steam_id", note.BySteamId), ("@by_name", note.ByName),
                        ("@text", note.Text), ("@server", note.Server));
        });
        _notes = store.Db.Read(c => StoreRows.Query(c, "SELECT * FROM notes ORDER BY at, rowid", row => (SteamId: row.Text("steam_id"),
                Note: new Note(row.Text("id"), row.Time("at"), row.Text("by_steam_id"), row.Text("by_name"), row.Text("text"), row.Text("server")))))
            .GroupBy(n => n.SteamId).ToDictionary(g => g.Key, g => g.Select(n => n.Note).ToList());
    }

    // Server: the one picked when it was written, whose staff read it ("" before 2.7.0: every server's staff)
    public sealed record Note(string Id, DateTimeOffset At, string BySteamId, string ByName, string Text, string Server = "");

    public List<Note> For(string steamId)
    {
        lock (_lock)
            return _notes.TryGetValue(steamId, out var list) ? list.OrderByDescending(n => n.At).ToList() : new();
    }

    public int Count(string steamId)
    {
        lock (_lock)
            return _notes.TryGetValue(steamId, out var list) ? list.Count : 0;
    }

    public void Add(string steamId, string bySteamId, string byName, string text, string server = "")
    {
        lock (_lock)
        {
            var note = new Note(Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(), DateTimeOffset.UtcNow, bySteamId, byName, text, server);
            _store.Db.Write((c, t) => PanelDb.Execute(c, t,
                "INSERT INTO notes (steam_id, id, at, by_steam_id, by_name, text, server) VALUES (@steam_id, @id, @at, @by_steam_id, @by_name, @text, @server)",
                ("@steam_id", steamId), ("@id", note.Id), ("@at", StoreRows.Ms(note.At)), ("@by_steam_id", bySteamId), ("@by_name", byName), ("@text", text), ("@server", server)));
            if (!_notes.TryGetValue(steamId, out var list))
                _notes[steamId] = list = new();
            list.Add(note);
        }
    }

    // Null when deleted; else why not
    public string? Delete(string steamId, string id, string bySteamId, bool panelAdmin)
    {
        lock (_lock)
        {
            if (!_notes.TryGetValue(steamId, out var list) || list.FirstOrDefault(n => n.Id == id) is not { } note)
                return "That note isn't there any more.";
            if (note.BySteamId != bySteamId && !panelAdmin)
                return "Only whoever wrote it, or a panel admin, can delete a note.";
            _store.Db.Write((c, t) => PanelDb.Execute(c, t, "DELETE FROM notes WHERE steam_id = @steam_id AND id = @id", ("@steam_id", steamId), ("@id", id)));
            list.Remove(note);
            if (list.Count == 0)
                _notes.Remove(steamId);
            return null;
        }
    }
}
