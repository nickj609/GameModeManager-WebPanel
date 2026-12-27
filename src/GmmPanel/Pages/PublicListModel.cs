using GmmPanel.Agents;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// A public list (anyone, signed in or not): Stats' boards and Bans (CS2-SimpleAdmin's bans and mutes). Fewer columns than
// Moderate (no admin names), read through PublicData's cache.
[EnableRateLimiting("public")]
public abstract class PublicListModel : PanelPage
{
    private readonly PublicData _data;

    protected PublicListModel(PublicData data)
    {
        _data = data;
    }

    // The lists this page can show: (id in the address, source, list, label)
    public abstract (string Id, string Source, string List, string Label)[] Lists { get; }
    public abstract string Path { get; }

    // Its Site settings page (for its name, heading and line), its usual heading, and the line under it for the list shown
    public abstract string PageId { get; }
    public abstract string Heading { get; }
    public abstract string Note { get; }

    // The line a list shows when it has no rows (_PublicTable; Stats' boards each say why)
    public virtual string Empty => "Nothing here.";

    // The tab a list is under; lists under one tab are picked beside the search
    public virtual string Tab((string Id, string Source, string List, string Label) list) => list.Label;

    // Another answer than the page: a list that moved to its own page, or a page that's switched off
    protected virtual IActionResult? Instead() => null;

    // Shown in place of the search and table when no connected server offers any of the lists (null: the table says it)
    public virtual string? NoneOffered => null;

    // A link after the line under the heading (Bans: where to appeal), and the SteamID whose rows get an Appeal button
    public virtual (string Text, string Href)? NoteLink => null;
    public virtual string? AppealFor => null;

    // What else the page shows (not when searching or paging)
    protected virtual Task LoadPageAsync(Task limit) => Task.CompletedTask;

