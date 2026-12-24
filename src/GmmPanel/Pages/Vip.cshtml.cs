using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// What VIP gives and where to get it, for everyone: the owner's tiers from Site settings, a card each, and links to their
// own payment page, whichever provider. The panel takes no payments and hears of none: the buyer gives their SteamID
// when they pay, or to staff, who add them on Moderate's VIPs. Nothing written: no page.
[EnableRateLimiting("public")]
public class VipModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly Vips _vips;

    public VipModel(PanelStore store, Vips vips)
    {
        _store = store;
        _vips = vips;
    }

    public sealed record Perk(string Icon, string Name, string About);
    public sealed record Tier(string? Icon, string Name, string Price, string About, List<Perk> Perks, Uri? Link);

    public List<string> Intro { get; private set; } = new();
    public List<Tier> Tiers { get; private set; } = new();
    public string Terms { get; private set; } = "";   // The owner's line under the tiers: refunds and terms
    public List<(Vips.Vip Vip, List<string> Servers)> Mine { get; private set; } = new();
    public Auth.Access? Staff { get; private set; }   // Their highest role, when it ranks above VIP: nothing to buy
    public bool HasVip { get; private set; }          // From VIPCore, or only by @css/vip, which says no tier
    private int Now { get; set; } = -1;               // The highest of the tiers they have (the owner lists them lowest first)

    public bool IsMine(Tier tier) => Mine.Any(m => m.Vip.Group.Equals(tier.Name, StringComparison.OrdinalIgnoreCase));

    // What a tier's button says to them, or null for no button: theirs only while it runs out
    public string? ActFor(Tier tier)
    {
        if (tier.Link == null)
            return null;
        if (IsMine(tier))
            return Mine.Any(m => m.Vip.Ends != null && m.Vip.Group.Equals(tier.Name, StringComparison.OrdinalIgnoreCase)) ? "Renew" : null;
        if (Staff != null)
            return null;
        if (!HasVip)
            return "Get VIP";
        return Now < 0 ? "Change plan" : Tiers.IndexOf(tier) > Now ? "Upgrade" : "Downgrade";   // Their group may not be on the page
    }

    // Whether there's a page to link to
    public static bool Offered(PanelData data) => Features.On(data, "vip") && (data.VipPerks.Length > 0 || LinkOf(data.VipLink) != null);

    // An https address, or null
    public static Uri? LinkOf(string? url) =>
        url is { Length: > 0 and <= 300 } && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0 ? uri : null;

    // A line that's only an address is its tier's own payment link
    public static bool IsLinkLine(string line) => !line.Contains(' ') && line.Contains("://") && !line.Contains('(');

    // "## Gold | $10 a month | For regulars" starts a tier, its lines are the perks ("Reserved slot | Join when it's full");
    // lines before the first tier introduce them all.
    // A tier without its own link gets the page's. No tiers: one card with everything.
    public static (List<string> Intro, List<Tier> Tiers) Parse(string text, Uri? link)
    {
        var intro = new List<string>();
        var tiers = new List<Tier>();
        foreach (RulesModel.Section section in RulesModel.Parse(text))
        {
            if (section.Title == null)
            {
                intro.AddRange(section.Rules.Where(line => !IsLinkLine(line)));
                continue;
            }
            string[] title = section.Title.Split('|', 3, StringSplitOptions.TrimEntries);
            var (icon, name) = IconOf(title[0]);
            tiers.Add(new Tier(icon, name, title.ElementAtOrDefault(1) ?? "", title.ElementAtOrDefault(2) ?? "",
                section.Rules.Where(line => !IsLinkLine(line)).Select(PerkOf).ToList(),
                section.Rules.Where(IsLinkLine).Select(LinkOf).FirstOrDefault(uri => uri != null) ?? link));
        }
        if (tiers.Count == 0)
            return (new(), new() { new Tier(null, "VIP", "", "", intro.Select(PerkOf).ToList(), link) });
        return (intro, tiers);
    }

    // Icons the owner can pick by starting a line with "[heart]"; otherwise a perk gets one from its words, and a tier
    // its rank's chevrons
    public static readonly string[] Icons = { "ban", "chat", "check", "clock", "crosshair", "fast", "flag", "gavel", "globe", "heart", "image", "list", "lock", "mute", "players", "play", "random", "refresh", "server", "shield", "star", "store", "timer", "trophy", "warning" };
    private static readonly (string Icon, string[] Words)[] Guesses =
    {
        ("heart", new[] { "health", "heal", "hp", "medi" }), ("shield", new[] { "armor", "armour", "helmet", "immun", "protect" }),
        ("chat", new[] { "chat", "tag", "colour", "color", "discord", "voice" }), ("lock", new[] { "slot", "reserved", "access" }),
        ("fast", new[] { "speed", "fast", "jump", "bhop", "gravity" }), ("store", new[] { "money", "cash", "credit", "shop", "store" }),
        ("image", new[] { "model", "skin", "knife", "glove", "trail", "effect" }), ("refresh", new[] { "respawn" }),
        ("crosshair", new[] { "weapon", "gun", "ammo", "damage", "grenade", "smoke", "flash", "molotov", "zeus", "awp", "defuse" }),
        ("list", new[] { "vote", "nominat", "map" }), ("star", new[] { "everything", "all " })
    };

    private static Perk PerkOf(string line)
    {
        string[] parts = line.Split('|', 2, StringSplitOptions.TrimEntries);
        var (icon, name) = IconOf(parts[0]);
        string[] words = name.ToLowerInvariant().Split(new[] { ' ', '-', '/', '*', '_', ',', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
        icon ??= Guesses.FirstOrDefault(g => g.Words.Any(start => words.Any(word => word.StartsWith(start.Trim(), StringComparison.Ordinal)))).Icon;
        return new Perk(icon ?? "check", name, parts.Length > 1 ? parts[1] : "");
    }

    // "[heart] Extra health": the icon and the rest. A Markdown link "[heart](https://...)" is left alone
    public static (string? Icon, string Text) IconOf(string text)
    {
        int end = text.StartsWith('[') ? text.IndexOf(']') : -1;
        if (end < 0 || text.ElementAtOrDefault(end + 1) == '(')
            return (null, text);
        string icon = text[1..end].Trim().ToLowerInvariant();
        return Icons.Contains(icon) ? (icon, text[(end + 1)..].Trim()) : (null, text);
    }

    public bool Commands { get; private set; }        // The second tab

    public async Task<IActionResult> OnGetAsync(string? show)
    {
        Commands = show == "commands";
        PanelData data = _store.Current;
        if (!Offered(data))
            return NotFound();
        (Intro, Tiers) = Parse(data.VipPerks, LinkOf(data.VipLink));
        Terms = data.VipTerms;
        if (Viewer != null)
        {
            Mine = await _vips.OfAsync(Viewer);
            Now = Tiers.FindLastIndex(IsMine);
            Auth.Access best = await BellModel.HighestAsync(this, _store);
            HasVip = Mine.Count > 0 || best.IsVip;
            Staff = best.IsStaff ? best : Viewer.IsPanelAdmin ? new Auth.Access(true, true, new HashSet<string>(), new List<string>()) : null;
        }
        return Page();
    }
}
