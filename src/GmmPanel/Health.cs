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
            if (_store.Db.Read(connection => PanelDb.Scalar<long>(connection, null, "SELECT 1")) != 1)
                return "the database didn't answer SELECT 1";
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
