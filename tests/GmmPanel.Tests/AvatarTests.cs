using System.Text.RegularExpressions;
using GmmPanel.Pages;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Tests;

// A player's Steam picture, and the letter tile that takes its place when it doesn't load (panel.js)
[Collection(AloneCollection.Name)]
public sealed partial class AvatarTests(PanelApp app) : IClassFixture<PanelApp>
{
    [Theory]
    [InlineData("Dev Player", "76561198000000003", "D tone-3")]
    [InlineData("[TAG] alice", "76561198000000014", "T tone-6")]
    [InlineData("76561198000000011", "76561198000000011", "? tone-3")]
    [InlineData(null, "76561198000000008", "? tone-0")]
    [InlineData("Élodie", null, "É")]
    public void ThePictureSaysItsTile(string? name, string? steamId, string face) => Assert.Equal(face, Avatar.Face(name, steamId));

    // Every picture of a player, wherever it's shown, has its tile's letter and the tone their SteamID has everywhere
    [Theory]
    [InlineData("/")]
    [InlineData("/profile")]
    [InlineData("/staff")]
    [InlineData("/server/Alpha")]
    [InlineData("/u/" + PanelApp.Player)]
    [InlineData("/players/" + PanelApp.Player)]
    [InlineData("/site")]
    public async Task EveryPictureHasItsTile(string path)
    {
        var cache = app.Get<IMemoryCache>();
        string[] people = [PanelApp.Owner, PanelApp.ModAlpha, PanelApp.AdminAlpha, PanelApp.Player, PanelApp.OnAlpha, PanelApp.OnBeta];
        foreach (string steamId in people)
            cache.Set("avatar:" + steamId, $"https://avatars.steamstatic.com/{steamId}_medium.jpg", new MemoryCacheEntryOptions { Size = 1 });
        try
        {
            string html = await app.As(PanelApp.Owner).ReadAsync(path);
            var pictures = Pictures().Matches(html);
            Assert.True(pictures.Count >= 3, $"{path} shows {pictures.Count}");   // The header has three of the viewer's own
            foreach (Match picture in pictures)
                Assert.Matches($"data-face=\"\\S+ {Avatar.Tone(picture.Groups[1].Value)}\"", picture.Value);
        }
        finally
        {
            foreach (string steamId in people)
                cache.Remove("avatar:" + steamId);
        }
    }

    [GeneratedRegex(@"<img[^>]*https://avatars\.steamstatic\.com/(\d{17})[^>]*>")]
    private static partial Regex Pictures();
}
