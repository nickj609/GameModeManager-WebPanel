using System.Collections.Concurrent;

namespace GmmPanel.Data;

// Every 6 hours (and a minute after start): applies the Panel page's Retention to the audit log, answered tickets and the
// panel's own log files. History prunes chat, counts and players itself as it saves.
public sealed class DataCleanup : BackgroundService
{
    private readonly PanelStore _store;
    private readonly AuditLog _audit;
    private readonly Tickets _tickets;
    private readonly ILogger<DataCleanup> _logger;

    public DataCleanup(PanelStore store, AuditLog audit, Tickets tickets, ILogger<DataCleanup> logger)
    {
        _store = store;
        _audit = audit;
        _tickets = tickets;
        _logger = logger;
    }

    // Nothing a cleanup throws stops the next one (a background service that throws would stop the whole panel)
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stop);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
            do
            {
                try
                {
                    Run();
                }
                catch (Exception error)
                {
                    _logger.LogWarning(error, "Cleanup failed");
                }
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Run()
    {
        try
        {
            Retention keep = _store.Current.Retention;
            if (keep.AuditDays > 0 && _audit.Prune(DateTimeOffset.UtcNow.AddDays(-keep.AuditDays)) is int dropped and > 0)
                _logger.LogInformation("Cleanup: {Count} audit entries older than {Days} days removed", dropped, keep.AuditDays);
            _tickets.Prune();
            FileLog.Prune(keep.LogDays);
            _store.Db.Shrink();   // History prunes itself as it saves; this gives back what all of them freed
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            _logger.LogWarning("Cleanup couldn't finish: {Error}", error.Message);
        }
    }
}

// The panel's own log: one file a day in data/logs (panel-2026-11-13.log), as well as the console. Files older than
// Retention.LogDays go (DataCleanup). Information and up; a line per entry; exceptions with their stack.
public sealed class FileLog : ILoggerProvider
{
    private static string? _folder;   // For Prune: the panel's log folder
    private readonly string _logs;
    private readonly BlockingCollection<string> _lines = new(10000);
    private readonly Thread _writer;

    public FileLog(string dataDirectory)
    {
        _logs = _folder = Path.Combine(dataDirectory, "logs");
        Directory.CreateDirectory(_logs);
        _writer = new Thread(Write) { IsBackground = true, Name = "panel file log" };
        _writer.Start();
    }

    // Lines wait in a queue for the writer thread, which stops with the process. Made by the services (not handed to them
    // ready-made), so they dispose it at shutdown and the lines still waiting are written
    public static void AddTo(ILoggingBuilder logging, string dataDirectory) =>
        logging.Services.AddSingleton<ILoggerProvider>(_ => new FileLog(dataDirectory));

    public ILogger CreateLogger(string category) => new Logger(this, category);

    // Writes what's waiting (up to 2 seconds) and takes no more lines
    public void Dispose()
    {
        _lines.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
    }

    // Deletes the panel's log files older than this many days (0 keeps them)
    public static void Prune(int days)
    {
        if (days <= 0 || _folder == null || !Directory.Exists(_folder))
            return;
        DateTime cut = DateTime.Now.Date.AddDays(-days);
        foreach (string file in Directory.GetFiles(_folder, "panel-*.log"))
            if (DateTime.TryParse(Path.GetFileNameWithoutExtension(file)["panel-".Length..], out DateTime day) && day < cut)
                File.Delete(file);
    }

    // When the disk can't keep up, lines are dropped rather than slowing the panel; once it's disposed (shutting down), too
    private void Add(string line)
    {
        try
        {
            _lines.TryAdd(line);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void Write()
    {
        foreach (string line in _lines.GetConsumingEnumerable())
        {
            try
            {
                File.AppendAllText(Path.Combine(_logs, $"panel-{DateTime.Now:yyyy-MM-dd}.log"), line);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class Logger(FileLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => level >= LogLevel.Information && !category.StartsWith("System.Net.Http", StringComparison.Ordinal);

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            if (!IsEnabled(level))
                return;
            string text = $"{DateTime.Now:HH:mm:ss} {level.ToString()[..4].ToLowerInvariant()} {category}: {format(state, error)}";
            if (error != null)
                text += Environment.NewLine + error;
            log.Add(text + Environment.NewLine);
        }
    }
}
