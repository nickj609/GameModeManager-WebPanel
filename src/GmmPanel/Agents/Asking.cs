using System.Collections.Concurrent;
using GmmPanel.Data;

namespace GmmPanel.Agents;

// The same question asked twice at once goes out once: whoever comes second waits for the first one's answer. Nothing is
// kept after it: what the answer is worth keeping for is the asker's own cache. But with keepLate, an answer it says yes to
// that came too late for the page (Waiting.Page) is kept for KeptLate, for the page opened again: with a slow database every
// answer is late, and that page would never open
public sealed class Asking<T>(Func<T, bool>? keepLate = null, TimeProvider? time = null)
{
    private static readonly TimeSpan KeptLate = TimeSpan.FromSeconds(15);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Task<T>> _out = new();

    public Task<T> Ask(string key, Func<Task<T>> ask)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<T> asking = _out.GetOrAdd(key, answer.Task);
        if (asking == answer.Task)
            _ = AnswerAsync(key, ask, answer);
        return asking;
    }

    // What's out now, or kept, was asked before something changed (a skin saved, an item bought): the next one asks anew
    public void Forget(string key) => _out.TryRemove(key, out _);

    private async Task AnswerAsync(string key, Func<Task<T>> ask, TaskCompletionSource<T> answer)
    {
        try
        {
            long asked = _time.GetTimestamp();
            T found = await ask();
            // From half the page's wait: one that comes just as the page gives up counts as late too
            if (keepLate?.Invoke(found) == true && _time.GetElapsedTime(asked) > Waiting.Page / 2)
                _ = LetGoAsync(key, answer.Task);
            else
                _out.TryRemove(new KeyValuePair<string, Task<T>>(key, answer.Task));
            answer.SetResult(found);
        }
        catch (Exception error)
        {
            _out.TryRemove(new KeyValuePair<string, Task<T>>(key, answer.Task));
            answer.SetException(error);
        }
    }

    private async Task LetGoAsync(string key, Task<T> answer)
    {
        await Task.Delay(KeptLate, _time);
        _out.TryRemove(new KeyValuePair<string, Task<T>>(key, answer));
    }
}

public static class Waiting
{
    // How long a page waits, in all, for what it can be drawn without: the viewer's picture, rank, missions and credits
    public static readonly TimeSpan Extras = TimeSpan.FromSeconds(1.5);
    // And for what it's about (My profile's records and stats): a server that hasn't answered by then is said not to
    public static readonly TimeSpan Page = TimeSpan.FromSeconds(3);
    // How long a server has a question to itself where others can answer it too (FirstAsync)
    internal static readonly TimeSpan Turn = TimeSpan.FromSeconds(1);

    // What a page says past its limit, so what it couldn't read doesn't look like nothing there
    public static CommandResult Late => new(false, Lang.T("The server isn't answering. Try again in a moment."));

    // The answer when it comes before the limit (one Task.Delay for all of a page's questions), else nothing. A late answer
    // still lands in the asker's cache, for the next page. A failure before the limit is thrown, one after it is let go
    public static async Task<T?> Within<T>(this Task<T> answer, Task limit)
    {
        if (await Task.WhenAny(answer, limit) == answer || answer.IsCompleted)
            return await answer;
        _ = answer.ContinueWith(done => done.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return default;
    }

    // A question that several servers can answer, asked of them in this order until one does: the next when one refuses, or
    // hasn't answered in its Turn (it may still, and then counts), so a page gets its answer with a hung server or two among
    // them. When none does: the first refusal. Null: no servers
    public static async Task<CommandResult?> FirstAsync(IEnumerable<Func<Task<CommandResult>>> servers)
    {
        var asked = new List<Task<CommandResult>>();
        CommandResult? refused = null;

        // The first good answer, or null once the latest refused or its turn is over
        async Task<CommandResult?> AnswerAsync(Func<bool> waiting, Task turn)
        {
            while (waiting())
            {
                if (await Task.WhenAny([.. asked, turn]) is not Task<CommandResult> done)
                    return null;
                asked.Remove(done);
                CommandResult result = await done;
                if (result.Ok)
                    return result;
                refused ??= result;
            }
            return null;
        }

        foreach (Func<Task<CommandResult>> ask in servers)
        {
            Task<CommandResult> latest = ask();
            asked.Add(latest);
            if (await AnswerAsync(() => asked.Contains(latest), Task.Delay(Turn)) is { } answer)
                return answer;
        }
        return await AnswerAsync(() => asked.Count > 0, Task.Delay(Timeout.Infinite)) ?? refused;
    }
}
