using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages.Audit;

// The audit log (panel admins): searchable by who, what and detail, a server, the result and how far back, newest first,
// 100 a page; and the whole log or a recent part of it as a JSON or CSV file
public class IndexModel : PanelPage
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public const int PageSize = 25;   // As every other table
    private readonly AuditLog _audit;
    private readonly PanelStore _store;
    private readonly History _history;
    private readonly SteamProfile _steam;

    public IndexModel(AuditLog audit, PanelStore store, History history, SteamProfile steam)
    {
        _audit = audit;
        _store = store;
        _history = history;
        _steam = steam;
    }

    // An entry's action in words. A Features save written as the whole list is worded by what changed since the save before
    // it (read once, only when the page shows one)
    private List<AuditEntry>? _featureSaves;
    public AuditText.Action Describe(AuditEntry entry)
    {
        string? before = null;
        if (entry.What.StartsWith("features: ", StringComparison.Ordinal))
        {
            _featureSaves ??= _audit.WholeFeatureSaves();
            int at = _featureSaves.FindIndex(e => e.At == entry.At && e.What == entry.What && e.Who == entry.Who);
            before = at > 0 ? _featureSaves[at - 1].What : null;
        }
        return AuditText.Describe(entry.What, before);
    }

    // A SteamID's name as the panel knows it (who played, Steam's own), so an action names the player rather than the number
    public string? NameOf(string steamId) => _history.Player(steamId)?.Name is { Length: > 0 } played ? played : _steam.KnownName(steamId);

    [BindProperty(SupportsGet = true)] public string Q { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Server { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string Result { get; set; } = "";   // "", ok, refused
    [BindProperty(SupportsGet = true)] public int Days { get; set; } = 7;          // 1, 7, 30, 90, 0 = everything
    [BindProperty(SupportsGet = true)] public int P { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public string Sort { get; set; } = "";       // A header's order: "key", or "-key" descending; "" newest first
    // By time, a page goes on from an entry (Keyset): the entries older or newer than it; P is then only the number shown
    [BindProperty(SupportsGet = true)] public string? Older { get; set; }
    [BindProperty(SupportsGet = true)] public string? Newer { get; set; }

    public List<AuditEntry> Entries { get; private set; } = new();
    public int Total { get; private set; }
    public int Pages => Math.Max(1, (Total + PageSize - 1) / PageSize);
    // "Page 2 of 9" only while the count is exact: past the cap a search's pages go on further than the count says
    public bool ShowPage => Pages > 1 && Total <= PanelDb.CountCap;

    // The pager by time: the button back toward the list's start and the one on through it, each with its address (null: none
    // that way). Newest first, back is Newer and on is Older; oldest first (the When header), the other way round
    public bool ByTime { get; private set; }
    public (bool Older, string? Url) Back { get; private set; }
    public (bool Older, string? Url) On { get; private set; }
    public List<string> ServerNames => _store.Current.Servers.Select(s => s.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public void OnGet()
    {
        AuditSearch search = Search();
        // A header's order (newest first within it); anything unknown keeps newest first
        Sort = Sort is { Length: <= 12 } sort && Regex.IsMatch(sort, "^-?[a-z]+$") ? sort : "";
        bool desc = Sort.StartsWith('-');
        Func<AuditEntry, string>? by = Sort.TrimStart('-') switch
        {
            "user" => e => (e.Who ?? "").ToLowerInvariant(),
            "action" => e => AuditText.Describe(e.What ?? "").Title.ToLowerInvariant(),
            "server" => e => (e.Server ?? "").ToLowerInvariant(),
            "result" => e => e.Ok ? "1" : "0",
            _ => null
        };
        if (by != null)
        {
            // A column's order needs every entry the search finds
            List<AuditEntry> all = _audit.Find(search, newestFirst: true);
            all = (desc ? all.OrderByDescending(by) : all.OrderBy(by)).ToList();
            Total = all.Count;
            P = Math.Clamp(P, 1, Pages);
            Entries = all.Skip((P - 1) * PageSize).Take(PageSize).ToList();
            return;
        }
        // By time: only this page's entries are read, on from the one before it (the count stops at the cap, as before)
        Total = _audit.Count(search);
        bool newest = Sort != "when";
        KeysetPage<AuditEntry> page = _audit.Page(search, newest, PageSize, Keyset.Parse(Older), Keyset.Parse(Newer));
        Entries = page.Rows;
        P = page.First ? 1 : Math.Clamp(P, 2, ShowPage ? Pages : int.MaxValue - 1);
        ByTime = true;
        (bool, string?) older = (true, page.Older is { } o ? PageUrl(newest ? P + 1 : P - 1) + $"&older={o}" : null);
        (bool, string?) newer = (false, page.Newer is { } n ? PageUrl(newest ? P - 1 : P + 1) + $"&newer={n}" : null);
        (Back, On) = newest ? (newer, older) : (older, newer);
    }

    // What the search's filters keep
    private AuditSearch Search()
    {
        // An empty box in the search form binds as null, not ""
        Q ??= "";
        Server ??= "";
        Result ??= "";
        DateTimeOffset since = Days is 1 or 7 or 30 or 90 ? DateTimeOffset.UtcNow.AddDays(-Days) : DateTimeOffset.MinValue;
        return new AuditSearch(since, Q.Trim(), Server, Result switch { "ok" => true, "refused" => false, _ => null });
    }

    public string PageUrl(int page, string? sort = null) => $"/audit?q={Uri.EscapeDataString(Q)}&server={Uri.EscapeDataString(Server)}&result={Result}&days={Days}&p={page}" +
        ((sort ?? Sort) is { Length: > 0 } order ? $"&sort={Uri.EscapeDataString(order)}" : "");

    // What the search shows (q, server, result, days), every page of it; format: json or csv. What everyone did, console
    // lines included, so a Steam sign-in from the last hour first, as the backup's download asks (StepUp's attribute only
    // covers POSTs), then back to this search
    public async Task<IActionResult> OnGetExportAsync(string? format)
    {
        if (!await StepUp.FreshAsync(HttpContext))
            return LocalRedirect("/signin?ReturnUrl=" + Uri.EscapeDataString(PageUrl(1)));
        List<AuditEntry> entries = _audit.Find(Search());
        string filters = string.Join(", ", new[] { Q.Trim().Length > 0 ? $"\"{Q.Trim()}\"" : null, Server.Length > 0 ? Server : null, Result.Length > 0 ? Result : null, Days > 0 ? $"{Days} days" : "everything" }.Where(f => f != null));
        _audit.Write(Admin.Audit, $"audit export {(format == "csv" ? "csv" : "json")} ({filters}, {entries.Count} entries)", null, true, "");
        string stamp = GmmPanel.Data.PanelTime.Now.ToString("yyyy-MM-dd");
        // The page's own columns: Time (UTC), User, Action (as the page words it), Server, Result, Details
        var rows = entries.Select(e => new
        {
            time = e.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            user = e.Who ?? "",
            action = AuditText.Text(Describe(e)),
            server = e.Server ?? "",
            result = e.Ok ? "Success" : "Failure",
            details = e.Detail ?? ""
        }).ToList();
        if (format == "csv")
        {
            var csv = new StringBuilder("Time (UTC),User,Action,Server,Result,Details\r\n");
            foreach (var r in rows)
                csv.Append(string.Join(",", Cell(r.time), Cell(r.user), Cell(r.action), Cell(r.server), r.result, Cell(r.details))).Append("\r\n");
            // A byte-order mark, so Excel reads it as UTF-8
            return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv; charset=utf-8", $"audit-{stamp}.csv");
        }
        return File(JsonSerializer.SerializeToUtf8Bytes(rows, Json), "application/json", $"audit-{stamp}.json");
    }

    // A CSV cell: quoted, quotes doubled, and a leading = + - @ made harmless so a spreadsheet doesn't run it as a formula
    private static string Cell(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
