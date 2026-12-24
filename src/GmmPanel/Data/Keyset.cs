using System.Globalization;

namespace GmmPanel.Data;

// A place in a log read by time (at, Unix milliseconds) then id, as the chat log and the audit log are: a page goes on from
// the row before it or after it, so a deep page reads its own rows through the index, never every row before it (OFFSET).
// In a page's address as "<at>.<id>"; the id settles rows written in the same millisecond.
public readonly record struct Keyset(long At, long Id)
{
    public static Keyset Of(DateTimeOffset at, long id) => new(at.ToUnixTimeMilliseconds(), id);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{At}.{Id}");

    // From an address: null when it isn't one
    public static Keyset? Parse(string? text) =>
        text?.Split('.') is [var at, var id]
        && long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out long a)
        && long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out long i) ? new Keyset(a, i) : null;

    // The rows past it, older or newer, as SQL on the columns at and id (at first, so SQLite reads the time index's range)
    public string Past(bool older) => older ? "at <= @keyAt AND (at < @keyAt OR id < @keyId)" : "at >= @keyAt AND (at > @keyAt OR id > @keyId)";

    public (string, object?)[] Args => [("@keyAt", At), ("@keyId", Id)];

    // How a read goes: newest (older = true) or oldest first
    public static string Order(bool older) => older ? "at DESC, id DESC" : "at, id";
}

// One page of such a log, in the list's order, and where the pages beside it start: Older and Newer are null at either end
public sealed record KeysetPage<T>(List<T> Rows, Keyset? Older, Keyset? Newer)
{
    // The first page: newest or oldest, as the list is ordered
    public bool First { get; init; }

    // A page: the first, or past a row toward older or newer rows. read(from, older, take) gives at most take rows past from
    // (null: from the start that way), nearest first. Going back toward the list's start, a page with fewer rows than size
    // left is the first page itself, read from the start, so the list's top is always whole
    public static KeysetPage<T> Read(Func<Keyset?, bool, int, List<(Keyset Key, T Row)>> read, bool newestFirst, int size, Keyset? older = null, Keyset? newer = null)
    {
        Keyset? from = older ?? newer;
        bool towardOlder = older != null || (newer == null && newestFirst);
        bool forward = from == null || towardOlder == newestFirst;   // On through the list, or back toward its start
        List<(Keyset Key, T Row)> got = read(from, towardOlder, size + 1);
        if (from != null && (got.Count == 0 || (!forward && got.Count <= size)))
            return Read(read, newestFirst, size);
        bool more = got.Count > size;
        List<(Keyset Key, T Row)> rows = got.Take(size).ToList();
        if (!forward)
            rows.Reverse();   // Read nearest first, shown in the list's order
        bool afterLast = forward ? more : true, beforeFirst = forward ? from != null : more;
        Keyset? last = afterLast && rows.Count > 0 ? rows[^1].Key : null, first = beforeFirst && rows.Count > 0 ? rows[0].Key : null;
        return new KeysetPage<T>(rows.Select(r => r.Row).ToList(), newestFirst ? last : first, newestFirst ? first : last) { First = from == null };
    }
}
