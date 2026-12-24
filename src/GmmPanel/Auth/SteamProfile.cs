using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using GmmPanel.Data;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Auth;

// A Steam profile's name and picture, from its public XML page (no Web API key needed). Players aren't in panel.json, so
// the name is what the panel shows them by (the SteamID when the profile can't be read). The picture is only a link to
// Steam's own image server, kept for 6 hours; the browser loads it from there (the CSP allows only Steam's avatar hosts).
// Steam limits how often one address asks, so each profile is asked once at a time, and profiles the panel doesn't know
// (anyone can open /u/<any SteamID>) share a small allowance.
public sealed partial class SteamProfile
{
    private readonly HttpClient _http;
    private readonly IMemoryCache _cache;
    private readonly Func<string, bool> _known;
    private readonly Questions _questions;

    // What every SteamProfile shares, as one is made for each page (a typed HttpClient): the question out now for each
    // profile, which whoever needs the same one meanwhile waits for, and the allowance for profiles the panel hasn't seen
    // (no player history, not a panel admin): 30 a minute for everyone together
    internal sealed class Questions
    {
        public const int UnknownPerMinute = 30;
        public ConcurrentDictionary<string, Task<Answer>> Asking { get; } = new();
        public FixedWindowRateLimiter Unknown { get; } = new(new FixedWindowRateLimiterOptions { PermitLimit = UnknownPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    }

    private static readonly Questions Everyone = new();

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public SteamProfile(HttpClient http, IMemoryCache cache, History history, PanelStore store)
        : this(http, cache, steamId => history.Player(steamId) != null || store.FindAdmin(steamId) != null, Everyone)
    {
    }

    // known: whether the panel has seen this SteamID (player history, panel admins)
    internal SteamProfile(HttpClient http, IMemoryCache cache, Func<string, bool> known, Questions questions)
    {
        _http = http;
        _cache = cache;
        _known = known;
        _questions = questions;
        _http.Timeout = TimeSpan.FromSeconds(4);
    }

    // What Steam said (Xml null: it couldn't be read), or nothing asked: a profile the panel doesn't know, past the allowance
    internal readonly record struct Answer(string? Xml, bool Asked);

    // Steam's avatar hosts, also listed in the CSP's img-src (SecurityHeaders.cs)
    public static readonly string[] AvatarHosts = { "avatars.steamstatic.com", "avatars.akamai.steamstatic.com", "avatars.cloudflare.steamstatic.com", "avatars.fastly.steamstatic.com" };

    // At sign-in: Steam has just vouched for the account, so it doesn't wait on the allowance
    public async Task<string> NameAsync(string steamId)
    {
        if (KnownName(steamId) is { } known)
            return known;
        Answer answer = await ReadAsync(steamId, signIn: true);
        return Keep(steamId, answer.Xml).Name ?? steamId;
    }

    // The same picture at full size (184 px), for the big ones (profiles at 96-128 px, the account menu): the 64 px one blurs
    // when stretched. Steam keeps every size beside the medium one, named _full
    public static string? Full(string? medium) => medium?.Replace("_medium.", "_full.", StringComparison.Ordinal);

    // The medium (64 px) picture's address, or null. Asked at most every 6 hours per person (a failure: every 10 minutes;
    // past the allowance, not kept, so it's asked again later)
    public async Task<string?> AvatarAsync(string steamId)
    {
        if (_cache.TryGetValue("avatar:" + steamId, out string? known))
            return known;
        Answer answer = await ReadAsync(steamId, signIn: false);
        return answer.Asked ? Keep(steamId, answer.Xml).Avatar : null;
    }

    // Without asking Steam: what's known already (the header uses this so a page never waits on Steam)
    public string? KnownAvatar(string steamId) => _cache.TryGetValue("avatar:" + steamId, out string? url) ? url : null;
    public string? KnownName(string steamId) => _cache.TryGetValue("name:" + steamId, out string? name) ? name : null;

    // The picture and name from the profile's page, kept (the name too, for lists that only have a SteamID: server admins)
    private (string? Avatar, string? Name) Keep(string steamId, string? xml)
    {
        Match match = xml == null ? Match.Empty : SteamAvatar().Match(xml);
        string? url = match.Success && Uri.TryCreate(match.Groups[1].Value.Trim(), UriKind.Absolute, out Uri? uri)
            && uri.Scheme == "https" && AvatarHosts.Contains(uri.Host) ? uri.ToString() : null;
        _cache.Set("avatar:" + steamId, url, Sized(url != null ? TimeSpan.FromHours(6) : TimeSpan.FromMinutes(10)));
        Match name = xml == null ? Match.Empty : SteamName().Match(xml);
        string? steamName = name.Success && name.Groups[1].Value.Trim() is { Length: > 0 and <= 64 } found ? found : null;
        if (steamName != null)
            _cache.Set("name:" + steamId, steamName, Sized(TimeSpan.FromHours(6)));
        return (url, steamName);
    }

    // The shared cache has a size (Program.cs): each entry counts 1
    private static MemoryCacheEntryOptions Sized(TimeSpan time) => new() { Size = 1, AbsoluteExpirationRelativeToNow = time };

    // One question per profile at a time
    private Task<Answer> ReadAsync(string steamId, bool signIn)
    {
        if (steamId.Length != 17 || !steamId.All(char.IsAsciiDigit))
            return Task.FromResult(new Answer(null, Asked: true));
        var answer = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Answer> asking = _questions.Asking.GetOrAdd(steamId, answer.Task);
        if (asking == answer.Task)
            _ = AnswerAsync(steamId, signIn, answer);
        return asking;
    }

    private async Task AnswerAsync(string steamId, bool signIn, TaskCompletionSource<Answer> answer)
    {
        try
        {
            Answer found = await FetchAsync(steamId, signIn);
            _questions.Asking.TryRemove(new KeyValuePair<string, Task<Answer>>(steamId, answer.Task));
            answer.SetResult(found);
        }
        catch (Exception error)
        {
            _questions.Asking.TryRemove(new KeyValuePair<string, Task<Answer>>(steamId, answer.Task));
            answer.SetException(error);
        }
    }

    private async Task<Answer> FetchAsync(string steamId, bool signIn)
    {
        if (!signIn && !_known(steamId))
        {
            using RateLimitLease lease = _questions.Unknown.AttemptAcquire();
            if (!lease.IsAcquired)
                return new Answer(null, Asked: false);
        }
        try
        {
            return new Answer(await _http.GetStringAsync($"https://steamcommunity.com/profiles/{steamId}?xml=1"), Asked: true);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return new Answer(null, Asked: true);
        }
    }

    [GeneratedRegex(@"<steamID><!\[CDATA\[(.*?)\]\]></steamID>", RegexOptions.Singleline)]
    private static partial Regex SteamName();

    [GeneratedRegex(@"<avatarMedium><!\[CDATA\[(.*?)\]\]></avatarMedium>", RegexOptions.Singleline)]
    private static partial Regex SteamAvatar();
}
