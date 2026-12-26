using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace GmmPanel.BrowserTests;

// Staff's lists on Moderate: what a search, a filter, a server or a time range narrowed stays narrowed on the next page and
// in another order. Each value is sent once: twice, the server read "all,all"
[Collection(PanelCollection.Name)]
public class ListTests(PanelHost panel)
{
    [Fact]
    public async Task Next_opens_page_2_of_a_filtered_list()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/moderate#bans", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator list = page.Locator("#list-bans");
        await ListedAsync(page, "bans", () => page.Locator("[data-pane=bans] select[name=filter]").SelectOptionAsync("all"));
        await Expect(list.Locator(".pager-count")).ToContainTextAsync("Page 1 of 3");

        string sent = await ListedAsync(page, "bans", () => list.Locator("#next-simpleadmin-bans").ClickAsync());

        await Expect(list.Locator(".pager-count")).ToContainTextAsync("Page 2 of 3");
        await Expect(list.Locator("tbody tr")).ToHaveCountAsync(25);
        Once(sent, "filter", "all");
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Sorting_keeps_the_search_and_the_server()
    {
        IPage page = await panel.OpenAsync();
        await page.GotoAsync("/moderate#seen", new() { WaitUntil = WaitUntilState.NetworkIdle });
        ILocator list = page.Locator("#list-seen");
        string name = (await list.Locator("tbody .player-name").First.InnerTextAsync()).Trim();
        await ListedAsync(page, "seen", () => page.Locator("[data-pane=seen] select[name=srv]").SelectOptionAsync("Production"));
        await ListedAsync(page, "seen", () => page.Locator("[data-pane=seen] input[name=search]").FillAsync(name[..3]));

        string sent = await ListedAsync(page, "seen", () => list.Locator("#sort-panel-seen-name").ClickAsync());

        await Expect(list.Locator("th.col-key-name")).ToHaveAttributeAsync("aria-sort", "ascending");
        await Expect(list.Locator(".empty")).ToHaveCountAsync(0);
        Once(sent, "search", name[..3]);
        Once(sent, "srv", "Production");
        await page.Context.CloseAsync();
    }

    // More lines than a page holds, from a server of their own
    [Fact]
    public async Task Older_keeps_the_time_range_and_the_search()
    {
        const string name = "Chatty";
        string token = await panel.AddServerAsync(name);
        try
        {
            IPage page = await panel.OpenAsync();
            for (int i = 0; i < 20 && (await page.APIRequest.GetAsync($"/servers/{name}")).Status == 404; i++)
                await Task.Delay(500);
            await ChatAsync(name, token, 30);
            await page.GotoAsync("/moderate#chat", new() { WaitUntil = WaitUntilState.NetworkIdle });
            ILocator list = page.Locator("#list-chat");
            await ListedAsync(page, "chat", () => page.Locator("[data-pane=chat] input[name=search]").FillAsync("Example line"));
            await ListedAsync(page, "chat", () => page.Locator("[data-pane=chat] select[name=range]").SelectOptionAsync("hour"));
            await Expect(list.Locator(".pager-count")).ToContainTextAsync("30 in all");

            string sent = await ListedAsync(page, "chat", () => list.Locator("#older-panel-chat").ClickAsync());

            await Expect(list.Locator(".pager-count")).ToContainTextAsync("30 in all");
            await Expect(list.Locator("tbody tr")).ToHaveCountAsync(5);
            Once(sent, "range", "hour");
            Once(sent, "search", "Example line");
            await page.Context.CloseAsync();
        }
        finally
        {
            await panel.RemoveServerAsync(name);
        }
    }

    // What the list was asked with, once its answer is drawn
    private static async Task<string> ListedAsync(IPage page, string list, Func<Task> act)
    {
        IResponse answer = await page.RunAndWaitForResponseAsync(act, r => r.Url.Contains("handler=List") && r.Url.Contains("list=" + list));
        await answer.FinishedAsync();
        await page.WaitForFunctionAsync("id => { const list = document.getElementById(id); return !list.matches('.list-busy, .htmx-swapping, .htmx-settling') && !list.querySelector('.htmx-request'); }", "list-" + list);
        return new Uri(answer.Url).Query;
    }

    private static void Once(string query, string key, string value) =>
        Assert.Equal([value], query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2)).Where(pair => pair[0] == key).Select(pair => Uri.UnescapeDataString(pair[1].Replace('+', ' '))));

    // A game server that says hello and then these lines, one player's
    private async Task ChatAsync(string name, string token, int lines)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        await socket.ConnectAsync(new Uri(panel.BaseUrl.Replace("http://", "ws://") + "/agent"), default);
        Task Send(object message) => socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, default);
        await Send(new { type = "hello", protocol = 1, server = name, gmmVersion = "2.7.0", cssVersion = "1.0.378" });
        await socket.ReceiveAsync(new byte[8192], default);
        for (int i = 0; i < lines; i++)
            await Send(new { type = "chat", steamId = "76561198000000021", name = "Example player", team = "CT", text = $"Example line {i}", at = DateTimeOffset.UtcNow });
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, default);
    }
}
