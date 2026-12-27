using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace GmmPanel.Data;

// Every 6 hours (and a minute after start): applies the Panel page's Retention to the audit log, answered tickets and the
// panel's own log files. History prunes chat, counts and players itself as it saves; what else was kept of those players goes
// here, as do the notices of people who haven't used the panel for a year. The first pass also folds chat and audit
// entries from before their search copy (PanelDb.Refold), once, as everything written since has one.
public sealed class DataCleanup : BackgroundService
{
    private readonly PanelStore _store;
    private readonly AuditLog _audit;
    private readonly History _history;
    private readonly Tickets _tickets;
    private readonly Notices _notices;
    private readonly Offences _offences;
    private readonly Seasons _seasons;
    private readonly ILogger<DataCleanup> _logger;

    public DataCleanup(PanelStore store, AuditLog audit, History history, Tickets tickets, Notices notices, Offences offences, Seasons seasons, ILogger<DataCleanup> logger)
    {
        _notices = notices;
        _offences = offences;
        _seasons = seasons;
        _store = store;
        _audit = audit;
        _history = history;
        _tickets = tickets;
        _logger = logger;
    }

    // Nothing a cleanup throws stops the next one (a background service that throws would stop the whole panel)
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stop);
            try
            {
                _history.RefoldChat(stop);
                _audit.Refold(stop);
            }
            catch (Exception error)
            {
                _logger.LogWarning(error, "Search copies couldn't be made");
            }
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
            _notices.Prune(DateTimeOffset.UtcNow.AddYears(-1));
            if (keep.PlayerDays > 0)
            {
                _offences.Prune(DateTimeOffset.UtcNow.AddDays(-keep.PlayerDays));
                _seasons.Prune();
            }
            FileLog.Prune(keep.LogDays);
            _store.Db.PruneCopies();
            _store.Db.Shrink();   // History prunes itself as it saves; this gives back what all of them freed
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            _logger.LogWarning("Cleanup couldn't finish: {Error}", error.Message);
        }
    }
}

// The panel's own log: one file a day in data/logs (panel-2026-11-13.log), as well as the console. Days, file names and the
// time on each line are UTC, as the panel's host may be in any zone (a Docker image is in UTC) and a file name must not
// change with a clock change. Files older than Retention.LogDays go (DataCleanup). Information and up; a line per entry,
// whatever is in it; exceptions with their stack, indented under it.
public sealed class FileLog : ILoggerProvider
{
    private const int Batch = 500;   // Lines written before a flush, at most
    private static string? _folder;   // For Prune: the panel's log folder
    private readonly string _logs;
    private readonly BlockingCollection<(DateTime At, string Line)> _lines = new(10000);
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

    public static string FileName(DateTime utc) => $"panel-{utc:yyyy-MM-dd}.log";

    // Deletes the panel's log files older than this many days (0 keeps them)
    public static void Prune(int days)
    {
        if (days <= 0 || _folder == null || !Directory.Exists(_folder))
            return;
        DateTime cut = DateTime.UtcNow.Date.AddDays(-days);
        foreach (string file in Directory.GetFiles(_folder, "panel-*.log"))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file)["panel-".Length..], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out DateTime day) && day < cut)
                File.Delete(file);
    }

    // When the disk can't keep up, lines are dropped rather than slowing the panel; once it's disposed (shutting down), too
    private void Add(DateTime at, string line)
    {
        try
        {
            _lines.TryAdd((at, line));
        }
        catch (InvalidOperationException)
        {
        }
    }

    // One stream for the day's file, kept open: each line waiting is written, then it's flushed once the queue is empty (or
    // every Batch lines), so a burst costs one flush, not one open and close a line. A new day opens the next file
    private void Write()
    {
        StreamWriter? file = null;
        string? name = null;
        int unflushed = 0;
        try
        {
            while (!_lines.IsCompleted)
            {
                // Waits for a line; one already waiting is taken at once
                if (!_lines.TryTake(out var entry, unflushed > 0 ? 0 : Timeout.Infinite))
                {
                    Flush(file);
                    unflushed = 0;
                    continue;
                }
                try
                {
                    string today = FileName(entry.At);
                    if (today != name)
                    {
                        file?.Dispose();
                        file = null;
                        name = today;
                        file = new StreamWriter(new FileStream(Path.Combine(_logs, today), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
                    }
                    file!.Write(entry.Line);
                    if (++unflushed >= Batch)
                    {
                        Flush(file);
                        unflushed = 0;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // The disk is full or the folder went: this line is lost, and the file is opened again for the next
                    file?.Dispose();
                    file = null;
                    name = null;
                    unflushed = 0;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Completed while waiting
        }
        finally
        {
            Flush(file);
            file?.Dispose();
        }
    }

    private static void Flush(StreamWriter? file)
    {
        try
        {
            file?.Flush();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }
    }

    // The console's lines (docker logs) are cleaned the same way, then written as they always were: by .NET's simple console,
    // with its colors and its indent. An owner who chose another one (Logging__Console__FormatterName) keeps it
    public static void CleanConsole(ILoggingBuilder logging)
    {
        logging.AddConsoleFormatter<Console, ConsoleFormatterOptions>();
        logging.Services.PostConfigure<ConsoleLoggerOptions>(options => options.FormatterName ??= Console.Clean);
    }

    // services: the simple console is one of the formatters this one is listed with, so it's looked up at the first line
    private sealed class Console(IServiceProvider services) : ConsoleFormatter(Clean)
    {
        public const string Clean = "clean";
        private ConsoleFormatter? _simple;

        public override void Write<TState>(in LogEntry<TState> entry, IExternalScopeProvider? scopes, TextWriter output)
        {
            _simple ??= services.GetServices<ConsoleFormatter>().First(formatter => formatter.Name == ConsoleFormatterNames.Simple);
            string text = Logger.OneLine(entry.Formatter(entry.State, entry.Exception)) + Logger.Stack(entry.Exception);
            _simple.Write(new LogEntry<string>(entry.LogLevel, entry.Category, entry.EventId, text, null, (line, _) => line), scopes, output);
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
            DateTime now = DateTime.UtcNow;
            log.Add(now, $"{now:HH:mm:ss} {level.ToString()[..4].ToLowerInvariant()} {category}: {OneLine(format(state, error))}{Stack(error)}{Environment.NewLine}");
        }

        // An exception's message can quote what a server sent too: indented, no line of it looks like an entry
        public static string Stack(Exception? error) =>
            error == null ? "" : string.Concat(error.ToString().ReplaceLineEndings("\n").Split('\n').Select(line => Environment.NewLine + "  " + OneLine(line)));

        // An entry can hold text from a game server, a visitor or a form. A line break in it would start a line that reads as the
        // panel's own, and an escape character colors or clears the terminal it's read in: each is a space here, for every entry
        public static string OneLine(string? text) =>
            string.Create(text?.Length ?? 0, text, static (line, from) =>
            {
                for (int i = 0; i < line.Length; i++)
                    line[i] = char.IsControl(from![i]) || from[i] is '\u2028' or '\u2029' ? ' ' : from[i];
            });
    }
}
