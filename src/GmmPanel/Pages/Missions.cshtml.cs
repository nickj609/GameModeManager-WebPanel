using GmmPanel.Agents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// K4-System's missions, for everyone, in two tabs: Missions (what a day and a week of them pays, the signed-in player's own
// and every mission it can hand out) and Achievements (each one, with the viewer's progress when signed in). Who finished
// the most is a board on Stats. Under Ranks & missions (Site settings, Features). Nothing written.
[EnableRateLimiting("public")]
public class MissionsModel : PanelPage
{
    private readonly Ranks _ranks;

    public MissionsModel(Ranks ranks)
    {
        _ranks = ranks;
    }

    // The tab: "achievements", else Missions
    [BindProperty(SupportsGet = true)]
    public string? Show { get; set; }

    public bool HasAchievements => _ranks.HasAchievements;            // K4's achievements module is on: the page has tabs
    public bool ShowsAchievements => HasAchievements && Show == "achievements";
    public bool HasBoard => _ranks.HasTop;                            // Stats has the Missions board

    public List<Ranks.Mission> Pool { get; private set; } = new();
    public Ranks.Standing? MyRank { get; private set; }
    public List<Ranks.Mission>? MyMissions { get; private set; }   // Null: not signed in, or no missions to show
    public bool Ready => _ranks.Ready;                              // A server can show them
    public List<Ranks.Achievement> Achievements { get; private set; } = new();   // Every one, with the viewer's progress when signed in

    // No server answered in time, so nothing here says there are none: for their own missions, and for the rest of the page
    public bool MineLate { get; private set; }
    public bool Late { get; private set; }

    // Daily ones are three a day (easy, medium, hard), plus one a week
    public static readonly string[] Levels = { "easy", "medium", "hard", "weekly" };
    public DateTimeOffset? NextDay => Pool.FirstOrDefault(m => !m.Weekly)?.Ends;
    public DateTimeOffset? NextWeek => Pool.FirstOrDefault(m => m.Weekly)?.Ends;

    // The most one level pays (K4 picks one mission of each a day, and one weekly), for the banner
    public int Best(string level) => Pool.Where(m => m.Difficulty == level).Select(m => m.Reward).DefaultIfEmpty().Max();
    public int BestCredits(string level) => Pool.Where(m => m.Difficulty == level).Select(m => m.Credits ?? 0).DefaultIfEmpty().Max();
    public int BestDay => Best("easy") + Best("medium") + Best("hard");
    public int BestDayCredits => BestCredits("easy") + BestCredits("medium") + BestCredits("hard");

    // Whether these points would take the player to their next rank
    public bool Reaches(int points) => MyRank is { Next: not null, ToGo: { } toGo }
        && int.TryParse(toGo, System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out int needed) && points >= needed;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!_ranks.On)
            return NotFound();
        // A link to the board that was here (paged or searched): it's on Stats now
        if (Request.Query.ContainsKey("p") || Request.Query.ContainsKey("q"))
            return LocalRedirect("/stats?show=missions"
                + (int.TryParse(Request.Query["p"], out int page) && page > 1 ? $"&p={page}" : "")
                + (Request.Query["q"].ToString() is { Length: > 0 } search ? "&q=" + Uri.EscapeDataString(search) : ""));
        Task limit = Task.Delay(Waiting.Page);   // For all of it, asked at once
        if (ShowsAchievements)
        {
            // Theirs when they have any (everyone's count isn't in it), else everyone's
            var own = Viewer != null ? _ranks.AchievementsAsync(Viewer.SteamId) : null;
            var all = _ranks.AllAchievementsAsync();
            var found = own != null && await own.Within(limit) is { Count: > 0 } mine ? mine : await all.Within(limit);
            Late = found == null;
            Achievements = found ?? new();
            return Page();
        }
        var pool = _ranks.PoolAsync();
        if (Viewer != null)
        {
            var rank = _ranks.KnownAsync(Viewer.SteamId);
            var missions = _ranks.MissionsAsync(Viewer.SteamId);
            (MyRank, bool known) = await rank.Within(limit);
            MyMissions = MyRank is { HasMissions: true } ? await missions.Within(limit) : null;
            MineLate = Ready && (!known || MyRank is { HasMissions: true } && MyMissions == null);
        }
        var every = await pool.Within(limit);
        Late = every == null;
        Pool = every ?? new();
        return Page();
    }
}
