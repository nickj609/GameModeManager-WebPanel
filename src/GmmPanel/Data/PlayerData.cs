using System.Text.Json;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// gmmpanel player forget: everything panel.db keeps about one player, taken out in one transaction. What's only theirs is
// deleted. What's about someone else too stays without them: a report they wrote is still about the player it names, one about
// them still tells its writer how it was answered, and what they did as staff still says what was done.
// The stores keep their records in memory while the panel runs and would write a player back, so this runs only while it
// doesn't (PanelStore.Hold). A new table that says who someone is belongs here: PlayerForgetTests fails until it is.
public static class PlayerData
{
    // One kind of record, and how many of them there are: deleted, or kept without the player
    public sealed record Found(string What, int Count, bool Kept = false);

    private const string Gone = "deleted player";   // In the audit log, which is in English

    // The stores whose tables hold players
    private static readonly Type[] Stores =
    {
        typeof(Tickets), typeof(PlayerNotes), typeof(Offences), typeof(UserPrefs), typeof(Loadouts), typeof(Sessions), typeof(Jobs), typeof(AuditLog), typeof(Notices),
        typeof(History), typeof(Seasons)
    };

    // Why they can't be forgotten yet, or null. Each store is started once, as the panel does when it starts, so its tables
    // are this version's and what an older panel kept in files is in them
    public static string? Problem(PanelStore store, string steamId)
    {
        if (store.Current.Admins.Any(a => a.SteamId == steamId))
            return $"{steamId} is a panel admin. Remove them first: gmmpanel admin remove {steamId}";
        if (new Backup(store).Pending)
            return "A backup restore is waiting. Start the panel once, so it goes in, then try again.";
        var services = new ServiceCollection();
        services.AddLogging().AddSingleton(store).AddSingleton<AgentRegistry>().AddSingleton<PublicData>().AddSingleton<Vips>().AddSingleton<Ranks>().AddSingleton<Agents.Stores>();
        foreach (Type type in Stores)
            services.AddSingleton(type);
        using ServiceProvider provider = services.BuildServiceProvider();
        foreach (Type type in Stores)
            provider.GetRequiredService(type);
        int tasks = provider.GetRequiredService<Jobs>().List().Count(j => j.BySteamId == steamId);
        return tasks > 0 ? $"{steamId} made {(tasks == 1 ? "a scheduled task" : $"{tasks} scheduled tasks")}, which runs with their rights. Delete it on the Tasks page first." : null;
    }

