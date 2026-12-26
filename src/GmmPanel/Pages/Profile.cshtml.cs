using static GmmPanel.Data.Lang;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// My profile: the signed-in person's own rows from CS2-SimpleAdmin (their bans, mutes and warnings), what
// they may do on each server, and their appeals and reports (they write them here; staff answer under Moderate)
[EnableRateLimiting("public")]
public class ProfileModel : PanelPage
{
    private static readonly (string Source, string List, string Label)[] Lists =
    {
        ("simpleadmin", "bans", "Bans"),
        ("simpleadmin", "mutes", "Mutes & gags"),
        ("simpleadmin", "warns", "Warnings")
    };

    private readonly PublicData _data;
    private readonly PanelStore _store;
    private readonly Tickets _tickets;
    private readonly History _history;
    private readonly Discord _discord;
    private readonly AuditLog _audit;
    private readonly UserPrefs _prefs;
    private readonly Backgrounds _backgrounds;
    private readonly Vips _vips;
    private readonly Ranks _ranks;
    private readonly Loadouts _loadouts;
    private readonly Sessions _sessions;

    public ProfileModel(PublicData data, PanelStore store, Tickets tickets, History history, Discord discord, AuditLog audit, UserPrefs prefs, Backgrounds backgrounds, Vips vips, Ranks ranks, Loadouts loadouts, Sessions sessions)
    {
        _sessions = sessions;
        _loadouts = loadouts;
        _ranks = ranks;
        _vips = vips;
        _backgrounds = backgrounds;
        _prefs = prefs;
        _data = data;
        _store = store;
        _tickets = tickets;
        _history = history;
        _discord = discord;
        _audit = audit;
    }

    public List<(string Label, CommandResult Result)> Sections { get; } = new();
    public List<(string Server, Access Access)> Servers { get; } = new();
    public List<Tickets.Ticket> Mine { get; private set; } = new();
    public List<(Vips.Vip Vip, List<string> Servers)> MyVips { get; private set; } = new();
    public Ranks.Standing? MyRank { get; private set; }
    public List<Ranks.Mission> Completed { get; private set; } = new();   // Your missions done in the last 2 weeks
    public List<Ranks.Mission>? MyMissions { get; private set; }   // Null: no missions to show
    public Ranks.Stats? MyStats { get; private set; }   // K4-System's numbers, while its stats module is on
    public List<Ranks.Achievement> MyAchievements { get; private set; } = new();   // Every achievement, with your progress
    public List<Loadouts.Loadout> Saved => FeatureOn("skins") ? _loadouts.Of(Admin.SteamId) : new();   // The loadouts they saved on Skins
    public bool Banned { get; private set; }
    public string? Message { get; private set; }
    public bool MessageOk { get; private set; }
    public string AppealText { get; private set; } = "";   // A refused appeal's words, shown again in its box
    public bool AppealWrong { get; private set; }          // The refusal is about those words: said beside the box too
    public (string Ticket, string Text) Reply { get; private set; }   // A refused reply's words, in its own box again
    public string? DiscordName => _prefs.Discord(Admin.SteamId);
    public long Played { get; private set; }
    public long PlayedThisWeek { get; private set; }
    public string? Country { get; private set; }   // The country GameModeManager last looked up for them (Player countries)

    // How many of a list's rows are still in force (bans, mutes and warnings that are ACTIVE and haven't ended)
    public int Active(string label) => Sections.FirstOrDefault(s => s.Label == label).Result?.Data?.Rows.Count(InForce) ?? 0;

    // A row still in force: ACTIVE, and its end not passed (CS2-SimpleAdmin keeps a ban ACTIVE until it cleans up)
    public static bool InForce(Dictionary<string, string?> row) => Format.InForce(row);

    // Servers grouped by what the person may do there, so identical rows read as one: the scope ("All servers (6)"), the
    // permissions ("Full access · panel admin", "Flags: @css/ban @css/kick · Group: #moderator") and the role tag
    public List<(List<string> Servers, Access Access, string Detail)> AccessGroups => Servers
        .Select(s => (s.Server, s.Access, Detail: s.Access.PanelAdmin ? T("Full access · panel admin")
            : string.Join(" · ", new[]
            {
                s.Access.Flags.Count > 0 ? F("Flags {0}", string.Join(" ", s.Access.Flags.OrderBy(f => f))) : T("No admin flags"),
                s.Access.Groups.Count > 0 ? F("Group {0}", string.Join(" ", s.Access.Groups)) : null
            }.Where(part => part != null))))
        .GroupBy(s => (s.Access.RoleName, s.Access.RoleClass, s.Detail))
        .Select(g => (g.Select(x => x.Server).ToList(), g.First().Access, g.Key.Detail))
        .ToList();
    public bool ProfileHidden => _prefs.IsHidden(Admin.SteamId);

