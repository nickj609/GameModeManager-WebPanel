using System.Globalization;
using GmmPanel.Agents;
using GmmPanel.Data;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// The headline numbers on both profiles: K4-System's (K/D, headshots, rounds won, kills, MVPs), then the hours on our servers,
// each with where it puts the player on this site's board for it ("Top 12% here", the place on hover), as Leetify labels a
// number, with no rating made up from them. Only boards this panel has count: K4's K/D and HS% need GameModeManager 2.7.0,
// play time can be off, and a hidden profile is on no board, so it gets no benchmark. A number that's nothing yet is "—"
public sealed class ProfileNumbers
{
    public const string None = "—";

    // A place on a board of Total players, linked to it
    public sealed record Bench(int Place, int Total, string? Href)
    {
        public string? Medal => Format.Medal(Place);
        // The top 3 by their place, in their medal's colour; the better half of a board of 10 or more by its share; else the place
        public string Text => Place <= 3 ? "#" + Num(Place)
            : Total >= 10 && Place * 2 <= Total ? F("Top {0} here", Percent(Math.Max(1, Math.Ceiling(Place * 100.0 / Total))))
            : Title;
        public string Title => F("#{0} of {1}", Num(Place), Num(Total));
    }

    public sealed record Cell(string Label, string Value, string? Tone = null, Bench? Bench = null, string? Hint = null, bool OnlyYou = false);

    public List<Cell> Cells { get; } = new();
    public Bench? Rank { get; private set; }   // Where their rank points put them, beside the rank
    public bool WeekShown { get; private set; }   // This week is a cell (without K4-System's numbers; beside them, the activity says it)

    // stats: K4's numbers, if they show; standing: their rank; time: their seconds all time and this week, if those show.
    // limit: how long the page waits for the boards in all (Waiting), a late one's place is left out.
    // hidden: which of those only the player sees (their own page), each marked
    public static async Task<ProfileNumbers> LoadAsync(IServiceProvider services, string steamId, Ranks.Stats? stats, Ranks.Standing? standing,
        (long Played, long Week)? time, Task limit, (bool Ranks, bool Time) hidden = default)
    {
        var ranks = services.GetRequiredService<Ranks>();
        var history = services.GetRequiredService<History>();
        var prefs = services.GetRequiredService<UserPrefs>();
        var site = services.GetRequiredService<PanelStore>().Current;
        string? board = SitePages.On(site, SitePages.Find("stats")) ? SitePages.Href(site, "stats") : null;
        string? Link(string show) => board == null ? null : $"{board}?show={show}&q={steamId}";
        bool ranked = !prefs.IsHidden(steamId);   // Boards leave hidden profiles off

        // K4's boards, asked at once (each read is kept a minute): their row, by SteamID, for the place, and the first page for how many
        async Task<Bench?> K4(string list, string show)
        {
            var mine = ranks.BoardAsync(list, steamId, 1);
            var all = ranks.BoardAsync(list, "", 1);
            var row = (await mine.Within(limit))?.Data?.Rows.FirstOrDefault(r => r.GetValueOrDefault("steamid") == steamId);
            int total = (await all.Within(limit))?.Data?.Listed ?? 0;
            return row != null && int.TryParse(row.GetValueOrDefault("place"), NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int place) && place > 0 && place <= total
                ? new Bench(place, total, Link(show)) : null;
        }
        Task<Bench?> Nothing() => Task.FromResult<Bench?>(null);
        bool k4 = ranked && stats != null;
        var kd = k4 && stats!.Kd != null && ranks.HasRates ? K4("kdboard", "kd") : Nothing();
        var hs = k4 && stats!.Hs != null && ranks.HasRates ? K4("hsboard", "hs") : Nothing();
        var kills = k4 && stats!.Kills > 0 && ranks.HasStats ? K4("statboard", "kills") : Nothing();
        var rank = ranked && standing != null && ranks.Ready ? RankAsync() : Nothing();
        async Task<Bench?> RankAsync()
        {
            int total = (await ranks.BoardAsync("ranks", "", 1).Within(limit))?.Data?.Listed ?? 0;
            return int.TryParse(standing!.Place, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int place) && place > 0 && place <= total
                ? new Bench(place, total, Link("ranks")) : null;
        }
        await Task.WhenAll(kd, hs, kills, rank);

        // The play-time boards (Stats), while they're on
        bool playBoards = ranked && Features.On(site, "playtime");
        Bench? Played(bool week) => playBoards && history.Place(steamId, week, prefs.IsHidden) is int place
            && history.BoardPage(week ? "week" : "played", "", 1, 1, prefs.IsHidden) is { } page && place <= page.Total
            ? new Bench(place, page.Total, Link(week ? "week" : "played")) : null;

        var numbers = new ProfileNumbers { Rank = await rank };
        if (stats != null)
        {
            var c = Numbers;
            numbers.Cells.Add(new(T("K/D"), stats.Kd?.ToString("0.00", c) ?? None, Ranks.Stats.KdClass(stats.Kd), await kd, OnlyYou: hidden.Ranks));
            numbers.Cells.Add(new(T("Headshots"), stats.Hs is { } share ? Percent(share) : None, Ranks.Stats.HsClass(stats.Hs), await hs, OnlyYou: hidden.Ranks));
            numbers.Cells.Add(new(T("Rounds won"), stats.Wins is { } wins ? Percent(wins) : None, Ranks.Stats.WinClass(stats.Wins), OnlyYou: hidden.Ranks));
            numbers.Cells.Add(new(T("Kills"), stats.Kills > 0 ? Num(stats.Kills) : None, Bench: await kills, OnlyYou: hidden.Ranks));
            numbers.Cells.Add(new(T("MVPs"), stats.Mvps > 0 ? Num(stats.Mvps) : None, OnlyYou: hidden.Ranks));
        }
        if (time is { } t)
        {
            numbers.Cells.Add(new(T("Hours played"), HoursOf(t.Played), Bench: t.Played > 0 ? Played(false) : null, Hint: T("Hours played on our servers."), OnlyYou: hidden.Time));
            numbers.WeekShown = stats == null;
            if (numbers.WeekShown)
                numbers.Cells.Add(new(T("Hours this week"), HoursOf(t.Week), Bench: t.Week > 0 ? Played(true) : null, Hint: T("Since Monday"), OnlyYou: hidden.Time));
        }
        return numbers;
    }

    // Hours as a number, as game profiles count them: "2.5" under 10, "76", "1,234"; nothing yet is "—"
    private static string HoursOf(long seconds) => seconds <= 0 ? None
        : seconds < 36000 ? Num(Math.Max(0.1, seconds / 3600.0), "0.#") : Num(seconds / 3600);
}
