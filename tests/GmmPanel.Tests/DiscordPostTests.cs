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
        for (int i = 0; i < 4; i++)
            _answers.Next.Enqueue(() => throw new HttpRequestException("no route"));
        foreach (string text in new[] { "first", "second", "third" })
            Report(text);
        await UntilAsync(() => _answers.Count == 2 && _time.Waiting == 1);
        Assert.Contains("\"components\"", _answers.Posts[0]);
        Assert.Contains("\"content\":\"**New report**", _answers.Posts[1]);
        Assert.Null(_discord.LastFailure);
        _time.Advance(TimeSpan.FromSeconds(2));
        int tried = 3;
        foreach (int pause in new[] { 2, 8, 20 })   // The same post again, after longer each time
        {
            await UntilAsync(() => _answers.Count == tried && _time.Waiting == 1);
            _time.Advance(TimeSpan.FromSeconds(pause - 0.1));
            Assert.Equal(tried++, _answers.Count);
            _time.Advance(TimeSpan.FromSeconds(0.1));
        }
        await UntilAsync(() => _answers.Count == 6 && _discord.LastFailure != null && _time.Waiting == 1);
        Assert.All(_answers.Posts.Skip(2), p => Assert.Contains("second", p));
        Assert.Equal(new Discord.Failure(_time.GetUtcNow(), false), _discord.LastFailure);
        _time.Advance(TimeSpan.FromSeconds(2));
        await UntilAsync(() => _answers.Count == 7 && _discord.LastFailure == null);   // The next one went out: over
        Assert.Contains("third", _answers.Posts[6]);
        lock (_log.All)
        {
            Assert.Contains(_log.All, line => line.Contains("no route"));
            Assert.DoesNotContain(_log.All, line => line.Contains("webhooks/"));   // The address is a secret
        }
    }

    // Discord's own trouble, or a network that was away for a moment, costs no post
    [Fact]
    public async Task APostThatFailedGoesOutLater()
    {
        _answers.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        _answers.Next.Enqueue(() => throw new TaskCanceledException("timed out"));
        Report("first");
        await UntilAsync(() => _answers.Count == 1 && _time.Waiting == 1);
        _time.Advance(TimeSpan.FromSeconds(2));
        await UntilAsync(() => _answers.Count == 2 && _time.Waiting == 1);
        _time.Advance(TimeSpan.FromSeconds(8));
        await UntilAsync(() => _answers.Count == 3 && _time.Waiting == 1);
        Assert.All(_answers.Posts, p => Assert.Contains("first", p));
        Assert.Null(_discord.LastFailure);
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(3, _answers.Count);
    }

    // A post Discord didn't answer in time may be up all the same: once more, not four times
    [Fact]
    public async Task ASlowDiscordGetsAPostTwiceAtMost()
    {
        for (int i = 0; i < 4; i++)
            _answers.Next.Enqueue(() => throw new TaskCanceledException("timed out"));
        Report("first");
        await UntilAsync(() => _answers.Count == 1 && _time.Waiting == 1);
        _time.Advance(TimeSpan.FromSeconds(2));
        await UntilAsync(() => _answers.Count == 2 && _time.Waiting == 1 && _discord.LastFailure != null);
        _answers.Next.Clear();
        Report("second");
        _time.Advance(TimeSpan.FromSeconds(60));
        await UntilAsync(() => _answers.Count == 3);
        Assert.Contains("second", _answers.Posts[2]);
    }

    // The panel stops while Discord can't be reached: the post that waits for its next try gets it now, and no more
    [Fact]
    public async Task AStopDoesntWaitForTheNextTry()
    {
        for (int i = 0; i < 10; i++)
            _answers.Next.Enqueue(() => throw new HttpRequestException("no route"));
        Report("first");
        Report("second");
        await UntilAsync(() => _answers.Count == 1 && _time.Waiting == 1);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await _discord.DisposeAsync();
        Assert.InRange(clock.ElapsedMilliseconds, 0, 2000);
        Assert.Equal(3, _answers.Count);
        Assert.Contains("second", _answers.Posts[2]);
    }

    // The webhook was deleted in Discord: no more tries, and it's remembered until there's a new one
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ADeletedWebhookIsntTriedAgain(HttpStatusCode answer)
    {
        _answers.Next.Enqueue(() => new HttpResponseMessage(answer));
        DateTimeOffset at = _time.GetUtcNow();
        Report("first");
        await UntilAsync(() => _discord.LastFailure != null && _time.Waiting == 1);
        Assert.Equal(new Discord.Failure(at, true), _discord.LastFailure);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, _answers.Count);

        Discord.DiscordSettings settings = _discord.Settings;
        settings.Tickets = false;
        _discord.Save(settings);   // The same webhook
        Assert.NotNull(_discord.LastFailure);
        settings = _discord.Settings;
        settings.Url = "https://discord.com/api/webhooks/2/y";
        _discord.Save(settings);
        Assert.Null(_discord.LastFailure);
    }
}

// Where the webhook is set says when it stopped working, and not the address
[Collection(AloneCollection.Name)]
public sealed class DiscordFailureTests(PanelApp app) : IClassFixture<PanelApp>
{
    [Fact]
    public async Task TheSettingsSayTheWebhookNoLongerWorks()
    {
        const string said = "Webhook no longer works, paste a new one";
        var discord = app.Get<Discord>();
        PanelApp.Person owner = app.As(PanelApp.Owner);
        Assert.DoesNotContain(said, await owner.ReadAsync("/site"));
        discord.Save(new Discord.DiscordSettings { Url = "https://discord.com/api/webhooks/1/secret" });
        discord.Test();   // The tests' internet answers 404 to everything
        for (int i = 0; i < 500 && discord.LastFailure == null; i++)
            await Task.Delay(10);
        string page = await owner.ReadAsync("/site");
        Assert.Contains(said, page);
        Assert.DoesNotContain("webhooks/1", page);
        await owner.PostAsync("/site?handler=Discord", "url=https://discord.com/api/webhooks/2/other");
        Assert.EndsWith("/2/other", discord.Settings.Url);
        Assert.DoesNotContain(said, await owner.ReadAsync("/site"));
    }
}
