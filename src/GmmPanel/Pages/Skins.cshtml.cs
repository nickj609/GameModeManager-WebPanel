using System.Globalization;
using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// Skins: anyone signed in picks their own WeaponPaints skins, knife, gloves, stickers and extras. Off until the owner turns it on (Site
// settings, Features), and only while a connected server's GameModeManager offers it. A pick
// is for every server, so there's no server to choose. /skins is one team's weapons by kind (?group=), ?group=loadout
// the Loadouts tab (what's on now, or the saved one in ?set=), ?weapon= one weapon's finishes.
[EnableRateLimiting("public")]
public class SkinsModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly Skins _skins;
    private readonly Loadouts _loadouts;
    private readonly UserPrefs _prefs;
    private readonly AgentRegistry _registry;

    public SkinsModel(PanelStore store, Skins skins, Loadouts loadouts, UserPrefs prefs, AgentRegistry registry)
    {
        _store = store;
        _skins = skins;
        _loadouts = loadouts;
        _prefs = prefs;
        _registry = registry;
    }

    // What the player has on a weapon, for one team
    public sealed record Look(bool On, int Paint, string Finish, string Image, string Wear, string Seed, string NameTag, bool StatTrak, string Stickers, string Charm);
    public sealed record Weapon(string Kind, int Id, string Name, string Image, Look T, Look Ct)
    {
        public bool Extra => Kind is "agent" or "music" or "pin";       // Picked like a skin, but with no wear, pattern or name tag
        public bool Attaches => Kind == "weapon" && Id != 31;           // Takes stickers and a charm: every gun, not the Zeus
        public string Title => Extra ? Lang.T(Name) : Name;
    }
    public sealed record Finish(int Paint, string Name, string Image, string Team);

    public bool Offered { get; private set; }
    public bool OneServer => _store.Current.Servers.Count == 1;   // "Connect to the server" rather than "a server"

    // The one server's address, for the Connect button when they aren't on it (with several, the button opens the server list)
    public string? Address => OneServer && _registry.Find(_store.Current.Servers[0].Name) is { Online: true } view ? view.ConnectAddress : null;
    public const string Loadout = "loadout";
    public sealed record Category(string Id, string Title, List<Weapon> Weapons);

    public List<Category> Categories { get; } = new();
    public Category? Shown { get; private set; }
    public bool OnLoadouts { get; private set; }
    public Loadouts.Loadout? Open { get; private set; }                              // The saved one being looked at; null is what's on now
    public string Side { get; private set; } = "t";   // The team whose weapons are listed
    public Look SideLook(Weapon weapon) => LookOf(weapon, Side);
    public static Look LookOf(Weapon weapon, string team) => team == "ct" ? weapon.Ct : weapon.T;
    private List<Weapon> _weapons = new();
    public List<Weapon> Worn(string team) => _weapons.Where(w => LookOf(w, team).On).ToList();

    // The open loadout's skins for a team, in the same order as Worn. One the servers no longer have isn't listed
    public List<Weapon> Kept(string team) => _weapons.SelectMany(w => Open!.Skins.Where(s => s.Weapon == w.Id && s.Team == team).Select(s =>
    {
        Look look = LookOf(s);
        return w with { T = look, Ct = look };
    })).ToList();

    // A saved loadout's skins for a team from what was saved alone, for the public profile: no server has to be connected
    public static List<Weapon> SavedOf(Loadouts.Loadout loadout, string team) => loadout.Skins.Where(s => s.Team == team).Select(s =>
    {
        Look look = LookOf(s);
        return new Weapon(s.Weapon switch { -1 => "agent", -2 => "music", -3 => "pin", _ => "weapon" }, s.Weapon, s.Title.Split(" | ")[0], look.Image, look, look);
    }).ToList();

    private static Look LookOf(Loadouts.Skin s) => new(true, s.Paint, s.Title[(s.Title.IndexOf(" | ", StringComparison.Ordinal) is >= 0 and var at ? at + 3 : 0)..],
        Skins.Picture(s.Image), s.Wear, s.Seed, s.NameTag, s.StatTrak, s.Stickers ?? "[]", s.Charm ?? "");

    public bool OnProfile => FeatureOn("profiles") && _prefs.Shows(Admin.SteamId, "loadouts");   // Others can see the saved ones

    public List<Loadouts.Loadout> Saved { get; private set; } = new();
    public List<Loadouts.Skin> Now { get; private set; } = new();                    // Everything on now, as a loadout would keep it
    public bool NowSaved => Now.Count == 0 || Saved.Any(l => l.Same(Now));           // Nothing is lost when another loadout goes on
    public Weapon? Picked { get; private set; }
    public List<Finish> Finishes { get; private set; } = new();
    public string? Problem { get; private set; }
    public string? Sent { get; private set; }
    public bool SentPartly { get; private set; }   // Saved, but not on every server: its toast stays until read

    // What the form starts with: the look both teams share, else the team it was opened from, else the one that has a look
    public Look Current => Team switch { "t" => Picked!.T, "ct" => Picked!.Ct, _ => Picked!.T };
    public string Team => Picked!.Kind == "agent" ? Side : Picked.T == Picked.Ct || (!Picked.T.On && !Picked.Ct.On) ? "both" : SideLook(Picked).On ? Side : Picked.T.On ? "t" : "ct";

    public async Task<IActionResult> OnGetAsync(int? weapon, string? team, string? group, string? set)
    {
        if (!FeatureOn("skins"))
            return NotFound();
        Side = team == "ct" ? "ct" : "t";
        Sent = TempData["Sent"] as string;
        SentPartly = TempData["Partial"] as bool? == true;
        await LoadAsync(weapon, group);
        Open = OnLoadouts ? Saved.FirstOrDefault(l => l.Id == set) : null;
        return weapon != null && Picked == null && Problem == null && Offered ? NotFound() : Page();
    }

    // Longer than anything the form sends (five stickers with their places are the longest). What's a little too long, like a name
    // tag of 30, the server says so itself
    private const int MaxField = 1000;

    public async Task<IActionResult> OnPostAsync(int weapon, string? team, string? paint, string? wear, string? seed, string? nametag, string? stattrak, string? remove, string? side, string? stickers, string? charm)
    {
        if (!FeatureOn("skins"))
            return NotFound();
        if (new[] { team, paint, wear, seed, nametag, stickers, charm }.Any(field => field?.Length > MaxField))
            return BadRequest();
        Side = (team is "t" or "ct" ? team : side) == "ct" ? "ct" : "t";
        var (result, missed) = await _skins.SaveAsync(Admin, new()
        {
            ["weapon"] = weapon.ToString(CultureInfo.InvariantCulture),
            ["team"] = team ?? "",
            ["paint"] = paint ?? "",
            ["wear"] = SkinFloats.Clamp(weapon, int.TryParse(paint, out int paintId) ? paintId : 0, string.IsNullOrWhiteSpace(wear) ? "0.01" : wear.Trim()),   // Inside what the finish can have
            ["seed"] = string.IsNullOrWhiteSpace(seed) ? "0" : seed.Trim(),
            ["nametag"] = (nametag ?? "").Trim(),
            ["stattrak"] = stattrak == "true" ? "true" : "false",
            ["remove"] = remove == "true" ? "true" : "false",
            ["attachments"] = Request.Form.ContainsKey("stickers") ? "true" : "false",
            ["stickers"] = stickers ?? "",
            ["charm"] = charm ?? ""
        });
        if (result.Ok)
        {
            if (missed.Count > 0) TempData["Partial"] = true;
            TempData["Sent"] = missed.Count == 0 ? T("Saved. In game, type !wp if it doesn't show.") : F("Saved, but not on {0}.", string.Join(", ", missed));
            return Redirect($"/skins?weapon={weapon}&team={Side}");
        }
        Problem = result.Message;
        await LoadAsync(weapon, null);
        return Page();
    }

    // The pop-up's stickers or charms, a page at a time
    public async Task<IActionResult> OnGetExtrasAsync(string? kind, string? search, [FromQuery(Name = "from")] int? from)
    {
        if (!FeatureOn("skins"))
            return NotFound();
        CommandResult found = await _skins.ExtrasAsync(Admin, kind == "charm" ? "charms" : "stickers", (search ?? "").Trim() is { Length: <= 60 } text ? text : "", Math.Max(1, from ?? 1));
        return found.Ok && found.Data != null ? Partial("_SkinExtras", found.Data) : StatusCode(503);
    }

    // The Loadouts tab's buttons
    public async Task<IActionResult> OnPostLoadoutAsync(string? act, string? id, string? name, string? keep, string? team)
    {
        if (!FeatureOn("skins"))
            return NotFound();
        Side = team == "ct" ? "ct" : "t";
        await LoadAsync(null, Loadout, AgentConnection.AnswerWait);   // What they have on goes into what's saved: worth the whole wait
        if (!Offered || Problem != null)
            return Page();
        string me = Admin.SteamId;
        Loadouts.Loadout? saved = _loadouts.Find(me, id);
        Open = saved;
        if (act is "apply" or "rename" or "update" or "delete" && saved == null)
            return Fail(T("That loadout is gone."));
        switch (act)
        {
            case "save" or "rename" when Loadouts.Name(name) is not { } good:
                return Fail(N(Loadouts.MaxName, "Give it a name of 1 to {0} character.", "Give it a name of 1 to {0} characters."));
            case "save":
                if (Now.Count == 0)
                    return Fail(T("Nothing picked yet."));
                return _loadouts.Add(me, Loadouts.Name(name)!, Now) ? Done(T("Loadout saved.")) : Fail(F("You can keep up to {0} loadouts.", Loadouts.Max));
            case "rename":
                _loadouts.Rename(me, id, Loadouts.Name(name)!);
                return Done(T("Loadout saved."), id);
            case "update":
                if (Now.Count == 0)
                    return Fail(T("Nothing picked yet."));
                _loadouts.Update(me, id, Now);
                return Done(T("Loadout saved."), id);
            case "delete":
                _loadouts.Delete(me, id);
                return Done(T("Loadout deleted."));
            case "apply":
                if (keep == "true" && !NowSaved && !_loadouts.Add(me, FreeName(T("Previous loadout")), Now))
                    return Fail(F("You can keep up to {0} loadouts.", Loadouts.Max));
                return await SendAsync(saved!.Skins.Select(Entry).ToList(), "both");
            case "reset":
                return await SendAsync(new(), Side);
            case "copy":
                // Only what both teams can have. What the other team has on and this one doesn't comes off first, as taking a
                // knife or gloves off puts the player's own back
                string other = Side == "t" ? "ct" : "t";
                var shared = _weapons.Where(w => w.Kind != "agent" && Buys("t", w) && Buys("ct", w)).ToList();
                var skins = shared.Where(w => !SideLook(w).On && LookOf(w, other).On).Select(w =>
                {
                    var off = Entry(Keep(w, other));
                    off["remove"] = "true";
                    return off;
                }).Concat(shared.Where(w => SideLook(w).On).Select(w => Entry(Keep(w, Side) with { Team = other }))).ToList();
                return skins.Count == 0 ? Done(null) : await SendAsync(skins, "");
            default:
                return BadRequest();
        }

        async Task<IActionResult> SendAsync(List<Dictionary<string, string>> skins, string replace)
        {
            var (result, missed) = await _skins.SaveAllAsync(Admin, skins, replace);
            if (!result.Ok)
                return Fail(T(result.Message));
            return Done(missed.Count > 0 ? F("Saved, but not on {0}.", string.Join(", ", missed))
                : int.TryParse(result.Output, out int skipped) && skipped > 0 ? F("Saved without {0}, as the servers no longer have them.", skipped)
                : T("Saved. In game, type !wp if it doesn't show."));
        }

        IActionResult Done(string? sent, string? set = null)
        {
            TempData["Sent"] = sent;
            return Redirect($"/skins?team={Side}&group={Loadout}{(set != null ? $"&set={set}" : null)}");
        }

        IActionResult Fail(string problem)
        {
            Problem = problem;
            return Page();
        }

        string FreeName(string start) => Enumerable.Range(1, Loadouts.Max + 1).Select(n => n == 1 ? start : $"{start} {n}").First(n => Saved.All(l => l.Name != n));
    }

    private static Loadouts.Skin Keep(Weapon weapon, string team)
    {
        Look look = LookOf(weapon, team);
        return new(weapon.Id, team, look.Paint, look.Wear, look.Seed, look.NameTag, look.StatTrak, $"{weapon.Name} | {look.Finish}", look.Image, look.Stickers, look.Charm);
    }

    private static Dictionary<string, string> Entry(Loadouts.Skin skin) => new()
    {
        ["weapon"] = skin.Weapon.ToString(CultureInfo.InvariantCulture),
        ["team"] = skin.Team,
        ["paint"] = skin.Paint.ToString(CultureInfo.InvariantCulture),
        ["wear"] = skin.Wear,
        ["seed"] = skin.Seed,
        ["nametag"] = skin.NameTag,
        ["stattrak"] = skin.StatTrak ? "true" : "false",
        ["attachments"] = "true",
        ["stickers"] = SkinExtra.Values(skin.Stickers),
        ["charm"] = SkinExtra.Charm(skin.Charm)?.Value ?? ""
    };

    // A saved loadout's three pictures: knife, gloves, then guns, one of each
    public static List<string> Faces(List<Loadouts.Skin> skins) => skins.Where(s => Skins.Picture(s.Image).Length > 0)
        .DistinctBy(s => s.Weapon).OrderBy(s => s.Weapon switch { >= 5027 or 4725 => 1, >= 500 => 0, < 0 => 4, 7 or 16 or 60 or 9 => 2, _ => 3 }).Select(s => s.Image).Take(3).ToList();

    private async Task LoadAsync(int? weapon, string? group, TimeSpan? wait = null)
    {
        Offered = _skins.Offered(Admin);
        if (!Offered)
            return;
        Task limit = Task.Delay(wait ?? Waiting.Page);   // For all of it, asked at once
        var finishes = weapon is int asked ? _skins.ItemsAsync(Admin, asked) : null;
        CommandResult loadout = await _skins.LoadoutAsync(Admin).Within(limit) ?? Waiting.Late;
        if (!loadout.Ok || loadout.Data == null)
        {
            Problem ??= loadout.Message;
            return;
        }
        var weapons = loadout.Data.Rows.Select(Read).ToList();
        if (weapon == null)
        {
            _weapons = weapons.OrderBy(w => Array.IndexOf(Groups, Group(w))).ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
            Saved = _loadouts.Of(Admin.SteamId);
            Now = new[] { "t", "ct" }.SelectMany(team => Worn(team).Select(w => Keep(w, team))).ToList();
            var offered = weapons.Where(w => Offers(Side, w)).OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string title in Groups)
                if (offered.Where(w => Group(w) == title).ToList() is { Count: > 0 } found)
                    Categories.Add(new(title.ToLowerInvariant().Replace(' ', '-'), title, found));
            OnLoadouts = group == Loadout;
            Shown = Categories.FirstOrDefault(c => c.Id == group) ?? Categories.FirstOrDefault();
            return;
        }
        Picked = weapons.FirstOrDefault(w => w.Id == weapon);
        if (Picked == null || finishes == null)
            return;
        CommandResult items = await finishes.Within(limit) ?? Waiting.Late;
        if (!items.Ok || items.Data == null)
            Problem ??= items.Message;
        else
            Finishes = items.Data.Rows
                .Select(r => new Finish(Number(r, "paint"), r.GetValueOrDefault("name") ?? "", Skins.Picture(r.GetValueOrDefault("image")), r.GetValueOrDefault("team") ?? ""))
                .Where(f => f.Team.Length == 0 || f.Team == Side)
                .OrderBy(f => f.Paint != 0).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Weapon Read(Dictionary<string, string?> row)
    {
        Look Side(string team) => new(row.GetValueOrDefault(team + "_on") == "true", Number(row, team + "_paint"), row.GetValueOrDefault(team + "_finish") ?? "",
            Skins.Picture(row.GetValueOrDefault(team + "_image")), row.GetValueOrDefault(team + "_wear") ?? "0.01", row.GetValueOrDefault(team + "_seed") ?? "0",
            row.GetValueOrDefault(team + "_nametag") ?? "", row.GetValueOrDefault(team + "_stattrak") == "true",
            row.GetValueOrDefault(team + "_stickers") ?? "[]", row.GetValueOrDefault(team + "_charm") ?? "");
        return new Weapon(row.GetValueOrDefault("kind") ?? "", Number(row, "weapon"), row.GetValueOrDefault("name") ?? "", Skins.Picture(row.GetValueOrDefault("image")), Side("t"), Side("ct"));
    }

    private static int Number(Dictionary<string, string?> row, string key) => int.TryParse(row.GetValueOrDefault(key), out int number) ? number : 0;

    // The game's names for wear; panel.js has the same steps
    public static readonly string[] Grades = { "Factory New", "Minimal Wear", "Field-Tested", "Well-Worn", "Battle-Scarred" };

    public static string Grade(Look look) => double.TryParse(look.Wear, NumberStyles.Float, CultureInfo.InvariantCulture, out double wear)
        ? Grades[new[] { 0.07, 0.15, 0.38, 0.45 }.Count(step => wear >= step)] : "";

    // Weapons only one team can buy are listed for that team alone, unless the other has picked a skin for a found one
    private static bool Offers(string side, Weapon weapon) => LookOf(weapon, side).On || Buys(side, weapon);

    private static bool Buys(string side, Weapon weapon) => weapon.Kind != "weapon" || weapon.Id switch
    {
        4 or 7 or 11 or 13 or 17 or 29 or 30 or 39 => side == "t",
        3 or 8 or 10 or 16 or 27 or 32 or 34 or 38 or 60 or 61 => side == "ct",
        _ => true
    };

    public string GroupOf(Weapon weapon) => Group(weapon).ToLowerInvariant().Replace(' ', '-');

    private static readonly string[] Groups = { "Rifles", "Snipers", "SMGs", "Shotguns", "Machine guns", "Pistols", "Knives", "Gloves", "Extras" };

    // By item definition
    private static string Group(Weapon weapon) => weapon.Kind switch
    {
        "knife" => "Knives",
        "gloves" => "Gloves",
        "agent" or "music" or "pin" => "Extras",
        _ => weapon.Id switch
        {
            1 or 2 or 3 or 4 or 30 or 31 or 32 or 36 or 61 or 63 or 64 => "Pistols",
            17 or 19 or 23 or 24 or 26 or 33 or 34 => "SMGs",
            9 or 11 or 38 or 40 => "Snipers",
            25 or 27 or 29 or 35 => "Shotguns",
            14 or 28 => "Machine guns",
            _ => "Rifles"
        }
    };
}
