using GmmPanel.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace GmmPanel.Tests;

// The panel's own log files (FileLog in Data/DataCleanup.cs)
public sealed class FileLogTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_data))
            TestFolder.Delete(_data);
    }

    private string Logs() => string.Concat(Directory.GetFiles(Path.Combine(_data, "logs"), "panel-*.log").Select(File.ReadAllText));

    // The services make the log, so disposing them (the panel shutting down) writes the lines still waiting
    [Fact]
    public void ShutdownWritesTheLastLines()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => FileLog.AddTo(logging, _data));
        using (ServiceProvider provider = services.BuildServiceProvider())
        {
            ILogger logger = provider.GetRequiredService<ILogger<FileLogTests>>();
            for (int i = 0; i < 50; i++)
                logger.LogInformation("Line {Number}", i);
        }
        string logs = Logs();
        for (int i = 0; i < 50; i++)
            Assert.Contains($"Line {i}{Environment.NewLine}", logs);
    }

    // Something that logs while the panel shuts down isn't stopped by the closed log
    [Fact]
    public void LinesAfterShutdownAreDropped()
    {
        var log = new FileLog(_data);
        ILogger logger = log.CreateLogger("Test");
        log.Dispose();
        logger.LogInformation("Too late");
        Assert.DoesNotContain("Too late", Logs());
    }

    // What a game server, a visitor or a form sent is in many entries: a line break in it can't start one that reads as the
    // panel's own, not in an exception's words either, and no escape character reaches the terminal it's read in
    [Fact]
    public void AnEntryIsOneLineWhateverIsInIt()
    {
        const string Fake = "12:00:00 info GmmPanel.Program: Example admin signed in";
        var log = new FileLog(_data);
        ILogger logger = log.CreateLogger("Test");
        foreach (string end in new[] { "\r\n", "\n", "\r", "\u0085", "\u2028", "\u2029", "\v" })
            logger.LogInformation("Agent {Server}: GameModeManager {Version}", "Example", "2.7.0" + end + Fake);
        logger.LogInformation("Agent {Server}", "\u001b[2JExample\0");
        logger.LogWarning(new InvalidOperationException("Bad name\r\n" + Fake + "\n" + Fake), "Refused");
        log.Dispose();

        string[] lines = File.ReadAllText(Path.Combine(_data, "logs", FileLog.FileName(DateTime.UtcNow))).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal(7, lines.Count(line => line.Contains("Test: Agent Example: GameModeManager 2.7.0") && line.EndsWith(Fake)));
        Assert.Contains(lines, line => line.EndsWith("Test: Agent  [2JExample "));
        Assert.Equal(new[] { "Test: Refused", "  System.InvalidOperationException: Bad name", "  " + Fake, "  " + Fake }, lines.TakeLast(4).Select((line, i) => i == 0 ? line[14..] : line));
        Assert.DoesNotContain(lines, line => line.StartsWith(Fake));
    }

    // The same entries on the console (docker logs): .NET's own layout, every line after an entry's first indented
    [Fact]
    public void TheConsolesEntriesAreCleanedToo()
    {
        const string Fake = "info: GmmPanel.Program[0]";
        var services = new ServiceCollection();
        services.AddLogging(logging => FileLog.CleanConsole(logging.AddConsole()));
        using ServiceProvider provider = services.BuildServiceProvider();
        string name = provider.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>().CurrentValue.FormatterName!;
        ConsoleFormatter console = provider.GetServices<ConsoleFormatter>().Single(formatter => formatter.Name == name);
        string Entry(string text, Exception? error = null)
        {
            var output = new StringWriter();
            console.Write(new LogEntry<string>(LogLevel.Warning, "Test", 0, text, error, (line, _) => line), null, output);
            return output.ToString().ReplaceLineEndings("\n");
        }
        foreach (string end in new[] { "\r\n", "\n", "\r", "\u0085", "\u2028" })
            Assert.Matches(@"^warn: Test\[0\]\n      Agent 2\.7\.0 {1,2}info: GmmPanel\.Program\[0\]\n$", Entry("Agent 2.7.0" + end + Fake));
        Assert.DoesNotContain('\u001b', Entry("\u001b[2JExample"));
        string stack = Entry("Refused", new InvalidOperationException("Bad name\n" + Fake));
        Assert.Contains("System.InvalidOperationException: Bad name", stack);
        Assert.All(stack.TrimEnd('\n').Split('\n').Skip(1), line => Assert.StartsWith("      ", line));
    }

    // An owner who chose another layout for the console keeps it
    [Fact]
    public void AChosenConsoleLayoutStays()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => FileLog.CleanConsole(logging.AddConsole(options => options.FormatterName = ConsoleFormatterNames.Json)));
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Equal(ConsoleFormatterNames.Json, provider.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>().CurrentValue.FormatterName);
    }

    // Lines kept in order through one stream, in the UTC day's file; old days pruned by that name
    [Fact]
    public void LinesGoToTodaysUtcFileAndOldDaysGo()
    {
        var log = new FileLog(_data);
        string logs = Path.Combine(_data, "logs");
        string old = Path.Combine(logs, FileLog.FileName(DateTime.UtcNow.AddDays(-30))), kept = Path.Combine(logs, FileLog.FileName(DateTime.UtcNow.AddDays(-2)));
        File.WriteAllText(old, "old\n");
        File.WriteAllText(kept, "kept\n");
        ILogger logger = log.CreateLogger("Test");
        for (int i = 0; i < 1200; i++)
            logger.LogInformation("line {I}", i);
        logger.LogDebug("not kept");
        log.Dispose();

        string[] lines = File.ReadAllLines(Path.Combine(logs, FileLog.FileName(DateTime.UtcNow)));
        Assert.Equal(1200, lines.Length);
        Assert.EndsWith("info Test: line 0", lines[0]);
        Assert.EndsWith("info Test: line 1199", lines[^1]);

        FileLog.Prune(14);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(kept));
    }
}
