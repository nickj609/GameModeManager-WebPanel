using System.Net;
using System.Net.Http.Headers;
using GmmPanel.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GmmPanel.Tests;

// Posts to Discord's webhook: one at a time with a pause between, waiting when Discord says so, and never lost for a post
// that failed before them (Discord's send loop). Nothing leaves this machine: the answers are the test's
public sealed class DiscordPostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTime _time = new();
    private readonly Answering _answers = new();
    private readonly Lines _log = new();
    private readonly Discord _discord;

    public DiscordPostTests()
    {
        _discord = new Discord(new PanelStore(_dir), new HttpClient(_answers), new Typed(_log), new ServiceCollection().BuildServiceProvider(), _time);
        _discord.Save(new Discord.DiscordSettings { Url = "https://discord.com/api/webhooks/1/x" });
    }

    public void Dispose() => TestFolder.Delete(_dir);

    private sealed class Typed(Lines log) : ILogger<Discord>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> text) => log.Log(level, id, state, error, text);
    }

    // Discord: each post is answered by the next of Next, then with 204
    private sealed class Answering : HttpMessageHandler
    {
        public Queue<Func<HttpResponseMessage>> Next { get; } = new();
        public List<string> Posts { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            string body = await request.Content!.ReadAsStringAsync(stop);
            lock (Posts)
            {
                Posts.Add(body);
                return Next.TryDequeue(out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NoContent);
            }
        }

        public int Count { get { lock (Posts) return Posts.Count; } }
    }

    // A report posted, by its text
    private void Report(string text) => _discord.Ticket("New report", "Example", "76561198000000003", text);

    private async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task PostsGoOneByOne()
    {
        Report("first");
        Report("second");
        await UntilAsync(() => _answers.Count == 1 && _time.Waiting == 1);
        Assert.Contains("first", _answers.Posts[0]);
        _time.Advance(TimeSpan.FromSeconds(1.9));
        Assert.Equal(1, _answers.Count);
        _time.Advance(TimeSpan.FromSeconds(0.2));
        await UntilAsync(() => _answers.Count == 2);
        Assert.Contains("second", _answers.Posts[1]);
    }

    // The panel stops: what's still waiting goes at once, not a post every 2 seconds
    [Fact]
    public async Task WhatWaitsIsSentWhenThePanelStops()
    {
        foreach (string text in new[] { "first", "second", "third" })
            Report(text);
        await UntilAsync(() => _answers.Count == 1 && _time.Waiting == 1);
        await _discord.DisposeAsync();
        Assert.Equal(3, _answers.Count);
        Assert.Contains("third", _answers.Posts[2]);
        Report("after");   // Nothing breaks, and nothing goes
        Assert.Equal(3, _answers.Count);
    }

    // 429: the same post again once the time Discord asked for has passed; after 3 tries it's given up, and the next one goes
    [Fact]
    public async Task ItWaitsWhenDiscordSaysSo()
    {
        for (int i = 0; i < 4; i++)
            _answers.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)) } });
        Report("first");
        for (int sent = 1; sent <= 3; sent++)
        {
            await UntilAsync(() => _answers.Count == sent && _time.Waiting == 1);
            _time.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(sent, _answers.Count);
            _time.Advance(TimeSpan.FromMilliseconds(250));   // The panel adds a quarter second
        }
        await UntilAsync(() => _time.Waiting == 1);   // The pause before the next
        Assert.All(_answers.Posts, p => Assert.Contains("first", p));
        Assert.Equal(3, _answers.Count);
        Report("second");
        _time.Advance(TimeSpan.FromSeconds(2));
        await UntilAsync(() => _answers.Count == 4 && _time.Waiting == 1);
        _time.Advance(TimeSpan.FromSeconds(31));
        await UntilAsync(() => _answers.Count == 5);
        Assert.Contains("second", _answers.Posts[4]);
    }

    // A card Discord refuses goes as plain text; one that can't be sent at all is logged, and the next still goes
    [Fact]
    public async Task ARefusedCardGoesAsTextAndAFailureStopsNothing()
    {
        _answers.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("no") });
        _answers.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NoContent));
        _answers.Next.Enqueue(() => throw new HttpRequestException("no route"));
        foreach (string text in new[] { "first", "second", "third" })
            Report(text);
        await UntilAsync(() => _answers.Count == 2 && _time.Waiting == 1);
        Assert.Contains("\"components\"", _answers.Posts[0]);
        Assert.Contains("\"content\":\"**New report**", _answers.Posts[1]);
        _time.Advance(TimeSpan.FromSeconds(2));
        await UntilAsync(() => _answers.Count == 3 && _time.Waiting == 1);
        _time.Advance(TimeSpan.FromSeconds(2));
        await UntilAsync(() => _answers.Count == 4);
        Assert.Contains("third", _answers.Posts[3]);
        lock (_log.All)
            Assert.Contains(_log.All, line => line.Contains("no route"));
    }
}
