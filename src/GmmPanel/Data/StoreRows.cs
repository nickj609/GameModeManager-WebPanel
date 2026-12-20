using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GmmPanel.Data;

// For the stores that keep a copy of their records in memory and write each change to panel.db (tickets, notes, people's
// settings, loadouts, sign-ins, tasks): times as Unix milliseconds (UTC), lists and small objects as JSON text, and reading
// rows back. A NULL reads as the record's own default (""), so a hand-edited null in an old file imports as it loaded before.
internal static class StoreRows
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
    public static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Json);

    // Every row a query returns, each read by read
    public static List<T> Query<T>(SqliteConnection connection, string sql, Func<SqliteDataReader, T> read)
    {
        using SqliteCommand command = PanelDb.Command(connection, null, sql);
        using SqliteDataReader row = command.ExecuteReader();
        var rows = new List<T>();
        while (row.Read())
            rows.Add(read(row));
        return rows;
    }

    // A column of the row being read, by name
    public static string Text(this SqliteDataReader row, string column) => row[column] as string ?? "";
    public static long Number(this SqliteDataReader row, string column) => row[column] is long n ? n : 0;
    public static long? NumberOrNull(this SqliteDataReader row, string column) => row[column] is long n ? n : null;
    public static bool Flag(this SqliteDataReader row, string column) => row.Number(column) != 0;
    public static DateTimeOffset Time(this SqliteDataReader row, string column) => DateTimeOffset.FromUnixTimeMilliseconds(row.Number(column));
    public static DateTimeOffset? TimeOrNull(this SqliteDataReader row, string column) => row.NumberOrNull(column) is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
    public static T FromJson<T>(this SqliteDataReader row, string column) where T : new() =>
        row.Text(column) is { Length: > 0 } text ? JsonSerializer.Deserialize<T>(text, Json) ?? new T() : new T();
}