    [BindProperty(SupportsGet = true)]
    public string? Show { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Search { get; set; }

    // A server picked beside the search (Stats: the K4 boards of the servers sharing its database), kept in the page's links
    [BindProperty(SupportsGet = true, Name = "srv")]
    public string? Srv { get; set; }

    // That picker's choices for the list shown, as (value, label, picked), the default first; none: no picker
    public virtual List<(string Value, string Label, bool On)> Picks => new();

    // A partial that replaces the search and table for the list shown (Stats' hall of fame), or null
    public virtual string? OwnView => null;

    // The asked list when it's offered, else the first that is
    public (string Id, string Source, string List, string Label) Current =>
        Lists.FirstOrDefault(l => l.Id == Show && Offered(l)) is { Id: not null } found ? found
        : Lists.FirstOrDefault(Offered) is { Id: not null } first ? first : Lists[0];

    // A plugin's list when a connected server has it; the panel's own ("panel") always
    public virtual bool Offered((string Id, string Source, string List, string Label) list) => list.Source == PanelSource ? PanelListsOn : _data.Offers(list.Source, list.List);
    protected virtual bool PanelListsOn => true;
    public const string PanelSource = "panel";

    // A list the panel keeps itself (Stats: play time from player history), one page of it
    protected virtual DataPage? PanelList(string list, string search, int page) => null;

    // A list with its own reader (Stats: K4-System's ranks), or null to read it as the rest
    protected virtual Task<CommandResult?> OwnListAsync(string search, int page, Task limit) => Task.FromResult<CommandResult?>(null);

    // Bans and mutes (the rest are the boards)
    public bool ShowsBans => Current.Source == "simpleadmin";

    public CommandResult? Result { get; private set; }

    // The signed-in player's own row on the board shown, pinned above it (null: not signed in, not on it, or not a ranking)
    public Dictionary<string, string?>? Mine { get; private set; }
    protected virtual Task<Dictionary<string, string?>?> MineAsync(string steamId, Task limit) => Task.FromResult<Dictionary<string, string?>?>(null);

    // The row of a board searched by the player's SteamID (each row keeps its place on the whole board)
    protected static Dictionary<string, string?>? RowOf(DataPage? page, string steamId) =>
        page?.Rows.FirstOrDefault(r => r.GetValueOrDefault("steamid") == steamId);

    // A list's address, with a page past the first and a search only when there is one
    public string ListUrl(string? show = null, int? page = null, string? search = null)
    {
        int number = page ?? PageNumber;
        string words = search ?? Search ?? "";
        return $"{Path}?show={Uri.EscapeDataString(show ?? Current.Id)}{(number > 1 ? $"&p={number}" : "")}{(words.Length > 0 ? $"&q={Uri.EscapeDataString(words)}" : "")}{Keep}";
    }

    // The server picked, for a link or a page of the list ("" when none)
    public string Keep => Srv is { Length: > 0 } srv && srv.Length <= 40 ? $"&srv={Uri.EscapeDataString(srv)}" : "";

    public async Task<IActionResult> OnGetAsync()
    {
        if (Instead() is { } other)
            return other;
        Task limit = Task.Delay(Waiting.Page);   // For all the page asks of the servers
        await LoadAsync(limit);
        await LoadPageAsync(limit);
        return Page();
    }

    public async Task<IActionResult> OnGetListAsync()
    {
        if (Instead() is { } other)
            return other;
        await LoadAsync(Task.Delay(Waiting.Page));
        // The address follows the search and the page, so Back from a player, a reload and a shared link open the same list
        Response.Headers["HX-Replace-Url"] = ListUrl();
        return Partial("_PublicTable", this);
    }

    public bool StaffLink { get; private set; }

    private async Task LoadAsync(Task limit)
    {
        // Asked for while the list loads: it waits by itself, for less (Access)
        var rights = Viewer != null ? AccessAsync(Selection.Get(HttpContext, Viewer, HttpContext.RequestServices.GetRequiredService<GmmPanel.Data.PanelStore>())) : null;
        string search = (Search ?? "").Trim();
        if (search.Length > 64 || search.Any(c => c is '"' or ';' or '\\' || char.IsControl(c)))
            search = "";
        int number = Math.Clamp(PageNumber, 1, 10000);
        Result = await ReadAsync(search, number, limit);
        // Past the end (an old link, a list that got shorter since): the last page, not a line saying there's nobody
        if (Result is { Ok: true, Data: { Rows.Count: 0, Total: > 0 } data } && (data.Total + data.PageSize - 1) / data.PageSize is var last && last < number)
        {
            PageNumber = last;
            Result = await ReadAsync(search, last, limit);
        }
        if (Viewer != null && Result is { Ok: true } && Offered(Current))
            Mine = await MineAsync(Viewer.SteamId, limit);
        // Staff who can open player pages get the Admin view icon in the pop-up, as on a public profile
        if (rights != null)
            StaffLink = (await rights).Has(GmmPanel.Auth.PanelPermissions.Need("history"));
        await PicturesAsync();
    }

    private async Task<CommandResult> ReadAsync(string search, int page, Task limit) =>
        await OwnListAsync(search, page, limit) is { } ranks ? ranks : Current.Source == PanelSource
            ? PanelList(Current.List, search, page) is { } own ? new CommandResult(true, "", Data: own) : new CommandResult(false, "That list isn't offered.")
            : await _data.PublicAsync(Current.Source, Current.List, page, search, Current.Source == "simpleadmin" ? "all" : "").Within(limit) ?? Waiting.Late;

    // The page's players' Steam pictures (and names, for a ban made by SteamID alone): the ones not known yet are asked for,
    // and the page waits at most 1.5 s for them; the rest show next time (Steam's answers are kept 6 hours)
    private async Task PicturesAsync()
    {
        if (Result?.Data is not { } data || data.Columns.FirstOrDefault(c => c.Kind == "steamid")?.Key is not { } key)
            return;
        var steam = HttpContext.RequestServices.GetRequiredService<GmmPanel.Auth.SteamProfile>();
        var missing = data.Rows.Select(r => r.GetValueOrDefault(key)).OfType<string>().Distinct()
            .Where(id => Commands.CommandCatalog.IsSteamId(id) && steam.KnownAvatar(id) == null).Take(25)
            .Select(id => steam.AvatarAsync(id)).ToList();
        if (missing.Count > 0)
            await Task.WhenAny(Task.WhenAll(missing), Task.Delay(1500));
    }
}
