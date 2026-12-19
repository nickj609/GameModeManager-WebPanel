using GmmPanel.Agents;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// K4-System's missions, for everyone: what a day and a week of them pays, the signed-in player's own, every mission it can
// hand out, and who finished the most (the board, searched and paged like Stats'). Under Ranks & missions (Site settings,
// Features). Nothing written.
public class MissionsModel : PublicListModel
{
    private readonly Ranks _ranks;
    private readonly Data.UserPrefs _prefs;

    public MissionsModel(PublicData data, Ranks ranks, Data.UserPrefs prefs) : base(data)
    {
        _ranks = ranks;
        _prefs = prefs;
    }

    public override (string Id, string Source, string List, string Label)[] Lists { get; } = { ("missions", Ranks.Source, "top", "Most missions") };
    public override string Path => "/missions";
    public override string PageId => "missions";
    public override string Heading => "Missions";
    public override string Note => "Missions completed in the last 2 weeks.";
    public override bool Offered((string Id, string Source, string List, string Label) list) => _ranks.HasTop;

    public List<Ranks.Mission> Pool { get; private set; } = new();
    public Ranks.Standing? MyRank { get; private set; }
    public List<Ranks.Mission>? MyMissions { get; private set; }   // Null: not signed in, or no missions to show
    public bool Ready => _ranks.Ready;                              // A server can show them
    public List<Ranks.Achievement> Achievements { get; private set; } = new();   // Every one, with the viewer's progress when signed in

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

    protected override IActionResult? Instead() => _ranks.On ? null : NotFound();

    protected override async Task<CommandResult?> OwnListAsync(string search, int page) => _ranks.HasTop
        ? WithoutHidden(await _ranks.BoardAsync("top", search, page), _prefs)
        : new CommandResult(false, "");

    // Their own row on the board, unless they hide their profile
    protected override async Task<Dictionary<string, string?>?> MineAsync(string steamId) =>
        _prefs.IsHidden(steamId) ? null : RowOf((await _ranks.BoardAsync("top", steamId, 1)).Data, steamId);

    protected override async Task LoadPageAsync()
    {
        Pool = await _ranks.PoolAsync();
        if (Viewer != null && (MyRank = await _ranks.OfAsync(Viewer.SteamId)) is { HasMissions: true })
            MyMissions = await _ranks.MissionsAsync(Viewer.SteamId);
        // Theirs when they have any (everyone's count isn't in it), else everyone's
        if (Viewer != null && await _ranks.AchievementsAsync(Viewer.SteamId) is { Count: > 0 } mine)
            Achievements = mine;
        else
            Achievements = await _ranks.AllAchievementsAsync();
    }
}
