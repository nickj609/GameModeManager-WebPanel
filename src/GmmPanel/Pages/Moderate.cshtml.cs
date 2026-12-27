using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// Moderate: bans, mutes, warnings, appeals and reports; who's on, the chat log and everyone seen; and the admin lists.
// The panel has no database access: the selected server's GameModeManager reads CS2-SimpleAdmin's and VIPCore's own databases (allow-listed, read-only queries) and writes through the plugin's own
// console commands. Appeals, reports, the chat log and player history are the panel's own (Data/PanelLists.cs).
public class ModerateModel : PanelPage
{
    private static readonly string[] ArgNames = { "source", "list", "action", "steamid", "minutes", "reason", "group", "amount", "name", "flags", "immunity", "text", "page", "search", "filter", "id", "where" };

    // The page's sections, and which lists can fill each, in order of preference
    public sealed record Tab(string Id, string Label, string Icon, string Group, (string Source, string List)[] Lists, string Empty)
    {
        // Covers all the servers, not the chosen one
        public bool Everywhere => Lists.Any(list => list.Source is PanelLists.Id or Vips.Source);
    }

    public static readonly Tab[] Tabs =
    {
        new("bans", "Bans", "ban", "Moderation", new[] { ("simpleadmin", "bans") },
            "Bans come from CS2-SimpleAdmin's database. It isn't installed on this server, or its database can't be read."),
        new("mutes", "Mutes & gags", "mute", "Moderation", new[] { ("simpleadmin", "mutes") },
            "Mutes and gags come from CS2-SimpleAdmin's database. It isn't installed on this server, or its database can't be read."),
        new("warns", "Warnings", "gavel", "Moderation", new[] { ("simpleadmin", "warns") },
            "Warnings come from CS2-SimpleAdmin's database. It isn't installed on this server, or its database can't be read."),
        // Accounts with no ban that used a banned account's IP since the ban (GameModeManager compares the IPs; none are sent)
        new("alts", "Linked accounts", "warning", "Moderation", new[] { ("simpleadmin", "evaders") },
            "Linked accounts need GameModeManager 2.6.0 or newer, and CS2-SimpleAdmin with CheckMultiAccountsByIp on."),
        new("live", "Who's on", "players", "Players", new[] { (PanelLists.Id, "online") }, ""),
        new("chat", "Chat log", "chat", "Players", new[] { (PanelLists.Id, "chat") }, ""),
        new("seen", "Player history", "clock", "Players", new[] { (PanelLists.Id, "seen") }, ""),
        // VIPCore's VIPs, for every server with it (Site settings, Features: VIP)
        new(Vips.ListId, "VIPs", "star", "Players", new[] { (Vips.Source, Vips.ListId) }, ""),
        new("appeals", "Appeals", "appeal", "Players", new[] { (PanelLists.Id, "appeals") }, ""),
        new("reports", "Reports", "flag", "Players", new[] { (PanelLists.Id, "reports") }, ""),
        // CounterStrikeSharp's own lists (admins.json, admin_groups.json and CS2-SimpleAdmin's, which it loads into them), with
        // SimpleAdmin's add and remove when it's installed: one place for every admin
        new("admins", "Server admins", "shield", "Admins", new[] { ("server", "admins") }, ""),
        new("groups", "Server groups", "players", "Admins", new[] { ("server", "groups") }, ""),
    };

    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly CommandService _commands;
    private readonly PanelLists _lists;
    private readonly Tickets _tickets;
    private readonly History _history;
    private readonly AuditLog _audit;
    private readonly Vips _vips;
    private readonly Offences _offences;

    public ModerateModel(PanelStore store, AgentRegistry registry, CommandService commands, PanelLists lists, Tickets tickets, History history, AuditLog audit, Vips vips, Offences offences)
    {
        _vips = vips;
        _offences = offences;
        _audit = audit;
        _store = store;
        _registry = registry;
        _commands = commands;
        _lists = lists;
        _tickets = tickets;
        _history = history;
    }

