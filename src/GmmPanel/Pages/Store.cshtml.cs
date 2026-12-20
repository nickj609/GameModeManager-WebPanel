using System.Globalization;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// The player's own cs2-store: credits, what's for sale and what they have. Looking works from anywhere; buying, equipping and
// selling need them on the server (Agents/Stores.cs).
public partial class StoreModel : PanelPage
{
    public const string Own = "mine";

    private readonly Stores _stores;
    private readonly AgentRegistry _registry;

    public StoreModel(Stores stores, AgentRegistry registry)
    {
        _stores = stores;
        _registry = registry;
    }

    // Owned: "" no, "yes" bought, "free" by an admin flag
    public sealed record Item(string Id, string Name, string Category, string Type, int Price, string Team, long Lasts, bool VipOnly, string Value, string Owned, bool On, int? Sell, DateTimeOffset? Until);

    public List<string> Servers { get; private set; } = new();
    public string Server { get; private set; } = "";
    public List<Item> Items { get; private set; } = new();
    public string? Category { get; private set; }     // null: everything
    public long Credits { get; private set; }
    public bool Here { get; private set; }
    public string? Address { get; private set; }      // The store's server, for the Join button when they aren't on it
    public bool? Vip { get; private set; }            // null: the server can't tell while they're away
    public bool Staff { get; private set; }           // On that server. They rank above VIP: nothing there offers it to them
    public bool Loaded { get; private set; }
    // How they earn credits, when the server says (the page can't sell them): cs2-store's payment every Every seconds while
    // playing, per kill, what VIPs get (only when that's more and they aren't one), and GameModeManager's per mission ("50–500")
    public sealed record Earning(int Every, long Active, long Kill, long? Vip, string? Missions);
    public Earning? Earn { get; private set; }
    public string? Sent { get; private set; }
    public string? Problem { get; private set; }

    // Where to get VIP, for what only VIPs can buy
    public bool VipPage => VipModel.Offered(HttpContext.RequestServices.GetRequiredService<Data.PanelStore>().Current);

    public List<string> Categories => Items.Select(i => i.Category).Where(c => c.Length > 0).Distinct().ToList();
    public List<Item> Shown => Items.Where(i => Category == null || (Category == Own ? i.Owned.Length > 0 : i.Category == Category)).ToList();

    public string Link(string? category) => "/store?" + string.Join('&', new[]
    {
        Servers.Count > 1 ? $"server={Uri.EscapeDataString(Server)}" : null, category != null ? $"show={Uri.EscapeDataString(category)}" : null
    }.Where(p => p != null));

    public static string TypeName(string type) => type switch
    {
        "trail" => "Trail", "grenadetrail" => "Grenade trail", "tracer" => "Bullet tracer", "smoke" => "Smoke color", "coloredskin" => "Player color", "equipment" => "Accessory",
        "wings" => "Wings", "chatcolor" => "Chat color", "namecolor" => "Name color", "scoretag" => "Scoreboard tag", "chattag" => "Chat tag", _ => ""
    };

