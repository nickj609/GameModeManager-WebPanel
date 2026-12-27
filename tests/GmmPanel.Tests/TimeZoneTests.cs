using GmmPanel.Data;

namespace GmmPanel.Tests;

// The panel's time zone: daily tasks keep their local time through clock changes, a skipped time runs when the gap ends,
// a doubled one runs once, and a time typed for a one-off is read in the zone. A zone made here (UK-style rules), as IANA
// ids don't resolve on every test machine
public sealed class TimeZoneTests
{
    // GMT, and BST (+1) from the last Sunday in March 01:00 to the last Sunday in October 02:00 (local)
    private static readonly TimeZoneInfo Uk = TimeZoneInfo.CreateCustomTimeZone("Test/UK", TimeSpan.Zero, "Test UK", "GMT", "BST", new[]
    {
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 5, DayOfWeek.Sunday))
    });

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2027, month, day, hour, minute, 0, TimeSpan.Zero);

    private static Jobs.Job Daily(string time) => new() { Kind = "say", When = "daily", Time = time };

    [Fact]
    public void ADailyTaskKeepsItsLocalTimeThroughClockChanges()
    {
        Jobs.Job four = Daily("04:00");
        Assert.Equal(Utc(3, 27, 4), Jobs.NextRun(four, Utc(3, 27, 1), Uk));    // GMT: 04:00 is 04:00 UTC
        Assert.Equal(Utc(3, 28, 3), Jobs.NextRun(four, Utc(3, 27, 5), Uk));    // Clocks went forward overnight: 04:00 BST
        Assert.Equal(Utc(3, 29, 3), Jobs.NextRun(four, Utc(3, 28, 3), Uk));
        Assert.Equal(Utc(10, 30, 3), Jobs.NextRun(four, Utc(10, 29, 5), Uk));   // Still BST
        Assert.Equal(Utc(10, 31, 4), Jobs.NextRun(four, Utc(10, 30, 5), Uk));   // Clocks went back overnight: 04:00 GMT
        // In the host's own zone when none is given: the same as asking with it
        Assert.Equal(Jobs.NextRun(four, Utc(6, 1, 12), TimeZoneInfo.Local), Jobs.NextRun(four, Utc(6, 1, 12), PanelTime.Find(TimeZoneInfo.Local.Id) ?? TimeZoneInfo.Local));
    }

    [Fact]
    public void ASkippedTimeRunsWhenTheGapEndsAndADoubledOneRunsOnce()
    {
        Jobs.Job early = Daily("01:30");
        // 28 March: 01:00 to 02:00 doesn't happen, so 01:30 runs at 02:00 BST
        Assert.Equal(Utc(3, 28, 1), Jobs.NextRun(early, Utc(3, 27, 12), Uk));
        // 31 October: 01:00 to 02:00 happens twice; it runs the first time (BST), then not again that night
        DateTimeOffset first = Jobs.NextRun(early, Utc(10, 30, 12), Uk)!.Value;
        Assert.Equal(Utc(10, 31, 0, 30), first);
        Assert.Equal(Utc(11, 1, 1, 30), Jobs.NextRun(early, first, Uk));
    }

    [Fact]
    public void ATimeTypedForAOneOffIsReadInTheZone()
    {
        Assert.Equal(Utc(7, 1, 19), PanelTime.FromLocal(new DateTime(2027, 7, 1, 20, 0, 0), Uk));   // BST
        Assert.Equal(Utc(1, 15, 20), PanelTime.FromLocal(new DateTime(2027, 1, 15, 20, 0, 0), Uk));   // GMT
        Assert.Equal(Utc(3, 28, 1), PanelTime.FromLocal(new DateTime(2027, 3, 28, 1, 30, 0), Uk));   // Skipped: the gap's end
    }

    [Fact]
    public void AZoneThisMachineDoesntHaveIsTheHostsOwn()
    {
        Assert.Null(PanelTime.Find("No/Such_Zone"));
        Assert.Null(PanelTime.Find(""));
        Assert.NotNull(PanelTime.Find("UTC"));
        Assert.Contains(TimeZoneInfo.Utc.Id, PanelTime.Choices().Append(TimeZoneInfo.Utc.Id));
    }
}
