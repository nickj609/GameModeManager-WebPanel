using System.Text;

namespace GmmPanel.Pages;

// A player's picture when Steam has none: their first letter, on one of 8 tones picked by their SteamID, so a list of them
// isn't a column of identical tiles (as Discord and Google do it). A name that's only digits (a SteamID shown as the name)
// gets a "?". The tones are site.css's .tone-0 to .tone-7, each dark enough for a white letter in both themes; panel.js picks
// the same one for the Details pop-up (the last three digits, as 1000 is a multiple of 8)
public static class Avatar
{
    public const int Tones = 8;

    // The first letter or digit, as a capital, skipping a clan tag's brackets and symbols; "?" when there's none or the name is all digits
    public static string Letter(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.All(c => char.IsAsciiDigit(c) || char.IsWhiteSpace(c)))
            return "?";
        foreach (Rune rune in name.EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune))
                return Rune.ToUpperInvariant(rune).ToString();
        return "?";
    }

    // For data-face on a player's picture: the letter and tone of the tile that takes its place when it doesn't load (panel.js)
    public static string Face(string? name, string? steamId) => (Letter(name) + " " + Tone(steamId)).TrimEnd();

    // The tone's class for a SteamID64 ("tone-5"), or nothing for anything else (the accent's tile)
    public static string Tone(string? steamId) =>
        steamId is { Length: 17 } id && id.All(char.IsAsciiDigit) ? "tone-" + int.Parse(id.AsSpan(14), System.Globalization.CultureInfo.InvariantCulture) % Tones : "";
}
