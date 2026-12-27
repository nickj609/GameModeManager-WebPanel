using System.Net.WebSockets;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GmmPanel.Tests;

// What the hub does as links come and go, over real sockets: two servers with one token, and what Discord hears of a server
// that stays away
[Collection(AloneCollection.Name)]   // It shortens the 2 minutes for every hub
public sealed class AgentHubLinkTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private readonly Posts _posts = new();
    private WebApplication _app = null!;
    private PanelStore _store = null!;
    private string _token = "";

    public async Task InitializeAsync()
    {
        AgentHub.ReportAfter = TimeSpan.FromMilliseconds(1500);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), """{"servers":[{"name":"Alpha","tokenHash":"a"}]}""");
        _store = new PanelStore(_dir);
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, "http://127.0.0.1:0");
        builder.Services.AddSingleton(_store);
        builder.Services.AddSingleton<AgentRegistry>();
        builder.Services.AddSingleton<AuditLog>();
        builder.Services.AddSingleton<History>();
        builder.Services.AddSingleton<AgentHub>();
        builder.Services.AddSingleton(services => new Discord(_store, new HttpClient(_posts), services.GetRequiredService<ILogger<Discord>>(), services));
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Map("/agent", (HttpContext context, AgentHub hub) => hub.HandleAsync(context));
        await _app.StartAsync();
        _app.Services.GetRequiredService<Discord>().Save(new Discord.DiscordSettings { Url = "https://discord.com/api/webhooks/1/x" });
        _token = _store.NewServerToken("Alpha");
    }

    public async Task DisposeAsync()
    {
        AgentHub.ReportAfter = TimeSpan.FromMinutes(2);
        await _app.DisposeAsync();
        await TestFolder.DeleteAsync(_dir);
    }

    private sealed class Posts : HttpMessageHandler
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Interlocked.Increment(ref _count);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        }
    }

    private async Task<ClientWebSocket> ConnectAsync()
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + _token);
        await socket.ConnectAsync(new Uri(_app.Urls.First().Replace("http://", "ws://") + "/agent"), CancellationToken.None);
        await PanelApp.SendAsync(socket, """{"type":"hello","protocol":1,"server":"Alpha","gmmVersion":"2.7.0","cssVersion":"1.0.378"}""");
        Assert.Contains("\"welcome\"", await AgentConnection.ReceiveTextAsync(socket, CancellationToken.None));
        return socket;
    }

    private async Task LeaveAsync(ClientWebSocket socket)
    {
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        var registry = _app.Services.GetRequiredService<AgentRegistry>();
        for (int i = 0; i < 300 && registry.Get("Alpha").Online; i++)
            await Task.Delay(10);
        Assert.False(registry.Get("Alpha").Online);
    }

    // A copied server folder brings its token along: each server throws the other out, for good. The one thrown out hears why
    [Fact]
    public async Task TwoServersWithOneTokenAreTold()
    {
        ServerView view = _app.Services.GetRequiredService<AgentRegistry>().Get("Alpha");
        ServerEntry[] servers = { new() { Name = "Alpha" } };
        var links = new List<ClientWebSocket> { await ConnectAsync(), await ConnectAsync(), await ConnectAsync() };
        Assert.False(view.KeepsChanging);   // Twice: a bad network does that
        Assert.Null(ServerNote.Of(view, servers));

        links.Add(await ConnectAsync());
        Assert.True(view.KeepsChanging);
        Assert.Contains("token", ServerNote.Of(view, servers));
        Assert.Null(await AgentConnection.ReceiveTextAsync(links[2], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, links[2].CloseStatus);
        Assert.Contains("same token", links[2].CloseStatusDescription);
        Assert.False(view.KeepsChangingAt(DateTimeOffset.UtcNow + TimeSpan.FromMinutes(6)));   // Sorted out: the note goes
        links.ForEach(link => link.Dispose());
    }

    // Away, back, and away again just before the first absence's time was up: that isn't "offline for 2 minutes" yet
    [Fact]
    public async Task OnlyAWholeAbsenceIsReported()
    {
        await LeaveAsync(await ConnectAsync());
        await Task.Delay(700);
        await LeaveAsync(await ConnectAsync());
        await Task.Delay(1100);   // The first absence's time is up, the second's isn't
        Assert.Equal(0, _posts.Count);
        for (int i = 0; i < 300 && _posts.Count == 0; i++)
            await Task.Delay(10);
        Assert.Equal(1, _posts.Count);
    }

    // What a page asks while a link is being welcomed goes after the welcome
    [Fact]
    public async Task TheWelcomeGoesFirst()
    {
        var registry = new AgentRegistry();
        var server = new FakeServer(registry, "Beta");
        server.Connection.HoldForWelcome();
        Task asked = server.Connection.SendAsync(new CommandMessage { Id = "1", Name = "plugins" }, CancellationToken.None);
        Assert.False(asked.IsCompleted);
        await server.Connection.WelcomeAsync(new WelcomeMessage { Server = "Beta" }, CancellationToken.None);
        await asked.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
