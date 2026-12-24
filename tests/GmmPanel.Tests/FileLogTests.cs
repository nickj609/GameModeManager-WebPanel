using GmmPanel.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