    // A tag as the game draws it, in its colours: "{Red}[{Gold}Queen{Red}] " is a red "[", a gold "Queen" and a red "] ".
    // Nothing is added: cs2-store hands the tag to cs2-tags as written, which puts it straight before the name, so its brackets
    // and space are the ones the item has. A null colour is the game's white, drawn in the page's text colour; a word in
    // braces that isn't a colour stays in the text, as in the game
    public static List<(string Text, string? Colour)> Segments(string value)
    {
        var parts = new List<(string, string?)>();
        string? colour = null;
        int at = 0;
        foreach (Match code in ColourCode().Matches(value))
        {
            if (Named(code.Groups[1].Value) is not { } named)
                continue;
            if (code.Index > at)
                parts.Add((value[at..code.Index], colour));
            colour = named == "#ffffff" ? null : named;
            at = code.Index + code.Length;
        }
        if (at < value.Length)
            parts.Add((value[at..], colour));
        return parts;
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex ColourCode();

    // What an accessory or a "wings" item (any model that follows the player) is, by a word in its name or category ("Top hat",
    // "Pets", "Wings hostage"), for its picture: cs2-store sends only its model's file. The first that fits counts, so a chicken in
    // "Pets" is a chicken and cs2-store's "Wings hostage" a hostage. The name counts before the category, and a category never
    // makes wings: servers name the category for "wings" items after the type, whatever the model. "" is any other model
    public static string Accessory(Item item) => Kind(AccessoryWords, Words(item.Name))
        ?? Kind(AccessoryWords.Where(kind => kind.Kind != "wings"), Words(item.Category)) ?? "";

    // What a particle trail or tracer with no colour of its own looks like, by its name or category: "energy" (cs2-store's energy
    // circle, a bundle of white strands) or "fire" (a molotov's flames). "" is any other particle
    public static string Effect(Item item) => Kind(EffectWords, Words(item.Name)) ?? Kind(EffectWords, Words(item.Category)) ?? "";

    private static readonly (string Kind, string[] Words)[] EffectWords =
    {
        ("fire", ["fire", "fiery", "flame", "flames", "molotov", "inferno", "burning", "lava"]),
        ("energy", ["energy", "electric", "lightning", "plasma"])
    };

    private static string[] Words(string text) => NotLetters().Split(text.ToLowerInvariant());

    private static string? Kind(IEnumerable<(string Kind, string[] Words)> kinds, string[] words) =>
        kinds.FirstOrDefault(kind => kind.Words.Any(words.Contains)).Kind;

    private static readonly (string Kind, string[] Words)[] AccessoryWords =
    {
        ("chicken", ["chicken", "chickens", "hen", "rooster"]),
        ("hat", ["hat", "hats", "tophat", "cap", "caps", "beanie", "fedora", "sombrero"]),
        ("crown", ["crown", "crowns", "tiara"]),
        ("halo", ["halo", "halos"]),
        ("horns", ["horn", "horns", "devil"]),
        ("hostage", ["hostage", "hostages"]),
        ("wings", ["wing", "wings"]),
        ("mask", ["mask", "masks"]),
        ("glasses", ["glasses", "sunglasses", "shades", "goggles"]),
        ("backpack", ["backpack", "backpacks", "bag", "jetpack"]),
        ("pet", ["pet", "pets", "dog", "dogs", "cat", "cats", "puppy", "kitten", "bird", "birds", "parrot"])
    };

    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex NotLetters();

    // "255 0 0" or CounterStrikeSharp's "{Red}" as an SVG fill, or null (a random one, a tag's text)
    public static string? Colour(Item item)
    {
        if (item.Type is "scoretag" or "chattag")
            return null;
        if (Rgb().Match(item.Value) is { Success: true } rgb && rgb.Groups.Values.Skip(1).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture)).ToArray() is var parts && parts.All(p => p <= 255))
            return $"rgb({parts[0]},{parts[1]},{parts[2]})";
        return Named(item.Value);
    }

    private static string? Named(string name)
    {
        return name.Trim('{', '}', ' ').ToLowerInvariant() switch
        {
            "white" or "default" => "#ffffff", "darkred" => "#ff0000", "green" => "#40ff40", "lightyellow" or "yellow" => "#ede47a", "lightblue" or "bluegrey" => "#5e98d9", "olive" => "#bfff90",
            "lime" => "#a2ff47", "red" => "#ff4040", "lightpurple" or "purple" => "#8847ff", "grey" or "gray" => "#c5cad0", "gold" or "orange" => "#e4ae39", "silver" => "#b0c3d9",
            "blue" or "darkblue" => "#4b69ff", "magenta" => "#d32ce6", "lightred" => "#eb4b4b", _ => null
        };
    }

    // "30 days", for an item that runs out
    public static string Lasts(long seconds) => seconds >= 86400 ? Data.Lang.F("{0} days", seconds / 86400) : seconds >= 3600 ? Data.Lang.F("{0} hours", seconds / 3600) : Data.Lang.F("{0} minutes", Math.Max(1, seconds / 60));

    public async Task<IActionResult> OnGetAsync(string? server, string? show)
    {
        if (!FeatureOn("store"))
            return NotFound();
        Sent = TempData["Sent"] as string;
        Problem = TempData["Problem"] as string;
        Servers = _stores.Servers(Admin);
        if (Servers.Count == 0)
            return Page();
        Server = Servers.FirstOrDefault(s => s.Equals(server, StringComparison.OrdinalIgnoreCase)) ?? Servers[0];
        CommandResult result = await _stores.ReadAsync(Admin, Server);
        if (!result.Ok || result.Data is not { Rows.Count: > 0 } data)
        {
            Problem ??= result.Message;
            return Page();
        }
        Loaded = true;
        Dictionary<string, string?> me = data.Rows[0];
        Credits = Number(me, "credits") ?? 0;
        Here = me.GetValueOrDefault("here") == "yes";
        Address = _registry.Find(Server) is { Online: true } view ? view.ConnectAddress : null;
        Staff = (await AccessAsync(Server)).IsStaff;
        Vip = me.GetValueOrDefault("vip") switch { "yes" => true, "no" => false, _ => null };
        string? missions = me.GetValueOrDefault("earn.missions") is { } paid && System.Text.RegularExpressions.Regex.IsMatch(paid, @"^\d{1,7}(-\d{1,7})?$") ? paid.Replace('-', '–') : null;
        if (Number(me, "earn.every") is > 0 and <= 86400 and var every)
            Earn = new Earning((int)every, Number(me, "earn.active") ?? 0, Number(me, "earn.kill") ?? 0, Number(me, "earn.vip"), missions);
        else if (missions != null)
            Earn = new Earning(0, 0, 0, null, missions);
        Items = data.Rows.Skip(1).Where(r => !string.IsNullOrEmpty(r.GetValueOrDefault("id"))).Select(r =>
        {
            string Text(string key) => r.GetValueOrDefault(key) ?? "";
            return new Item(Text("id"), Text("name"), Text("category"), Text("type"), (int)(Number(r, "price") ?? 0), Text("team"), Number(r, "lasts") ?? 0, Text("viponly") == "yes", Text("value"),
                Text("owned"), Text("on") == "yes", (int?)Number(r, "sell"), Number(r, "until") is { } until ? DateTimeOffset.FromUnixTimeSeconds(until) : null);
        }).ToList();
        Category = show == Own || Categories.Contains(show ?? "") ? show : null;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? server, string? act, string? item, string? show)
    {
        if (!FeatureOn("store"))
            return NotFound();
        Servers = _stores.Servers(Admin);
        Server = Servers.FirstOrDefault(s => s.Equals(server, StringComparison.OrdinalIgnoreCase)) ?? "";
        if (Server.Length == 0)
            TempData["Problem"] = "The store isn't available on this server right now.";
        else if (act is "buy" or "equip" or "unequip" or "sell" && item is { Length: > 0 and <= 256 })
        {
            CommandResult result = await _stores.DoAsync(Admin, Server, act, item);
            TempData[result.Ok ? "Sent" : "Problem"] = result.Message;
        }
        return Redirect(Link(string.IsNullOrEmpty(show) ? null : show));
    }

    private static long? Number(Dictionary<string, string?> row, string key) => long.TryParse(row.GetValueOrDefault(key), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value) ? value : null;

    [GeneratedRegex(@"^\s*(\d{1,3})\s+(\d{1,3})\s+(\d{1,3})(?:\s+\d{1,3})?\s*$")] private static partial Regex Rgb();
}
