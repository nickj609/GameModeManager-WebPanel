using System.Globalization;
using System.Text.Json;

namespace GmmPanel.Data;

// The loadouts people save on Skins (data/loadouts.json, by SteamID): everything they had on for both teams, by name, to put
// on again in one click. Everyone sees them on their public profile, unless it's hidden. What they have on now isn't here: that's in the servers' WeaponPaints database.
public sealed class Loadouts
{
    public const int Max = 10, MaxName = 30;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<Loadout>> _users;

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

    public Loadouts(PanelStore store)
    {
        _path = Path.Combine(store.DataDirectory, "loadouts.json");
        try
        {
            _users = File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, List<Loadout>>>(File.ReadAllText(_path), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            _users = new();
        }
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

    // One person's list changed and saved, if it was changed; someone with none is dropped from the file
    private bool Change(string steamId, Func<List<Loadout>, bool> change)
    {
        lock (_lock)
        {
            List<Loadout> own = Of(steamId);
            if (!change(own))
                return false;
            if (own.Count == 0)
                _users.Remove(steamId);
            else
                _users[steamId] = own;
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_users, Json));
            File.Move(_path + ".tmp", _path, overwrite: true);
            return true;
        }
    }
}
