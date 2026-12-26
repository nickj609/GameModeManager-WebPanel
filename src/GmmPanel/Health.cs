using GmmPanel.Data;

namespace GmmPanel;

// /healthz: Docker's health check (gmmpanel health) and an uptime monitor's. Healthy when the database answers and the
// data folder takes a write; the answer is kept a minute, so a monitor polling it costs nothing. What failed goes to the
// log only: the page says "ok" or "unhealthy" (503), nothing more
public sealed class Health
{
    private readonly PanelStore _store;
    private readonly ILogger<Health> _logger;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private (DateTimeOffset At, string? Problem)? _last;

    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(1);

    public Health(PanelStore store, ILogger<Health> logger) : this(store, logger, TimeProvider.System)
    {
    }

    internal Health(PanelStore store, ILogger<Health> logger, TimeProvider time)
    {
        _store = store;
        _logger = logger;
        _time = time;
    }

    // Null when healthy, else what failed
    public string? Problem()
    {
        lock (_lock)
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (_last is { } last && now - last.At < Kept)
                return last.Problem;
            string? problem = Check();
            if (problem != null && problem != _last?.Problem)
                _logger.LogError("Health check failed: {Problem}", problem);
            else if (problem == null && _last?.Problem != null)
                _logger.LogInformation("Health check passes again");
            _last = (now, problem);
            return problem;
        }
    }

    public IResult Answer() => Problem() == null ? Results.Text("ok") : Results.Text("unhealthy", statusCode: StatusCodes.Status503ServiceUnavailable);

    private string? Check()
    {
        try
        {
            // A row of every table: "SELECT 1" reads none, so it passed with most of the file damaged
            _store.Db.Read(connection =>
            {
                var tables = new List<string>();
                using (var list = PanelDb.Command(connection, null, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite%'"))
                using (var row = list.ExecuteReader())
                    while (row.Read())
                        tables.Add(row.GetString(0));
                foreach (string table in tables)
                    using (var first = PanelDb.Command(connection, null, $"SELECT * FROM \"{table.Replace("\"", "\"\"")}\" LIMIT 1"))
                    using (var row = first.ExecuteReader())
                        row.Read();
                // And that it takes a write, undone again. One already writing (a cleanup) isn't a fault, so it isn't waited for:
                // SQLite's own wait, and the library's, which tries again for 30 seconds
                PanelDb.Execute(connection, null, "PRAGMA busy_timeout = 1000");
                connection.DefaultTimeout = 1;
                try
                {
                    using var undone = connection.BeginTransaction();
                    PanelDb.Execute(connection, undone, "UPDATE schema SET store = store");
                    undone.Rollback();
                }
                catch (Microsoft.Data.Sqlite.SqliteException error) when (error.SqliteErrorCode is 5 or 6)
                {
                }
                return tables.Count;
            });
        }
        catch (Exception error)
        {
            return "the database: " + error.Message;
        }
        try
        {
            // A small file written and gone again: the disk is full, read-only or the folder's permissions changed
            string probe = Path.Combine(_store.DataDirectory, $".healthz-{Environment.ProcessId}");
            using (var file = new FileStream(probe, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                file.WriteByte(1);
                file.Flush(flushToDisk: true);
            }
            return null;
        }
        catch (Exception error)
        {
            return "the data folder: " + error.Message;
        }
    }
}
