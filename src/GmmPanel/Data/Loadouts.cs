using System.Globalization;
using System.Text.Json;

namespace GmmPanel.Data;

// The loadouts people save on Skins (data/panel.db, table loadouts, by SteamID): everything they had on for both teams, by
// name, to put on again in one click. Everyone sees them on their public profile, unless it's hidden. What they have on now
// isn't here: that's in the servers' WeaponPaints database. All of them are in memory too, read when the panel starts.
public sealed class Loadouts
{
    public const int Max = 10, MaxName = 30;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly PanelStore _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<Loadout>> _users;

    // Steps only ever get added at the end (PanelDb.Ensure)
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE loadouts (
            steam_id TEXT NOT NULL,
            id TEXT NOT NULL,
            position INTEGER NOT NULL,     -- Their order on Skins and the profile: a new one goes after the rest
            name TEXT,
            skins TEXT NOT NULL,           -- JSON: the Skin list
            PRIMARY KEY (steam_id, id)
        );
        """
    };

    // Title and Image only show it; Image is checked again (Skins.Picture) before a page uses it
    public sealed record Skin(int Weapon, string Team, int Paint, string Wear, string Seed, string NameTag, bool StatTrak, string Title, string Image,
        string? Stickers = null, string? Charm = null)
    {
        public bool Same(Skin other) => Weapon == other.Weapon && Team == other.Team && Paint == other.Paint && Seed == other.Seed
            && NameTag == other.NameTag && StatTrak == other.StatTrak && SkinExtra.Values(Stickers) == SkinExtra.Values(other.Stickers)
            && SkinExtra.Charm(Charm)?.Value == SkinExtra.Charm(other.Charm)?.Value && Math.Abs(Number(Wear) - Number(other.Wear)) < 0.0001;

        private static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : 0;
    }

    public sealed record Loadout(string Id, string Name, List<Skin> Skins)
    {
        public bool Same(List<Skin> other) => Skins.Count == other.Count && Skins.All(s => other.Any(s.Same));
    }

    public Loadouts(PanelStore store, ILogger<Loadouts> logger)
    {
        _store = store;
        store.Db.Ensure("loadouts", Schema);
        // loadouts.json from before panel.db (or an old backup restored): it replaces what's here
        store.Db.Import("loadouts", "loadouts.json", (c, t) =>
        {
            var old = JsonFile.Load<Dictionary<string, List<Loadout>>>(Path.Combine(store.DataDirectory, "loadouts.json"), Json, logger);
            PanelDb.Execute(c, t, "DELETE FROM loadouts");
            foreach (var (steamId, own) in old)
            {
                int position = 0;
                foreach (Loadout l in own ?? new())
                    PanelDb.Execute(c, t, "INSERT OR REPLACE INTO loadouts (steam_id, id, position, name, skins) VALUES (@steam_id, @id, @position, @name, @skins)",
                        ("@steam_id", steamId), ("@id", l.Id), ("@position", position++), ("@name", l.Name), ("@skins", StoreRows.ToJson(l.Skins)));
            }
        });
        _users = store.Db.Read(c => StoreRows.Query(c, "SELECT * FROM loadouts ORDER BY steam_id, position", row =>
                (SteamId: row.Text("steam_id"), Loadout: new Loadout(row.Text("id"), row.Text("name"), row.FromJson<List<Skin>>("skins")))))
            .GroupBy(l => l.SteamId).ToDictionary(g => g.Key, g => g.Select(l => l.Loadout).ToList());
    }

    // 1 to 30 characters, or null
    public static string? Name(string? name) => (name ?? "").Trim() is { Length: > 0 and <= MaxName } good && !good.Any(char.IsControl) ? good : null;

    public List<Loadout> Of(string steamId)
    {
        lock (_lock)
            return _users.TryGetValue(steamId, out List<Loadout>? own) ? own.ToList() : new();
    }

    public Loadout? Find(string steamId, string? id) => Of(steamId).FirstOrDefault(l => l.Id == id);

    // False when they have the most allowed
    public bool Add(string steamId, string name, List<Skin> skins) => Change(steamId, own =>
    {
        if (own.Count >= Max)
            return false;
        own.Add(new Loadout(Guid.NewGuid().ToString("N")[..8], name, skins));
        return true;
    });

    public bool Rename(string steamId, string? id, string name) => Replace(steamId, id, l => l with { Name = name });

    public bool Update(string steamId, string? id, List<Skin> skins) => Replace(steamId, id, l => l with { Skins = skins });

    public bool Delete(string steamId, string? id) => Change(steamId, own => own.RemoveAll(l => l.Id == id) > 0);

    private bool Replace(string steamId, string? id, Func<Loadout, Loadout> change) => Change(steamId, own =>
    {
        int at = own.FindIndex(l => l.Id == id);
        if (at >= 0)
            own[at] = change(own[at]);
        return at >= 0;
    });

    // One person's list changed (on a copy) and saved, if it was changed, then kept: only the loadouts added, changed or gone
    // are written. Someone with none has no rows
    private bool Change(string steamId, Func<List<Loadout>, bool> change)
    {
        lock (_lock)
        {
            List<Loadout> before = Of(steamId), own = before.ToList();
            if (!change(own))
                return false;
            _store.Db.Write((c, t) =>
            {
                foreach (Loadout gone in before.Where(b => !own.Any(l => l.Id == b.Id)))
                    PanelDb.Execute(c, t, "DELETE FROM loadouts WHERE steam_id = @steam_id AND id = @id", ("@steam_id", steamId), ("@id", gone.Id));
                foreach (Loadout l in own.Where(l => !before.Any(b => ReferenceEquals(b, l))))
                    if (before.Any(b => b.Id == l.Id))
                        PanelDb.Execute(c, t, "UPDATE loadouts SET name = @name, skins = @skins WHERE steam_id = @steam_id AND id = @id",
                            ("@steam_id", steamId), ("@id", l.Id), ("@name", l.Name), ("@skins", StoreRows.ToJson(l.Skins)));
                    else
                        PanelDb.Execute(c, t, "INSERT INTO loadouts (steam_id, id, position, name, skins) VALUES (@steam_id, @id, " +
                            "(SELECT COALESCE(MAX(position), -1) + 1 FROM loadouts WHERE steam_id = @steam_id), @name, @skins)",
                            ("@steam_id", steamId), ("@id", l.Id), ("@name", l.Name), ("@skins", StoreRows.ToJson(l.Skins)));
            });
            if (own.Count == 0)
                _users.Remove(steamId);
            else
                _users[steamId] = own;
            return true;
        }
    }
}
