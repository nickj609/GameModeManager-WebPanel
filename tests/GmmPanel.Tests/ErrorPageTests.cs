using System.Net;
using System.Net.Http.Headers;
using System.Text;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// A form the panel refuses before its page sees it is answered with a page that says what to do, not a white one
[Collection(AloneCollection.Name)]
public sealed class ErrorPageTests(PanelApp app) : IClassFixture<PanelApp>
{
    private static async Task<string> SaysAsync(HttpResponseMessage answer) => WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync());

    [Theory]
    [InlineData("/site?handler=Site")]
    [InlineData("/report")]
    public async Task AFormFromAnOldPageSaysItWasOpenTooLong(string url)
    {
        HttpResponseMessage answer = await app.As(PanelApp.Owner).PostAsync(url, "name=New+name", token: false);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        string page = await SaysAsync(answer);
        Assert.Contains("<h1>Page expired</h1>", page);
        Assert.Contains("It was open too long. Go back, copy what you typed, reload the page and try again.", page);
        Assert.NotEqual("New name", app.Get<PanelStore>().Current.Site.Name);
    }

    [Fact]
    public async Task ABackupOverTheLimitSaysTheLimitAndTheOtherWay()
    {
        HttpResponseMessage answer = await app.As(PanelApp.Owner).PostAsync("/site?handler=Restore", new Sized(Backup.MaxRestoreBytes + 1));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answer.StatusCode);
        string page = await SaysAsync(answer);
        Assert.Contains("<h1>File too large</h1>", page);
        Assert.Contains("Backups can be up to 300 MB here.", page);
        Assert.Contains("wiki/Installation#restoring-a-big-backup", page);
    }

    [Fact]
    public async Task TheRestoreFormSaysTheLimit()
    {
        string page = await app.As(PanelApp.Owner).ReadAsync("/site");

        Assert.Contains("Only backups from your own panel, up to 300 MB", page);
        Assert.Contains($"data-max-bytes=\"{Backup.MaxRestoreBytes}\"", page);
    }

    // A form that says it's this big, without the megabytes
    private sealed class Sized : HttpContent
    {
        private readonly long _bytes;

        public Sized(long bytes)
        {
            _bytes = bytes;
            Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=x");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(Encoding.ASCII.GetBytes("--x--\r\n")).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = _bytes;
            return true;
        }
    }
}
