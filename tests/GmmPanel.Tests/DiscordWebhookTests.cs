using GmmPanel.Data;

namespace GmmPanel.Tests;

// The panel posts to whatever webhook address is saved, so only Discord's own are taken (Discord.IsWebhook)
public class DiscordWebhookTests
{
    [Theory]
    [InlineData("https://discord.com/api/webhooks/123/abc")]
    [InlineData("https://discordapp.com/api/webhooks/123/abc")]
    [InlineData("https://ptb.discord.com/api/webhooks/123/abc")]
    [InlineData("https://canary.discord.com/api/webhooks/123/abc")]
    public void TakesDiscordWebhooks(string url) => Assert.True(Discord.IsWebhook(url));

    [Theory]
    [InlineData("http://discord.com/api/webhooks/123/abc")]                  // Not https
    [InlineData("https://discord.com.example.com/api/webhooks/123/abc")]     // Another site's host name
    [InlineData("https://example.com/api/webhooks/123/abc")]
    [InlineData("https://127.0.0.1/api/webhooks/123/abc")]
    [InlineData("https://example.com\\@discord.com/api/webhooks/123/abc")]   // A backslash is a slash: the host is example.com
    [InlineData("https://discord.com/api/webhooks/../../oauth2/authorize")]  // Out of /api/webhooks/ once the dots are resolved
    [InlineData("https://discord.com/api/channels/123/messages")]
    [InlineData("discord.com/api/webhooks/123/abc")]                         // Not a full address
    [InlineData("")]
    public void RefusesAnythingElse(string url) => Assert.False(Discord.IsWebhook(url));

    [Fact]
    public void RefusesVeryLongAddresses() => Assert.False(Discord.IsWebhook("https://discord.com/api/webhooks/123/" + new string('a', 300)));
}
