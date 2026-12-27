using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// Punishments staff gave from the panel for a rule (RuleBook), in data/panel.db (table offences): who, which rule (its words'
// key, so a rule that moves keeps its count), what and how long, by whom, where and when. The rule picker counts a player's
// earlier ones for the length of the next. Only what the panel sent: in-game commands aren't here (CS2-SimpleAdmin doesn't
// know the rules). They go with the player: once Retention has forgotten them (Prune), or when they ask to be (PlayerData).
public sealed class Offences
{
    private readonly PanelStore _store;

    // Steps only ever get added at the end (PanelDb.Ensure)
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE offences (
            steam_id TEXT NOT NULL,        -- The player punished
            rule_key TEXT NOT NULL,        -- RuleBook.Key of the rule's words
            rule_number INTEGER NOT NULL,  -- Its number then, for the record
            action TEXT NOT NULL,          -- ban, mute, gag, silence, warn, kick
            minutes INTEGER NOT NULL,      -- 0 permanent, -1 none
            by_steam_id TEXT,
            by_name TEXT,
            server TEXT,
            at INTEGER NOT NULL            -- Unix milliseconds, UTC
        );
        CREATE INDEX offences_player ON offences (steam_id, rule_key);
        """
    };

    public Offences(PanelStore store)
    {
        _store = store;
        store.Db.Ensure("offences", Schema);
    }

    public sealed record Offence(string SteamId, string RuleKey, int RuleNumber, string Action, int Minutes, string BySteamId, string ByName, string Server, DateTimeOffset At);

    // How many times the panel punished them for each rule, by the rule's key
    public Dictionary<string, int> Counts(string steamId) => _store.Db.Read(c => Query(c,
            "SELECT rule_key, COUNT(*) AS n FROM offences WHERE steam_id = @steam_id GROUP BY rule_key", row => (Key: row.Text("rule_key"), Count: (int)row.Number("n")),
            ("@steam_id", steamId)))
        .ToDictionary(r => r.Key, r => r.Count);

    public List<Offence> For(string steamId) => _store.Db.Read(c => Query(c,
        "SELECT * FROM offences WHERE steam_id = @steam_id ORDER BY at DESC, rowid DESC", row => new Offence(row.Text("steam_id"), row.Text("rule_key"),
            (int)row.Number("rule_number"), row.Text("action"), (int)row.Number("minutes"), row.Text("by_steam_id"), row.Text("by_name"), row.Text("server"), row.Time("at")),
        ("@steam_id", steamId)));

    // Whether it could be saved. The server has carried it out by now, so with a full disk the page says that and isn't an error:
    // staff would send it again
    public bool Add(string steamId, RuleBook.Rule rule, string action, int minutes, string bySteamId, string byName, string server)
    {
        try
        {
            _store.Db.Write((c, t) => PanelDb.Execute(c, t,
                "INSERT INTO offences (steam_id, rule_key, rule_number, action, minutes, by_steam_id, by_name, server, at) VALUES (@steam_id, @rule_key, @rule_number, @action, @minutes, @by_steam_id, @by_name, @server, @at)",
                ("@steam_id", steamId), ("@rule_key", rule.Key), ("@rule_number", rule.Number), ("@action", action), ("@minutes", minutes), ("@by_steam_id", bySteamId),
                ("@by_name", byName), ("@server", server), ("@at", StoreRows.Ms(DateTimeOffset.UtcNow))));
            return true;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // From before the players' retention, of players the panel no longer knows (DataCleanup). How many went
    public int Prune(DateTimeOffset cut) => _store.Db.DeleteInChunks("offences", "rowid", "at < @cut AND steam_id NOT IN (SELECT steamid FROM history_players)",
        ("@cut", cut.ToUnixTimeMilliseconds()));

    // StoreRows.Query with the player's SteamID as a parameter
    private static List<T> Query<T>(Microsoft.Data.Sqlite.SqliteConnection connection, string sql, Func<Microsoft.Data.Sqlite.SqliteDataReader, T> read, params (string Name, object? Value)[] parameters)
    {
        using var command = PanelDb.Command(connection, null, sql, parameters);
        using var row = command.ExecuteReader();
        var rows = new List<T>();
        while (row.Read())
            rows.Add(read(row));
        return rows;
    }

    // The rule a form names ("4"), when it's still there and has a preset
    public static RuleBook.Rule? Pick(PanelData data, string? number) =>
        int.TryParse(number, out int n) && RuleBook.Read(data.Rules).ElementAtOrDefault(n - 1) is { Steps.Count: > 0 } rule ? rule : null;
}