    public ServerView? View { get; private set; }

    // The server the lists are read through (picked in the sidebar)
    public string? Server => View?.Name;

    // The server's lists, its own ("This server": the Panel page's flags apply) and the panel's
    public List<DataSource> Sources { get; private set; } = new();

    // A tab's list: the first of its candidates that's installed (available or not), so its reason can be shown
    public (DataSource Source, DataList? List)? Find(Tab tab) => Find(tab, Sources);

    private static (DataSource Source, DataList? List)? Find(Tab tab, List<DataSource> sources)
    {
        foreach (var (sourceId, listId) in tab.Lists)
        {
            DataSource? source = sources.FirstOrDefault(d => d.Id == sourceId);
            if (source == null)
                continue;
            DataList? list = source.Lists.FirstOrDefault(l => l.Id == listId);
            if (list != null || !source.Available)
                return (source, list);
        }
        return null;
    }

    // The viewer's admin flags on the server the lists are read through
    public Access Access { get; private set; } = Access.Visitor;

    // Moderation tabs show (with why they're empty) unless the viewer's flags rule the list out; the others only when their
    // list exists and the flags allow reading it
    public IEnumerable<Tab> Shown => ShownTo(Access, Sources);

    public static IEnumerable<Tab> ShownTo(Access access, List<DataSource> sources) => Tabs.Where(tab => !SwitchedOff(tab.Id)).Where(tab => Find(tab, sources) is { } found
        ? found.List == null ? tab.Id != Vips.ListId || access.Has(Flags.Root) : access.Has(found.List.Flag)
        : tab.Group == "Moderation" && access.IsStaff);

    // Site settings, Features: what was sent before is kept, and comes back with the switch
    private static bool SwitchedOff(string tab) => tab is "reports" or "appeals" or "alts" && ServerNames.Store is { } store && !Features.On(store.Current, tab);

    // The same for a list by its address: 404, as the page of a feature that's off. "linked" is one player's linked accounts
    private bool ListOff => Args(Request.Query).GetValueOrDefault("list") is { } list && SwitchedOff(list is "evaders" or "linked" ? "alts" : list);

    // A change to a server's list also needs its Panel.Allow to take moderation (the panel's own lists are the panel's)
    public bool CanDo(DataAction action) => CanDo(Source?.Id, action);

    public bool CanDo(string? source, DataAction action) => Access.Has(action.Flag)
        && (source == PanelLists.Id || View == null || ServerAllow.Takes(_registry.Get(ServerFor(source))?.Connection?.Hello, "moderate"));

