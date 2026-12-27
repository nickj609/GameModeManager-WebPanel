using System.Diagnostics;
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

// Stopping the panel with game servers connected: their links end at once and with a normal close, so the stop doesn't take
// the host's 30 seconds (Docker ends the panel after 10) and GameModeManager connects again without calling it a problem
[Collection(AloneCollection.Name)]   // It measures how long the stop takes
public sealed class AgentStopTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;
    private PanelStore _store = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "panel.json"), """{"servers":[{"name":"Alpha","tokenHash":"a"},{"name":"Beta","tokenHash":"b"}]}""");
        _store = new PanelStore(_dir);
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, "http://127.0.0.1:0");   // Kestrel, as the test server doesn't wait for its requests
        builder.Services.AddSingleton(_store);
        builder.Services.AddSingleton<AgentRegistry>();
        builder.Services.AddSingleton<AuditLog>();
        builder.Services.AddSingleton<History>();
        builder.Services.AddSingleton<AgentHub>();
        builder.Services.AddSingleton(services => new Discord(_store, new HttpClient(), services.GetRequiredService<ILogger<Discord>>(), services));
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Map("/agent", (HttpContext context, AgentHub hub) => hub.HandleAsync(context));
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        TestFolder.Delete(_dir);
    }

    private async Task<ClientWebSocket> ConnectAsync(string server)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + _store.NewServerToken(server));
        await socket.ConnectAsync(new Uri(_app.Urls.First().Replace("http://", "ws://") + "/agent"), CancellationToken.None);
        await PanelApp.SendAsync(socket, $$"""{"type":"hello","protocol":1,"server":"{{server}}","gmmVersion":"2.7.0","cssVersion":"1.0.378"}""");
        Assert.Contains("\"welcome\"", await AgentConnection.ReceiveTextAsync(socket, CancellationToken.None));
        return socket;
    }

    [Fact]
    public async Task TheLinksEndAtOnceWithANormalClose()
    {
        using ClientWebSocket alpha = await ConnectAsync("Alpha"), beta = await ConnectAsync("Beta");
        // As GameModeManager does: it answers the close with its own
        async Task<WebSocketCloseStatus?> AgentAsync(ClientWebSocket socket)
        {
            Assert.Null(await AgentConnection.ReceiveTextAsync(socket, CancellationToken.None));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            return socket.CloseStatus;
        }
        Task<WebSocketCloseStatus?>[] agents = { AgentAsync(alpha), AgentAsync(beta) };

        var history = _app.Services.GetRequiredService<History>();
        history.OnStatus("Alpha", PanelApp.Playing((PanelApp.Player, "Penny Player")));
        var clock = Stopwatch.StartNew();
        await _app.StopAsync();
        Assert.InRange(clock.ElapsedMilliseconds, 0, 1900);   // Under a close's own 2 seconds: both answered
        Assert.All(await Task.WhenAll(agents), status => Assert.Equal(WebSocketCloseStatus.NormalClosure, status));
        Assert.Null(_app.Services.GetRequiredService<AgentRegistry>().Get("Alpha").Connection);
    }

    // One whose other end is gone, or hangs, gets the close's 2 seconds and no more
    [Fact]
    public async Task AServerThatDoesntAnswerTheCloseDoesntHoldUpTheStop()
    {
        using ClientWebSocket hung = await ConnectAsync("Alpha");
        var clock = Stopwatch.StartNew();
        await _app.StopAsync();
        Assert.InRange(clock.ElapsedMilliseconds, 0, 5000);
    }

    // Connected, and it hasn't said hello yet
    [Fact]
    public async Task ALinkStillSayingHelloDoesntEither()
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + _store.NewServerToken("Alpha"));
        await socket.ConnectAsync(new Uri(_app.Urls.First().Replace("http://", "ws://") + "/agent"), CancellationToken.None);
        var clock = Stopwatch.StartNew();
        await _app.StopAsync();
        Assert.InRange(clock.ElapsedMilliseconds, 0, 3000);
    }
}
