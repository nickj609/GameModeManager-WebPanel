using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Hosting;

namespace GmmPanel.Tests;

// What a page left open asks for by itself, and what a page asks the internet for
[Collection(AloneCollection.Name)]
public sealed partial class RefreshTests(PanelApp app) : IClassFixture<PanelApp>
{
    [GeneratedRegex("""<input type="hidden" name="rev" value="([0-9a-f]{16})">""")]
    private static partial Regex Revision();

    private void Players(int count)
    {
        ServerView alpha = app.Get<AgentRegistry>().Find("Alpha")!;
        using JsonDocument status = JsonDocument.Parse($$"""{"players":{{count}},"maxPlayers":10,"map":{"name":"de_dust2","label":"Dust II"},"roster":[]}""");
        alpha.SetStatus(status.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, status.RootElement);
    }

    // Home's list and the dashboard's cards and numbers: asked for every 10 s by every open tab, sent when something changed
    [Theory]
    [InlineData("/", "/?q=&mode=&p=1&handler=List", null)]
    [InlineData("/", "/?q=&mode=&p=1&handler=List", PanelApp.Owner)]
    [InlineData("/overview", "/overview?handler=Live", PanelApp.Owner)]
    [InlineData("/overview", "/overview?handler=Counts", PanelApp.Owner)]
    [InlineData("/tasks", "/overview?handler=Side&server=Alpha", PanelApp.Owner)]
    public async Task ARefreshIsSentOnlyWhenSomethingChanged(string page, string refresh, string? who)
    {
        PanelApp.Person person = app.As(who);
        string shown = await person.ReadAsync(page);
        Assert.Contains($"hx-get=\"{refresh}\" hx-trigger=\"every 10s\" hx-swap=\"innerHTML\" hx-include=\"find [name=rev]\"", shown);
        Assert.Contains("""<input type="hidden" name="rev" value="">""", shown);

        Players(3);
        string first = await person.ReadAsync(refresh + "&rev=");
        string revision = Revision().Match(first).Groups[1].Value;
        HttpResponseMessage same = await person.GetAsync($"{refresh}&rev={revision}");
        Assert.Equal((HttpStatusCode.NoContent, ""), (same.StatusCode, await same.Content.ReadAsStringAsync()));

        Players(4);
        HttpResponseMessage changed = await person.GetAsync($"{refresh}&rev={revision}");
        Assert.Equal((HttpStatusCode.OK, "text/html"), (changed.StatusCode, changed.Content.Headers.ContentType?.MediaType));
        Assert.NotEqual(revision, Revision().Match(await changed.Content.ReadAsStringAsync()).Groups[1].Value);
    }

    // GitHub, answering as told and counting how often it's asked
    private sealed class GitHub : HttpMessageHandler
    {
        public Func<Task<HttpResponseMessage>> Answer { get; set; } = Release;
        public int Asked;

        public static Task<HttpResponseMessage> Release() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v9.8.7","html_url":"https://example.gg/release"}""")
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Asked);
            return Answer();
        }
    }

    // Site settings says which release is the newest: a network without GitHub must not make each of its pages wait
    [Fact]
    public async Task TheReleaseCheckNeverHoldsAPageUp()
    {
        var time = new FakeTime();
        var github = new GitHub();
        PanelStatus Page() => new(new HttpClient(github), app.Get<PanelStore>(), app.Get<IWebHostEnvironment>(), app.Get<Backup>(), app.Get<AuditLog>());
        TimeSpan wait = PanelStatus.PageWait;
        Assert.InRange(wait, TimeSpan.Zero, TimeSpan.FromSeconds(1.5));
        PanelStatus.Forget();
        (PanelStatus.Time, PanelStatus.PageWait) = (time, TimeSpan.FromMilliseconds(20));
        try
        {
            // It answers nothing: the pages go on without it, and all share the one question
            var late = new TaskCompletionSource<HttpResponseMessage>();
            github.Answer = () => late.Task;
            Assert.Null((await Page().LatestAsync()).Version);
            Assert.Null((await Page().LatestAsync()).Version);
            Assert.Equal(1, github.Asked);

            // It fails: not asked again for 10 minutes
            late.SetResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            await Until(async () => { await Page().LatestAsync(); return PanelStatus.Waiting == false; });
            github.Answer = GitHub.Release;
            Assert.Null((await Page().LatestAsync()).Version);
            time.Advance(TimeSpan.FromMinutes(9));
            Assert.Null((await Page().LatestAsync()).Version);
            Assert.Equal(1, github.Asked);

            PanelStatus.PageWait = TimeSpan.FromSeconds(5);   // Ends as soon as the answer's there
            time.Advance(TimeSpan.FromMinutes(2));
            Assert.Equal(("9.8.7", "https://example.gg/release"), await Page().LatestAsync());
            // Known for 6 hours, and still when GitHub can't be asked after them
            time.Advance(TimeSpan.FromHours(5));
            Assert.Equal("9.8.7", (await Page().LatestAsync()).Version);
            Assert.Equal(2, github.Asked);
            github.Answer = () => throw new HttpRequestException();
            time.Advance(TimeSpan.FromHours(2));
            Assert.Equal("9.8.7", (await Page().LatestAsync()).Version);
            Assert.Equal(3, github.Asked);
        }
        finally
        {
            (PanelStatus.Time, PanelStatus.PageWait) = (TimeProvider.System, wait);
            PanelStatus.Forget();
        }
    }

    private static async Task Until(Func<Task<bool>> done)
    {
        for (int i = 0; i < 100 && !await done(); i++)
            await Task.Delay(10);
        Assert.True(await done());
    }
}