    // Where they're signed in: this browser first, then the others, newest first
    public List<(string Id, Sessions.Session Session, bool Here)> SignIns { get; private set; } = new();

    private async Task<string?> ThisSignInAsync() =>
        (await HttpContext.AuthenticateAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme))
            .Properties?.Items.TryGetValue(Sessions.Key, out string? id) == true ? id : null;

    public async Task LoadSignInsAsync()
    {
        string? here = await ThisSignInAsync();
        SignIns = _sessions.Of(Admin.SteamId).Select(s => (s.Id, s.Session, s.Id == here)).OrderByDescending(s => s.Item3).ToList();
    }

    // Sign out one other browser (a lost phone, a shared PC): its next click goes to the sign-in page. Everywhere: every
    // device, this one too, as other sites' "Sign out everywhere" does
    public async Task<IActionResult> OnPostSignOutAsync(string? id, bool everywhere = false)
    {
        if (everywhere)
        {
            int all = _sessions.End(Admin.SteamId);
            _audit.Write(Admin.Audit, "signed out everywhere", null, true, $"{all} sign-ins");
            await HttpContext.SignOutAsync(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
            return LocalRedirect("/");
        }
        string? here = await ThisSignInAsync();
        int ended = id != null && id != here ? _sessions.End(Admin.SteamId, only: id) : 0;
        if (ended > 0)
            _audit.Write(Admin.Audit, "signed out elsewhere", null, true, "1 sign-in");
        TempData["Sent"] = ended == 0 ? T("Nothing to sign out.") : T("Signed out on 1 other device.");
        return RedirectToPage(null, null, "signins");
    }

    // Hide or show their public profile (/u/<steamid>)
    public IActionResult OnPostPublic(bool hide)
    {
        _prefs.SetHidden(Admin.SteamId, hide);
        TempData["Sent"] = hide ? T("Your public profile is hidden.") : T("Your public profile is visible again.");
        return RedirectToPage();
    }

    // Staff page (Features): staff choose whether they're listed there; nobody is until they do
    public bool IsStaff => Admin.IsPanelAdmin || Servers.Any(s => s.Access.IsStaff);
    public bool ListedAsStaff => _prefs.ListsStaff(Admin.SteamId);

    public IActionResult OnPostStaffList(bool listed)
    {
        _prefs.SetListsStaff(Admin.SteamId, listed);
        TempData["Sent"] = listed ? T("You're on the Staff page.") : T("You're off the Staff page.");
        return RedirectToPage();
    }

    // What their public profile shows: each part they can leave out, unless the panel doesn't have it at all
    public List<(string Id, string Label, bool On)> ProfileParts => UserPrefs.Parts
        .Where(p => p.Id switch { "country" => FeatureOn("countries"), "ranks" => FeatureOn("ranks"), "loadouts" => FeatureOn("skins"), "discord" => DiscordName != null, _ => true })
        .Select(p => (p.Id, p.Label, _prefs.PartOn(Admin.SteamId, p.Id))).ToList();

    public IActionResult OnPostParts(string[]? show)
    {
        // A part that isn't offered now keeps what was picked for it
        var offered = ProfileParts.Select(p => p.Id).ToHashSet();
        _prefs.SetHiddenParts(Admin.SteamId, UserPrefs.Parts.Select(p => p.Id)
            .Where(id => offered.Contains(id) ? show?.Contains(id) != true : !_prefs.PartOn(Admin.SteamId, id)).ToList());
        TempData["Sent"] = T("Your public profile is updated.");
        return RedirectToPage();
    }

    // What's behind their public profile: one of the panel's backgrounds, or null for the dust
    public List<Background> BackgroundChoices => Backgrounds.Drawn(name => T(name)).Concat(_backgrounds.Own()).ToList();   // Drawn rooms first
    public Background? Background => _backgrounds.Get(_prefs.Background(Admin.SteamId));

    // Across the top of their public profile: one of the panel's pictures, or null for the site's default
    public List<Background> BannerChoices => _backgrounds.Pictures();
    public Background? Banner => _backgrounds.Get(_prefs.Banner(Admin.SteamId));
    public string? BannerPattern => BannerPatterns.Find(_prefs.Banner(Admin.SteamId));   // A pattern they picked (beats the site's banner)
    public bool BannerUnset => _prefs.Banner(Admin.SteamId).Length == 0;   // Nothing picked yet: the map they play most shows
    // A map they picked: its wide picture (null when it has none any more: the site's banner shows)
    public string? BannerMap => BannerMaps.Find(_prefs.Banner(Admin.SteamId)) is { } map ? Pictures.WideFor(map) : null;
    public string? BannerMapName => BannerMap != null ? BannerMaps.Find(_prefs.Banner(Admin.SteamId)) : null;
    // The picker's Maps group: the maps the servers run
    // (each map once: the site's upload for it, else its wide picture), and the uploads it shows, which the other group leaves out
    public List<(string Value, string Label, string Url)> BannerMapChoices => BannerMaps.Choices(RunStatuses, Pictures, BannerChoices);
    public HashSet<string> BannerMapUploads => BannerMaps.MapUploads(RunStatuses, BannerChoices);
    public string BannerPick => _prefs.Banner(Admin.SteamId);
    private IEnumerable<Protocol.StatusSnapshot> RunStatuses =>
        HttpContext.RequestServices.GetRequiredService<AgentRegistry>().All().Select(v => v.Status).OfType<Protocol.StatusSnapshot>();
    private MapPictures Pictures => HttpContext.RequestServices.GetRequiredService<MapPictures>();
    // The banner others see on the public profile (their pick, else the site's; null: the accent gradient), for the preview card
    public Background? ShownBanner
    {
        get
        {
            var site = HttpContext.RequestServices.GetRequiredService<PanelStore>().Current.Site;
            if (BannerPattern != null || BannerMap != null)
                return null;
            var shown = Banner ?? _backgrounds.Get(site.Banner);
            return shown is { Kind: "still" } ? shown : null;
        }
    }

    public IActionResult OnPostBanner(string? banner)
    {
        banner ??= "";
        if (banner.Length > 0 && banner != BannerPatterns.Default && BannerPatterns.Find(banner) == null && _backgrounds.Get(banner) is not { Kind: "still" }
            && !(BannerMaps.Find(banner) is { } map && Pictures.WideFor(map) != null))
            return BadRequest();
        _prefs.SetBanner(Admin.SteamId, banner);
        TempData["Sent"] = T("Profile banner saved.");
        return RedirectToPage();
    }

    public IActionResult OnPostBackground(string? background)
    {
        background ??= "";
        if (background.Length > 0 && _backgrounds.Get(background) == null)
            return BadRequest();
        _prefs.SetBackground(Admin.SteamId, background);
        TempData["Sent"] = T("Profile background saved.");
        return RedirectToPage();
    }

    public string? Avatar { get; private set; }

    // Their Discord username, shown on their profile card (and to staff on their player page). Empty removes it.
    public async Task<IActionResult> OnPostDiscordAsync(string? discord, bool remove = false)
    {
        discord = remove ? "" : (discord ?? "").Trim().TrimStart('@');   // Remove: the button beside Save, once one is set
        if (discord.Length > 0 && !UserPrefs.IsDiscordName(discord))
        {
            await LoadAsync();
            Fail("A Discord username is 2 to 32 letters, digits, dots or _.");
            return Page();
        }
        _prefs.SetDiscord(Admin.SteamId, discord);
        TempData["Sent"] = discord.Length > 0 ? F("Discord set to {0}.", discord) : T("Discord removed.");
        return RedirectToPage();
    }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        await LoadSignInsAsync();
        // After a sent appeal or report (post, then redirect, so a reload doesn't send it twice)
        if (TempData["Sent"] is string sent)
            Done(sent);
    }

    public async Task<IActionResult> OnPostAppealAsync(string? text)
    {
        if (!FeatureOn("appeals"))
            return NotFound();
        await LoadAsync(AgentConnection.AnswerWait);   // Whether they're banned, and where: worth the whole wait
        AppealText = text = (text ?? "").Trim();
        if (!Banned)
            Fail("You have no active ban to appeal.");
        else if (text.Length is < 10 or > Tickets.MaxText)
        {
            Fail(N(Tickets.MaxText, "Say why, in 10 to {0} character.", "Say why, in 10 to {0} characters."));
            AppealWrong = true;
        }
        else if (_tickets.Add(new Tickets.Ticket { Kind = "appeal", SteamId = Admin.SteamId, Name = Admin.Name, TargetSteamId = Admin.SteamId, TargetName = Admin.Name, Text = text, Servers = Issuers() }) is string refused)
            Fail(refused);
        else
        {
            Done("Appeal sent. You'll see staff's answer here.");
            _audit.Write(Admin.Audit, "appeal sent", null, true, "");
            _discord.Ticket("New ban appeal", Admin.Name, Admin.SteamId, text);
            TempData["Sent"] = Message;
            return RedirectToPage(null, null, null, "tickets");
        }
        Mine = _tickets.By(Admin.SteamId).Where(t => t.SteamId == Admin.SteamId).ToList();
        return Page();
    }

    // The writer's reply on their own open appeal or report: kept as a comment staff see on the ticket's page
    public async Task<IActionResult> OnPostReplyAsync(string? id, string? text)
    {
        text = (text ?? "").Trim();
        Reply = (id ?? "", text);
        Tickets.Ticket? ticket = _tickets.Find(id ?? "");
        if (ticket == null || ticket.SteamId != Admin.SteamId)
            return NotFound();
        if (ticket.Status != "OPEN")
            Fail("It's been answered, so it takes no more replies.");
        else if (text.Length is < 2 or > Tickets.MaxComment)
            Fail(N(Tickets.MaxComment, "A comment is 2 to {0} character.", "A comment is 2 to {0} characters."));
        else if (!_tickets.AddComment(ticket.Id, new Tickets.Comment(Admin.Name, Admin.SteamId, DateTimeOffset.UtcNow, text, true)))
            Fail("It has too many replies already.");
        else
        {
            _audit.Write(Admin.Audit, $"{ticket.Kind} reply", null, true, ticket.Id);
            _discord.Ticket(ticket.Kind == "appeal" ? "Reply on a ban appeal" : "Reply on a report", Admin.Name, Admin.SteamId, text);
            TempData["Sent"] = "Reply sent.";
            return RedirectToPage(null, null, null, "tickets");
        }
        await LoadAsync();
        Mine = _tickets.By(Admin.SteamId).Where(t => t.SteamId == Admin.SteamId).ToList();
        return Page();
    }

    // The servers that issued their active bans, whose staff answer the appeal (Tickets.Issuers). A server that isn't
    // reporting now isn't matched: with none matched, all staff with the appeals flag see it, as before 2.7.0.
    private List<string> Issuers()
    {
        var registry = HttpContext.RequestServices.GetRequiredService<AgentRegistry>();
        var bans = Sections.Where(s => s.Label == "Bans").SelectMany(s => s.Result.Data?.Rows ?? new());
        var keys = _store.Current.Servers.Select(s => (s.Name, registry.Find(s.Name)?.Status?.Data?.FirstOrDefault(d => d.Id == "simpleadmin")?.ServerKey));
        return Tickets.Issuers(bans, keys);
    }

    protected override async Task<IActionResult?> NotSavedAsync(string problem)
    {
        if (Sections.Count == 0 && Servers.Count == 0)   // An appeal has read them by now
            await LoadAsync();
        Fail(problem);
        return Page();
    }

    private void Fail(string message) { Message = message; MessageOk = false; }
    private void Done(string message) { Message = message; MessageOk = true; }

    // Everything is asked for at once, and the page waits for it that long in all: what a server is late with is left out,
    // and their records say that it didn't answer
    private async Task LoadAsync(TimeSpan? wait = null)
    {
        Task limit = Task.Delay(wait ?? Waiting.Page);
        var records = Lists.Where(l => _data.Offers(l.Source, l.List)).Select(l => (l.Label, Result: _data.OwnAsync(l.Source, l.List, Admin.SteamId))).ToList();
        var names = _store.Current.Servers.Where(s => Admin.CanUse(s.Name)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => s.Name).ToList();
        var asked = AccessForAll(names);
        var vips = _vips.OfAsync(Admin);
        var rank = _ranks.OfAsync(Admin.SteamId);
        var completed = _ranks.CompletedAsync(Admin.SteamId);
        var missions = _ranks.MissionsAsync(Admin.SteamId);
        var stats = _ranks.StatsAsync(Admin.SteamId);
        var achievements = _ranks.AchievementsAsync(Admin.SteamId);
        var avatar = HttpContext.RequestServices.GetRequiredService<SteamProfile>().AvatarAsync(Admin.SteamId);
        foreach (var (label, result) in records)
            Sections.Add((label, await result.Within(limit) ?? new CommandResult(false, T("The server isn't answering. Try again in a moment."))));
        Banned = Sections.Any(s => s.Label == "Bans" && s.Result.Data?.Rows.Any(InForce) == true);
        var rights = await asked;   // It has a wait of its own (Access)
        Servers.AddRange(names.Select(name => (name, rights[name])));
        MyVips = await vips.Within(limit) ?? new();
        MyRank = await rank.Within(limit);
        if (MyRank != null)
            Completed = await completed.Within(limit) ?? new();
        if (MyRank is { HasMissions: true })
            MyMissions = await missions.Within(limit) ?? new();
        MyStats = await stats.Within(limit);
        MyAchievements = await achievements.Within(limit) ?? new();
        Avatar = await avatar.Within(limit);
        Mine = _tickets.By(Admin.SteamId).Where(t => t.SteamId == Admin.SteamId).ToList();
        if (_history.Player(Admin.SteamId) is { } me)
        {
            Played = _history.Seconds(me);
            PlayedThisWeek = _history.WeekSeconds(me);
            Country = me.Country;
        }
        Numbers = await ProfileNumbers.LoadAsync(HttpContext.RequestServices, Admin.SteamId, MyStats, null, (Played, PlayedThisWeek), limit);   // The rank has its own bar, under Missions
    }

    // The headline numbers, as on their public profile, each with its place on this site's board
    public ProfileNumbers Numbers { get; private set; } = new();
}
