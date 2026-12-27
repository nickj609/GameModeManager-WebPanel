using GmmPanel.Agents;
using GmmPanel.Data;

namespace GmmPanel.Pages;

// How rare an achievement is, as Steam's and Leetify's show it: the share of ranked players who have it (K4's count of
// players with each, over everyone on the Ranks board). Both reads are cached, so a page with a list of them asks once
public sealed class Rarity
{
    private readonly Dictionary<string, int> _players;
    private readonly int _total;

    private Rarity(Dictionary<string, int> players, int total)
    {
        _players = players;
        _total = total;
    }

    public static readonly Rarity None = new(new(), 0);

    public static async Task<Rarity> LoadAsync(Ranks ranks)
    {
        if (!ranks.HasAchievements)
            return None;
        // The page can do without: a server that's late leaves it out
        Task limit = Task.Delay(Waiting.Extras);
        var asked = ranks.AllAchievementsAsync();
        var board = ranks.Ready ? ranks.BoardAsync("ranks", "", 1) : null;
        var all = await asked.Within(limit) ?? new();
        int total = board != null ? (await board.Within(limit))?.Data?.Total ?? 0 : 0;
        return new(all.GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First().Players), total);
    }

    // How many have it, from everyone's list when this one is a player's own (which has no count)
    public int Players(Ranks.Achievement achievement) =>
        achievement.Players > 0 || !_players.TryGetValue(achievement.Name, out int players) ? achievement.Players : players;

    // "12% of players" (0.4%, at least 0.1% while anyone has it), or null when there's no board to count against
    public string? Text(Ranks.Achievement achievement) => Text(Players(achievement), _total);

    public static string? Text(int players, int total)
    {
        if (total <= 0)
            return null;
        double share = Math.Clamp(100.0 * players / total, 0, 100);
        if (players > 0)
            share = Math.Max(share, 0.1);
        return Lang.F("{0}% of players", Lang.Num(share, share >= 10 || share == 0 ? "0" : "0.#"));
    }
}
