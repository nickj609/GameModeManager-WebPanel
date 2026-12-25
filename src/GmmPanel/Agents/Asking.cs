using System.Collections.Concurrent;

namespace GmmPanel.Agents;

// The same question asked twice at once goes out once: whoever comes second waits for the first one's answer. Nothing is
// kept after it: what the answer is worth keeping for is the asker's own cache
public sealed class Asking<T>
{
    private readonly ConcurrentDictionary<string, Task<T>> _out = new();

    public Task<T> Ask(string key, Func<Task<T>> ask)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<T> asking = _out.GetOrAdd(key, answer.Task);
        if (asking == answer.Task)
            _ = AnswerAsync(key, ask, answer);
        return asking;
    }

    private async Task AnswerAsync(string key, Func<Task<T>> ask, TaskCompletionSource<T> answer)
    {
        try
        {
            T found = await ask();
            _out.TryRemove(new KeyValuePair<string, Task<T>>(key, answer.Task));
            answer.SetResult(found);
        }
        catch (Exception error)
        {
            _out.TryRemove(new KeyValuePair<string, Task<T>>(key, answer.Task));
            answer.SetException(error);
        }
    }
}

public static class Waiting
{
    // How long a page waits, in all, for what it can be drawn without: the viewer's picture, rank, missions and credits
    public static readonly TimeSpan Extras = TimeSpan.FromSeconds(1.5);
    // And for what it's about (My profile's records and stats): a server that hasn't answered by then is said not to
    public static readonly TimeSpan Page = TimeSpan.FromSeconds(3);

    // The answer when it comes before the limit (one Task.Delay for all of a page's questions), else nothing. A late answer
    // still lands in the asker's cache, for the next page. A failure before the limit is thrown, one after it is let go
    public static async Task<T?> Within<T>(this Task<T> answer, Task limit)
    {
        if (await Task.WhenAny(answer, limit) == answer || answer.IsCompleted)
            return await answer;
        _ = answer.ContinueWith(done => done.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return default;
    }
}