    // What there is of them, by kind. delete false: only counted, nothing changes
    public static List<Found> Forget(PanelStore store, string steamId, bool delete)
    {
        using SqliteConnection connection = store.Db.Open();
        PanelDb.Execute(connection, null, "PRAGMA secure_delete = ON");   // What's deleted is overwritten in the file too
        var found = new List<Found>();
        using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            int Run(string sql) => PanelDb.Execute(connection, transaction, sql, ("@id", steamId), ("@now", StoreRows.Ms(DateTimeOffset.UtcNow)));
            void Add(string what, int count, bool kept = false)
            {
                if (count > 0)
                    found.Add(new Found(what, count, kept));
            }

            HashSet<string> names = Names(connection, transaction, steamId);
            Add("player record", Run("DELETE FROM history_players WHERE steamid = @id"));
            Add("days and maps played", Run("DELETE FROM history_days WHERE steamid = @id") + Run("DELETE FROM history_player_maps WHERE steamid = @id"));
            Add("chat lines", Run("DELETE FROM history_chat WHERE steamid = @id"));
            Add("hall of fame places", Run("DELETE FROM seasons_winners WHERE steamid = @id"));
            Run("DELETE FROM seasons_start WHERE steamid = @id");
            Add("notices", Run("DELETE FROM notices_items WHERE steam_id = @id"));
            Run("DELETE FROM notices WHERE steam_id = @id");
            Add("profile settings", Run("DELETE FROM users WHERE steam_id = @id"));
            Add("loadouts", Run("DELETE FROM loadouts WHERE steam_id = @id"));
            Add("sign-ins", Run("DELETE FROM sessions WHERE steam_id = @id"));
            Add("staff notes on them", Run("DELETE FROM notes WHERE steam_id = @id"));
            Add("rule offences", Run("DELETE FROM offences WHERE steam_id = @id"));

            const string Appeals = "SELECT id FROM tickets WHERE kind = 'appeal' AND steam_id = @id", Reports = "SELECT id FROM tickets WHERE target_steam_id = @id";
            Run($"DELETE FROM tickets_comments WHERE ticket IN ({Appeals})");
            Add("appeals", Run($"DELETE FROM tickets WHERE id IN ({Appeals})"));
            // Reports about them: what was said about them goes. An open one can't be answered any more, so it's closed
            Run($"DELETE FROM tickets_comments WHERE ticket IN ({Reports})");
            Run("UPDATE tickets SET status = 'CLOSED', outcome = 'close', handled_by = 'GmmPanel', handled_by_steam_id = '', handled_at = @now WHERE target_steam_id = @id AND status = 'OPEN'");
            Add("reports about them", Run("UPDATE tickets SET target_steam_id = '', target_name = '', text = '', evidence = '' WHERE target_steam_id = @id"), kept: true);
            // Reports they wrote. Staff closing several at once noted whose report it was on the others (Ticket page)
            Run("UPDATE tickets_comments SET text = 'Closed with another report.' WHERE text IN (SELECT 'Closed with the report from ' || " +
                "CASE WHEN name = '' THEN steam_id ELSE name END || ' (' || id || ').' FROM tickets WHERE steam_id = @id)");
            Add("reports they wrote", Run("UPDATE tickets SET steam_id = '', name = '', evidence = '' WHERE steam_id = @id"), kept: true);
            Add("comments on reports and appeals", Run("UPDATE tickets_comments SET steam_id = '', name = '' WHERE steam_id = @id"), kept: true);

            // As staff
            Add("reports and appeals they answered", Run("UPDATE tickets SET handled_by = '', handled_by_steam_id = '' WHERE handled_by_steam_id = @id"), kept: true);
            Run("UPDATE tickets SET claimed_by = '', claimed_by_steam_id = '', claimed_at = NULL WHERE claimed_by_steam_id = @id");
            Add("staff notes they wrote", Run("UPDATE notes SET by_steam_id = '', by_name = '' WHERE by_steam_id = @id"), kept: true);
            Add("punishments they gave", Run("UPDATE offences SET by_steam_id = '', by_name = '' WHERE by_steam_id = @id"), kept: true);
            Add("audit log entries", Audit(connection, transaction, steamId, names), kept: true);
            if (delete)
                transaction.Commit();
        }
        if (delete)
            PanelDb.Execute(connection, null, "PRAGMA wal_checkpoint(TRUNCATE)");   // Nor left in panel.db-wal
        return found;
    }

    // Every name the panel knows them by
    private static HashSet<string> Names(SqliteConnection c, SqliteTransaction t, string steamId)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using SqliteCommand command = PanelDb.Command(c, t, "SELECT name FROM history_players WHERE steamid = @id UNION SELECT value FROM history_players, json_each(CASE WHEN json_valid(names) THEN names ELSE '[]' END) WHERE steamid = @id " +
            "UNION SELECT name FROM tickets WHERE steam_id = @id UNION SELECT target_name FROM tickets WHERE target_steam_id = @id UNION SELECT name FROM history_chat WHERE steamid = @id", ("@id", steamId));
        using SqliteDataReader row = command.ExecuteReader();
        while (row.Read())
            if (!row.IsDBNull(0) && row.GetString(0).Length > 0)
                names.Add(row.GetString(0));
        return names;
    }

    // The audit log keeps what was done, for as long as Retention says, without who they were: "Name (SteamID)" wherever an
    // entry has it, a command's steamid and name, a server's answer that names them, and the address they signed in from
    private static int Audit(SqliteConnection c, SqliteTransaction t, string steamId, HashSet<string> names)
    {
        var entries = new List<(long Id, string Who, string What, string Detail)>();
        using (SqliteCommand command = PanelDb.Command(c, t, "SELECT id, who, what, detail FROM audit WHERE instr(who, @id) > 0 OR instr(what, @id) > 0 OR instr(detail, @id) > 0", ("@id", steamId)))
        using (SqliteDataReader row = command.ExecuteReader())
            while (row.Read())
                entries.Add((row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3)));
        foreach (var (id, who, what, detail) in entries)
        {
            string by = who.Contains(steamId) ? "Deleted player" : who, did = what;
            if (what.Contains(steamId))
            {
                did = Regex.Replace(did, $@"^((?:panel admin (?:add|remove)|report sent about)) .* \({steamId}\)$", $"$1 {Gone}");
                did = Regex.Replace(did, $@"^((?:appeal|report) \S+ \S+) \(.*{steamId}\)$", $"$1 ({Gone})");
                // A command's name=, up to its next argument. One they're known by may have " x=" in it, so those go first
                const string Next = "(?= [a-z_]+=|$)";
                foreach (string name in names.OrderByDescending(n => n.Length))
                    did = Regex.Replace(did, $" name={Regex.Escape(name)}{Next}", "", RegexOptions.IgnoreCase);
                did = Regex.Replace(did, $" name=.*?{Next}", "").Replace(steamId, Gone);
            }
            string told = detail.Contains(steamId) || (did != what && names.Any(n => detail.Contains(n, StringComparison.OrdinalIgnoreCase))) ? "" : detail;
            if (by != who && what == "sign in")
                told = Regex.Replace(told, ", from .*$", "");   // StaffSignIn's and Program.cs's "staff, from 192.0.2.1"
            PanelDb.Execute(c, t, "UPDATE audit SET who = @who, what = @what, detail = @detail, find = @find WHERE id = @id",
                ("@who", by), ("@what", did), ("@detail", told), ("@find", AuditLog.Folded(by, did, told)), ("@id", id));
        }
        return entries.Count;
    }
}
