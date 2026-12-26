using System.Text.Json.Nodes;
using Microsoft.Playwright;

namespace GmmPanel.BrowserTests;

// The picture across the top of a server's page and of both profiles keeps to the banner's own height, whatever its shape: a
// square one once made the server page's banner taller than the screen. A small one shows whole in the middle, its sides
// fading into the blurred copy behind it
[Collection(PanelCollection.Name)]
public class BannerTests(PanelHost panel)
{
    [Theory]
    [InlineData(1366, 850)]
    [InlineData(390, 844)]
    public async Task A_banner_is_as_tall_with_any_picture(int width, int height)
    {
        string maps = Directory.CreateDirectory(Path.Combine(panel.DataDirectory, "maps")).FullName;
        string square = Path.Combine(maps, "de_dust2.jpg"), wide = Path.Combine(maps, "de_dust2.wide.jpg");
        try
        {
            await DrawAsync(wide, 1920, 1080);
            await DrawAsync(square, 512, 512);
            var tall = await MeasureAsync("/server/Production", null, width, height);
            File.Delete(wide);
            CheckSmall(await MeasureAsync("/server/Production", null, width, height), tall, width);

            // Profiles: the site's own banner
            string pictures = Directory.CreateDirectory(Path.Combine(panel.DataDirectory, "backgrounds")).FullName;
            foreach ((string path, string? who) in new[] { ("/u/" + PanelHost.Player, null), ("/profile", (string?)PanelHost.Player) })
            {
                await DrawAsync(Path.Combine(pictures, "banner-wide.jpg"), 1920, 1080);
                await DrawAsync(Path.Combine(pictures, "banner-square.jpg"), 512, 512);
                await SetBannerAsync("own:banner-wide.jpg");
                tall = await MeasureAsync(path, who, width, height, "banner-wide");
                await SetBannerAsync("own:banner-square.jpg");
                CheckSmall(await MeasureAsync(path, who, width, height, "banner-square"), tall, width);
            }
        }
        finally
        {
            await SetBannerAsync("");
            File.Delete(square);
            File.Delete(wide);
            foreach (string name in new[] { "banner-wide.jpg", "banner-square.jpg" })
                File.Delete(Path.Combine(panel.DataDirectory, "backgrounds", name));
        }
    }

    private sealed record Measured(double Height, double Left, double Right, double Width);

    // As tall as with a wide picture, and never the screen's; the picture is as wide as it's drawn, so its fading sides are
    // its own, and in the middle
    private static void CheckSmall(Measured small, Measured wide, int width)
    {
        Assert.InRange(wide.Height, 100, 300);
        Assert.Equal(wide.Height, small.Height, 1.0);
        if (width < 600)
            return;   // On a phone 512px fills the banner
        Assert.Equal(small.Height, small.Width, 4.0);   // A square, less the banner's line
        Assert.Equal(small.Left, small.Right, 1.0);
    }

    private async Task<Measured> MeasureAsync(string path, string? who, int width, int height, string picture = "de_dust2")
    {
        IPage page = await panel.OpenAsync(who, size: new() { Width = width, Height = height });
        await page.GotoAsync(path, new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.WaitForFunctionAsync("name => [...document.querySelectorAll(':is(.sv-banner, .pp-banner) > img')].some(i => i.src.includes(name) && i.naturalWidth > 0)", picture);
        double[] at = await page.EvaluateAsync<double[]>("""
            () => {
              const banner = document.querySelector('.sv-banner, .pp-banner').getBoundingClientRect(), img = document.querySelector(':is(.sv-banner, .pp-banner) > img:not(.banner-blur)').getBoundingClientRect();
              return [banner.height, img.left - banner.left, banner.right - img.right, img.width];
            }
            """);
        Assert.Equal(width, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
        await page.Context.CloseAsync();
        return new Measured(at[0], at[1], at[2], at[3]);
    }

    // A picture of that size, drawn by the browser
    private async Task DrawAsync(string file, int width, int height)
    {
        IPage page = await panel.OpenAsync(null);
        string data = await page.EvaluateAsync<string>("""
            ([w, h]) => {
              const canvas = document.createElement('canvas');
              [canvas.width, canvas.height] = [w, h];
              const pen = canvas.getContext('2d');
              pen.fillStyle = '#c9a26b';
              pen.fillRect(0, 0, w, h);
              return canvas.toDataURL('image/jpeg').split(',')[1];
            }
            """, new[] { width, height });
        await page.Context.CloseAsync();
        await File.WriteAllBytesAsync(file, Convert.FromBase64String(data));
    }

    // Site settings' banner for every profile; a running panel picks the file's change up
    private async Task SetBannerAsync(string id)
    {
        string settings = Path.Combine(panel.DataDirectory, "panel.json");
        JsonNode stored = JsonNode.Parse(await File.ReadAllTextAsync(settings))!;
        (stored["site"] ??= new JsonObject())["banner"] = id;
        await File.WriteAllTextAsync(settings, stored.ToJsonString());
        IPage page = await panel.OpenAsync(null);
        for (int tries = 0; tries < 40; tries++)
        {
            await page.GotoAsync("/u/" + PanelHost.Player);
            string? shown = await page.Locator(".pp-banner > img:not(.banner-blur)").CountAsync() == 0 ? "" : await page.Locator(".pp-banner > img:not(.banner-blur)").First.GetAttributeAsync("src");
            if (id.Length == 0 ? shown?.Contains("/media/") != true : shown?.Contains(id["own:".Length..]) == true)
                break;
            await Task.Delay(500);
        }
        await page.Context.CloseAsync();
    }
}