    // Filled for the _DataTable partial
    public DataSource? Source { get; private set; }
    public DataList? List { get; private set; }
    public CommandResult? Result { get; private set; }
    public string Search { get; private set; } = "";
    public string Filter { get; private set; } = "";
    public string Sort { get; private set; } = "";
    public string OnlyServer { get; private set; } = "";   // The panel's lists: one server (chat, player history, reports)
    public string Range { get; private set; } = "";        // The chat log: hour, day or week
    // The VIP page's tiers, lowest first: moving a VIP to a later one is an upgrade, to an earlier one a downgrade
    public List<string> VipTierOrder => VipModel.Parse(_store.Current.VipPerks, null).Tiers.Select(t => t.Name).ToList();
    // Each tier's price as the VIP page shows it ("$5 a month"), shown beside it when picking a new tier
    public Dictionary<string, string> VipTierPrices => VipModel.Parse(_store.Current.VipPerks, null).Tiers
        .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Price, StringComparer.OrdinalIgnoreCase);
    // The servers the viewer may pick for those
    public List<string> PickableServers => _store.Current.Servers.Where(s => Admin.CanUse(s.Name)).Select(s => s.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();

    // Staff on more than one server: the lists then say which they cover, and the panel's own may pick one
    public bool Several { get; private set; }

    // The servers where the viewer answers appeals, for the open count on the Appeals tab (null: every server)
    public Func<string, bool>? AppealsFrom { get; private set; }

    // The same for reports, on the Reports tab
    public Func<string, bool>? ReportsFrom { get; private set; }

    // Signed in through Steam within the hour: the admins and groups lists can be changed (StepUp)
    public bool Fresh { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        await LoadAsync();
        Fresh = await StepUp.FreshAsync(HttpContext);
        AppealsFrom = await ServersWithAsync(PanelPermissions.Need("appeals"));
        ReportsFrom = await ServersWithAsync(PanelPermissions.Need("reports"));
        Several = (await AccessForAll(PickableServers)).Count(right => right.Value.IsStaff) > 1;
        if (Server != null)
            Selection.Set(HttpContext, Server);
        // Moderate is for people with some admin flag on that server (or panel admins)
        return View == null || Access.IsStaff ? Page() : LocalRedirect("/denied");
    }

    // The parts and what's done from them are for staff on that server, as the page is; each list and action also asks for its
    // own flag (PageOfAsync, CommandService)
    private IActionResult? Refused => Access.IsStaff ? null : Forbid();

    // One page of a list: the panel's own, or through the agent
    public async Task<IActionResult> OnGetListAsync()
    {
        if (!await LoadAsync())
            return Content("");
        if (Refused is { } refused)
            return refused;
        if (ListOff)
            return NotFound();
        Result = await PageOfAsync(int.TryParse(Request.Query["page"], out int page) ? page : 1, Request.Query["older"].ToString(), Request.Query["newer"].ToString());
        // The last row of the last page was just lifted or answered: the page before it, not "No active bans"
        if (page > 1 && Result is { Ok: true, Data: { ByTime: false, Rows.Count: 0 } })
            Result = await PageOfAsync(page - 1, counted: false);
        return Partial("_DataTable", this);
    }

    public const int ExportMax = 2000;

    // The list as shown (its search, filters and sort), every page of it up to 2,000 rows, as CSV or JSON: evidence or
    // records kept outside the panel. Logged, as the audit log's export is.
    public async Task<IActionResult> OnGetExportAsync(string? format)
    {
        if (!await LoadAsync())
            return NotFound();
        if (Refused is { } refused)
            return refused;
        if (ListOff)
            return NotFound();
        CommandResult first = await PageOfAsync(1);
        if (!first.Ok || first.Data is not { } data || List == null)
            return Content(first.Message);
        var rows = data.Rows.ToList();
        int pages = Math.Max(1, (data.Total + data.PageSize - 1) / Math.Max(1, data.PageSize));
        // A list read by time goes on from each page's last line (the chat log); the others by page number
        string? older = data.ByTime ? data.Older : null;
        bool cut = false;
        for (int page = 2; (data.ByTime ? older != null : page <= pages) && rows.Count < ExportMax; page++)
        {
            // The whole export counts as one of their commands
            CommandResult next = await PageOfAsync(page, older, counted: false);
            if (!next.Ok || next.Data == null)
            {
                cut = true;
                break;
            }
            if (next.Data.Rows.Count == 0)
                break;
            rows.AddRange(next.Data.Rows);
            older = next.Data.Older;
        }
        // Not all of it: 2,000 rows at most, or a server that stopped answering on the way. The file's name and the log say so
        cut |= rows.Count > ExportMax || (data.ByTime ? older != null : data.Total > rows.Count) && rows.Count >= ExportMax;
        rows = rows.Take(ExportMax).ToList();
        var columns = data.Columns;
        string filters = string.Join(", ", new[] { Search.Length > 0 ? $"\"{Search}\"" : null, Filter.Length > 0 ? Filter : null, OnlyServer.Length > 0 ? OnlyServer : null, Range.Length > 0 ? Range : null }.Where(f => f != null));
        _audit.Write(Admin.Audit, $"list export {(format == "csv" ? "csv" : "json")} {List.Id} ({(filters.Length > 0 ? filters + ", " : "")}{rows.Count} rows{(cut ? ", cut short" : "")})", Server, true, "");
        string stamp = GmmPanel.Data.PanelTime.Now.ToString("yyyy-MM-dd");
        string name = $"{List.Id}-{stamp}{(cut ? $"-first-{rows.Count}" : "")}";
        if (format == "csv")
        {
            return File(Csv.File(columns.Select(c => c.Label), rows.Select(row => columns.Select(c => Cell(row, c)))), Csv.Type, $"{name}.csv");
        }
        var json = rows.Select(row => columns.ToDictionary(c => c.Label, c => Cell(row, c))).ToList();
        return File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(json, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), "application/json", $"{name}.json");
    }

    // A value in an export: a time in the panel's time zone, as the list shows it
    private static string Cell(Dictionary<string, string?> row, DataColumn column) =>
        column.Kind == "time" && Format.Moment(row, column.Key) is { } at ? Format.Time(at) : row.GetValueOrDefault(column.Key) ?? "";

    // One page of the list the query names, with its filters: the panel's own, or through the agent. older, newer: a panel
    // list read by time goes on from that line (the chat log's Older and Newer)
    private async Task<CommandResult> PageOfAsync(int number, string? older = null, string? newer = null, bool counted = true)
    {
        var args = Args(Request.Query);
        Source = Sources.FirstOrDefault(d => d.Id == args.GetValueOrDefault("source"));
        List = Source?.Lists.FirstOrDefault(l => l.Id == args.GetValueOrDefault("list"));
        Search = args.GetValueOrDefault("search") ?? "";
        Filter = args.GetValueOrDefault("filter") ?? "";
        // Panel lists only, read here (never sent to GameModeManager): a server they may see, a known range, the sort
        OnlyServer = Request.Query["srv"].ToString() is { Length: > 0 } srv && PickableServers.Contains(srv, StringComparer.OrdinalIgnoreCase) ? srv : "";
        Range = Request.Query["range"].ToString() is "hour" or "day" or "week" ? Request.Query["range"].ToString() : "";
        Sort = (Request.Query["sort"].ToString() is { Length: <= 32 } sort && System.Text.RegularExpressions.Regex.IsMatch(sort, "^-?[a-z]*$")) ? sort : "";
        args["page"] = number.ToString();
        CommandResult result;
        if (Source?.Id == PanelLists.Id)
        {
            result = List == null ? new CommandResult(false, T("That list isn't offered."))
                : !Access.Has(List.Flag) ? new CommandResult(false, F("You need the {0} admin flag on {1} for that.", List.Flag, Server))
                : _lists.Page(List.Id, Filter, Search, number, await ServersWithAsync(List.Flag), Sort, OnlyServer, Range, older, newer, Admin.Self);
        }
        else
        {
            result = await _commands.RunAsync(Admin, ServerFor(Source?.Id), "query", args, counted: counted);
            if (Source?.Id == "server" && List?.Id is "admins" or "groups" && result.Data != null)
                await MarkSimpleAdminAsync(List.Id, result.Data);
            // VIPs added while they were off the server have no name until they join: the panel may know it
            if (Source?.Id == Vips.Source && result.Data != null)
                foreach (var row in result.Data.Rows.Where(r => string.IsNullOrEmpty(r.GetValueOrDefault("name"))))
                    row["name"] = _history.Player(row.GetValueOrDefault("steamid") ?? "")?.Name ?? "";
        }
        return result;
    }

    // Which server admins and groups CS2-SimpleAdmin keeps ("from": SimpleAdmin, else the CounterStrikeSharp files), with
    // SimpleAdmin's names; admins.json doesn't name its admins to GameModeManager, so names the panel has seen fill the rest
    private async Task MarkSimpleAdminAsync(string list, DataPage page)
    {
        var kept = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string key = list == "admins" ? "steamid" : "group";
        if (Sources.Any(s => s.Id == "simpleadmin" && s.Available))
            for (int number = 1; number <= 8; number++)
            {
                CommandResult sa = await _commands.RunAsync(Admin, View!.Name, "query", new() { ["source"] = "simpleadmin", ["list"] = list, ["page"] = number.ToString() }, counted: false);
                if (sa.Data == null)
                    break;
                foreach (var row in sa.Data.Rows)
                    if (row.GetValueOrDefault(key) is { Length: > 0 } id)
                        kept[id] = row.GetValueOrDefault("name");
                if (number * sa.Data.PageSize >= sa.Data.Total)
                    break;
            }
        page.Columns.Add(new DataColumn { Key = "from", Label = "Kept in" });
        foreach (var row in page.Rows)
        {
            string id = row.GetValueOrDefault(key) ?? "";
            row["from"] = kept.ContainsKey(id) ? "SimpleAdmin" : list == "admins" ? "admins.json" : "admin_groups.json";
            if (list == "admins" && string.IsNullOrEmpty(row.GetValueOrDefault("name")))
                row["name"] = kept.GetValueOrDefault(id) is { Length: > 0 } name ? name : _history.Player(id)?.Name ?? "";
        }
    }

    // A write (ban, unban, mute, kick, an appeal's answer ...): a toast, then the open list reloads
    public async Task<IActionResult> OnPostModerateAsync()
    {
        if (!await LoadAsync())
            return NotFound();
        if (Refused is { } refused)
            return refused;
        var args = Args(Request.Form);
        // Server admins' and groups' SimpleAdmin actions go to SimpleAdmin's own list of the same name
        if (args.GetValueOrDefault("source") == "server" && args.GetValueOrDefault("action") is { } act && act.StartsWith("sa-", StringComparison.Ordinal))
        {
            args["source"] = "simpleadmin";
            args["action"] = act[3..];
        }
        // Changing the admins and groups lists needs StepUp's proof of a Steam sign-in from the last hour (CommandService checks it)
        CommandResult result = args.GetValueOrDefault("source") == PanelLists.Id
            ? await AnswerAsync(args)
            : await _commands.RunAsync(Admin, ServerFor(args.GetValueOrDefault("source")), "moderate", args, await StepUp.Proof.OfAsync(HttpContext));
        // A rule picked (RuleBook): what was done counts towards that player's next offence for it. Who's on's is done where they play
        if (result.Ok && args.GetValueOrDefault("source") is ("simpleadmin" or PanelLists.Id) and { } source && args.GetValueOrDefault("action") is { } done && RuleBook.Actions.Contains(done)
            && args.GetValueOrDefault("steamid") is { } punished && Offences.Pick(_store.Current, Request.Form["rule"]) is { } broken
            && !_offences.Add(punished, broken, done, RuleBook.Timed(done) && int.TryParse(args.GetValueOrDefault("minutes"), out int minutes) ? minutes : -1,
                Admin.SteamId, Admin.Name, source == PanelLists.Id ? args["where"] : ServerFor(source)))
            result = DoneNotSaved;
        if (result.Ok)
            Response.Headers["HX-Trigger"] = JsonSerializer.Serialize(new { refreshList = true });
        return Partial("_Toast", result);
    }

    // The rules with punishments (RuleBook), for CS2-SimpleAdmin's ban, mute and warn forms and Who's on: each with its steps, which
    // panel.js picks from by how many times the SteamID typed was punished for it (OnGetOffences)
    public sealed record RulePick(int Number, string Label, string Reason, string Key, string Steps);
    public List<RulePick> RulePicks => _rulePicks ??= RuleBook.Read(_store.Current.Rules).Where(r => r.Steps.Count > 0)
        .Select(r => new RulePick(r.Number, RuleBook.Short(r), RuleBook.Reason(r, _store.Current.Site.Language), r.Key,
            JsonSerializer.Serialize(r.Steps.Select(s => new { a = s.Action, m = s.Minutes, l = RuleBook.Length(Math.Max(0, s.Minutes)), n = RuleBook.Label(s) }))))
        .ToList();
    private List<RulePick>? _rulePicks;

    // Whether a rule's punishments have a kick: Who's on's Kick then asks which rule it's for, as its Ban does. A kick takes no reason
    public bool KicksForRules => _kicksForRules ??= RuleBook.Read(_store.Current.Rules).Any(r => r.Steps.Any(s => s.Action == "kick"));
    private bool? _kicksForRules;

    // How many times the panel punished a SteamID for each rule (by its key), for staff who can punish here
    public async Task<IActionResult> OnGetOffencesAsync(string? steamid)
    {
        if (!await LoadAsync())
            return NotFound();
        bool punishes = Sources.Where(s => s.Id is "simpleadmin" or PanelLists.Id)
            .Any(s => s.Lists.SelectMany(l => l.Actions).Any(a => RuleBook.Actions.Contains(a.Id) && CanDo(s.Id, a)));
        if (!punishes)
            return Forbid();
        return steamid != null && CommandCatalog.IsSteamId(steamid) ? new JsonResult(_offences.Counts(steamid)) : BadRequest();
    }

    // Bulk (the bar over CS2-SimpleAdmin's lists): one undo (Unban, Unmute ...) for each ticked SteamID, each sent and checked as
    // a single row's would be (flags, audit log), then one toast with how many went through
    public const int BulkMax = 50;
    public async Task<IActionResult> OnPostBulkAsync()
    {
        if (!await LoadAsync())
            return NotFound();
        if (Refused is { } refused)
            return refused;
        var args = Args(Request.Form);
        args.Remove("steamid");
        string action = args.GetValueOrDefault("action") ?? "";
        var ids = Request.Form["steamid"].OfType<string>().Where(CommandCatalog.IsSteamId).Distinct().ToList();
        if (args.GetValueOrDefault("source") != "simpleadmin" || action is not ("unban" or "unmute" or "ungag" or "unsilence"))
            return Partial("_Toast", new CommandResult(false, T("That can't be done to several at once.")));
        if (ids.Count == 0)
            return Partial("_Toast", new CommandResult(false, T("Nobody is ticked.")));
        if (ids.Count > BulkMax)
            return Partial("_Toast", new CommandResult(false, F("Tick {0} or fewer at a time.", BulkMax)));
        int done = 0, sent = 0;   // The whole of it counts as one of their commands
        string? problem = null;
        foreach (string id in ids)
        {
            var one = new Dictionary<string, string>(args) { ["steamid"] = id };
            CommandResult result = await _commands.RunAsync(Admin, ServerFor("simpleadmin"), "moderate", one, counted: sent++ == 0);
            if (result.Ok)
                done++;
            else
                problem ??= result.Message;
        }
        if (done > 0)
            Response.Headers["HX-Trigger"] = JsonSerializer.Serialize(new { refreshList = true });
        return Partial("_Toast", done == ids.Count
            ? new CommandResult(true, N(done, "Done for {0} player.", "Done for {0} players."))
            : new CommandResult(false, F("Done for {0} of {1}.", done, ids.Count) + " " + problem, Partly: done > 0));
    }

    // The panel's own lists' writes: only Message, Kick and Ban from Who's on (appeals and reports are answered on their own page, Pages/Ticket)
    private async Task<CommandResult> AnswerAsync(Dictionary<string, string> args)
    {
        if (args.GetValueOrDefault("list") != "online")
            return new CommandResult(false, T("That isn't there any more."));
        string where = args.GetValueOrDefault("where") ?? "";
        if (_store.Current.Servers.All(s => !s.Name.Equals(where, StringComparison.OrdinalIgnoreCase)))
            return new CommandResult(false, T("That server isn't on the panel."));
        var sent = new Dictionary<string, string> { ["source"] = "server", ["list"] = "players", ["action"] = "kick", ["steamid"] = args.GetValueOrDefault("steamid") ?? "" };
        if (args.GetValueOrDefault("action") == "message")
            (sent["action"], sent["text"]) = ("message", args.GetValueOrDefault("text") ?? "");
        // Through CS2-SimpleAdmin on the server they're on, as the Bans form does
        else if (args.GetValueOrDefault("action") == "ban")
            sent = new() { ["source"] = "simpleadmin", ["list"] = "bans", ["action"] = "ban", ["steamid"] = args.GetValueOrDefault("steamid") ?? "", ["minutes"] = args.GetValueOrDefault("minutes") ?? "", ["reason"] = args.GetValueOrDefault("reason") ?? "" };
        return await _commands.RunAsync(Admin, where, "moderate", sent);
    }

    private static Dictionary<string, string> Args(IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> values)
    {
        var args = new Dictionary<string, string>();
        foreach (var (key, value) in values)
            if (ArgNames.Contains(key) && !string.IsNullOrEmpty(value))
                args[key] = value.ToString().Trim();
        return args;
    }

    // The server a list is read and changed through: VIPs may go through another one than the chosen
    private string? _vipServer;
    private string ServerFor(string? source) => source == Vips.Source && _vipServer != null ? _vipServer : View!.Name;

    private async Task<bool> LoadAsync()
    {
        string? server = Selection.Get(HttpContext, Admin, _store);
        View = server == null ? null : _registry.Get(server);
        Access = await AccessAsync(server);
        var vips = _vips.Through(Admin, server);
        _vipServer = vips?.Server;
        Sources = SourcesOf(View, vips?.Data);
        return View != null;
    }

    // Every list a server offers staff: its own, CS2-SimpleAdmin's, the panel's, and VIPCore's (Vips.Through)
    public static List<DataSource> SourcesOf(ServerView? view, DataSource? vips)
    {
        var data = view?.Status?.Data ?? new();
        DataSource? simpleAdmin = data.FirstOrDefault(d => d.Id == "simpleadmin" && d.Available);
        // The server's own lists and CS2-SimpleAdmin's (an older GameModeManager may still report other plugins: left out)
        return data.Where(source => source.Id is "server" or "simpleadmin").Select(source => WithPanelFlags(source, simpleAdmin))
            // Offline: the server's own lists say why they're empty; the panel's own (reports, chat, history) still work
            .Select(source => view is { Online: false } ? new DataSource { Id = source.Id, Name = source.Name, Available = false, Lists = source.Lists,
                Reason = T("The server is offline.") } : source)
            .Append(PanelLists.Source()).Concat(vips == null ? Array.Empty<DataSource>() : new[] { vips }).ToList();
    }

    // "This server"'s lists use the Panel page's flags (live players, kick, server admins), as CommandFlags does
    // Server admins and groups also carry CS2-SimpleAdmin's add and remove (as "sa-" actions, sent to SimpleAdmin): remove
    // only on rows SimpleAdmin keeps (admins.json and admin_groups.json are changed in their files)
    private static DataSource WithPanelFlags(DataSource source, DataSource? simpleAdmin)
    {
        if (source.Id != "server")
            return source;
        List<DataAction> SimpleAdminActions(string list) => simpleAdmin?.Lists.FirstOrDefault(l => l.Id == list)?.Actions
            .Select(a => new DataAction { Id = "sa-" + a.Id, Label = a.Label, Row = a.Row, Flag = a.Flag, Fields = a.Fields, When = a.Row ? new() { ["from"] = "SimpleAdmin" } : a.When }).ToList() ?? new();
        return new DataSource
        {
            Id = source.Id, Name = source.Name, Available = source.Available, Reason = source.Reason,
            Lists = source.Lists.Select(l => new DataList
            {
                Id = l.Id, Label = l.Label, Search = l.Search, Filters = l.Filters,
                Flag = l.Id == "players" ? PanelPermissions.Need("players") : PanelPermissions.Need("serveradmins"),
                Actions = l.Actions.Select(a => new DataAction { Id = a.Id, Label = a.Label, Row = a.Row, Fields = a.Fields, When = a.When, Flag = PanelPermissions.Need(a.Id == "message" ? "message" : "kick") })
                    .Concat(l.Id is "admins" or "groups" ? SimpleAdminActions(l.Id) : new()).ToList()
            }).ToList()
        };
    }
}
