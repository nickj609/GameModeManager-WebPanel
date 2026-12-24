using System.Globalization;
using System.Text;
using GmmPanel.Data;
using Microsoft.AspNetCore.Html;

namespace GmmPanel.Pages;

// Player-count graphs as plain SVG drawn on the server (no chart library, nothing for the CSP to refuse).
// The 5-minute samples go into buckets (10 minutes for a day, an hour for a week, 4 hours for a month), each its busiest
// sample, so the line's highest point is the peak its heading names. A bucket the server sent nothing in (offline) breaks
// the line. Two gridlines at round counts, labelled at the left, give the scale. panel.js adds the rest in each viewer's own
// time zone and language: the hour, day or week marks under it (data-marks), and a readout of the point under the pointer
// or the arrow keys (data-points: each bucket's count, empty where the server was offline).
public static class Graph
{
    // The gridlines' heights, as shares of the graph's from the bottom: the upper one at 80%, so a readout fits over the
    // line, the lower one halfway to it. site.css puts their labels at the same heights (.graph-y.y1, .graph-y.y2)
    internal const double GridTop = 0.8;
    private static int _fills;   // A gradient id for each graph drawn, so two on a page never share one

    public static IHtmlContent Players(IReadOnlyList<(DateTimeOffset At, int Players, int Max)> samples, DateTimeOffset from, DateTimeOffset to,
        int width, int height, string css, string label)
    {
        double total = Math.Max(1, (to - from).TotalSeconds);
        (TimeSpan bucket, string marks) = total <= 2 * 86400 ? (TimeSpan.FromMinutes(10), "hours")
            : total <= 10 * 86400 ? (TimeSpan.FromHours(1), "days")
            : (TimeSpan.FromHours(4), "weeks");
        int count = (int)Math.Ceiling(total / bucket.TotalSeconds);

        // Each bucket's busiest sample; null where the server sent nothing (offline)
        var value = new int?[count];
        foreach (var s in samples)
        {
            if (s.At < from || s.At > to)
                continue;
            int i = Math.Min(count - 1, (int)((s.At - from).TotalSeconds / bucket.TotalSeconds));
            value[i] = Math.Max(value[i] ?? 0, s.Players);
        }

        int step = Step(value.Max(v => v ?? 0));
        double top = 2 * step / GridTop;
        string X(double buckets) => D(Math.Min(width, buckets * bucket.TotalSeconds / total * width));
        string Y(double players) => D(height * (1 - players / top));

        // Each run of buckets with a count: from its first bucket's start to its last one's end, through each bucket's
        // middle, so a bucket alone still shows as a short step
        var line = new StringBuilder();
        var area = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (value[i] is not int first)
                continue;
            int end = i;
            while (end + 1 < count && value[end + 1] != null)
                end++;
            line.Append($"M{X(i)},{Y(first)}");
            area.Append($"M{X(i)},{height}V{Y(first)}");
            for (int j = i; j <= end; j++)
            {
                string point = $"L{X(j + 0.5)},{Y(value[j]!.Value)}";
                line.Append(point);
                area.Append(point);
            }
            line.Append($"L{X(end + 1)},{Y(value[end]!.Value)}");
            area.Append($"L{X(end + 1)},{Y(value[end]!.Value)}V{height}Z");
            i = end;
        }

        string fill = "graph-fill-" + Interlocked.Increment(ref _fills).ToString(CultureInfo.InvariantCulture);
        string points = string.Join(",", value.Select(v => v?.ToString(CultureInfo.InvariantCulture) ?? ""));
        return new HtmlString(
            $"<div class=\"graph-wrap\" data-from=\"{from.ToUnixTimeMilliseconds()}\" data-to=\"{to.ToUnixTimeMilliseconds()}\" data-marks=\"{marks}\" " +
            $"data-step=\"{(long)bucket.TotalMilliseconds}\" data-top=\"{D(top)}\" data-points=\"{points}\"><div class=\"graph-plot\">" +
            $"<svg class=\"{css}\" viewBox=\"0 0 {width} {height}\" preserveAspectRatio=\"none\" role=\"img\" aria-label=\"{Encode(label)}\">" +
            $"<defs><linearGradient id=\"{fill}\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0\" class=\"fill-top\"/><stop offset=\"1\" class=\"fill-end\"/></linearGradient></defs>" +
            $"<path class=\"grid\" d=\"M0,{Y(step)}H{width}M0,{Y(2 * step)}H{width}\"/>" +
            (line.Length == 0 ? "" : $"<path class=\"area\" fill=\"url(#{fill})\" d=\"{area}\"/><path class=\"line\" d=\"{line}\"/>") +
            $"</svg><span class=\"graph-y y1\" aria-hidden=\"true\">{Lang.Num(step)}</span><span class=\"graph-y y2\" aria-hidden=\"true\">{Lang.Num(2 * step)}</span>" +
            "</div><div class=\"graph-axis\" aria-hidden=\"true\"></div></div>");
    }

    // The gridlines' step: the smallest round count (1, 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25, 30, 40 ...) that reaches the
    // peak twice over, so the busiest point sits at or under the upper line. Tenths, so no rounding gets in
    internal static int Step(int peak)
    {
        for (long tens = 1; ; tens *= 10)
            foreach (long tenths in new long[] { 10, 12, 15, 20, 25, 30, 40, 50, 60, 80 })
                if (tenths * tens % 10 == 0 && tenths * tens >= 5L * peak)
                    return (int)(tenths * tens / 10);
    }

    // A player's last weeks, a square a day (Monday at the top, this week on the right), darker the longer they played; a
    // pointer on one shows its date and time. The days still to come stay empty. For eyes: the page says the total in words
    public static IHtmlContent Weeks(IReadOnlyDictionary<DateOnly, long> played, DateOnly today, int weeks)
    {
        DateOnly first = FirstOfWeeks(today, weeks);
        var cells = new StringBuilder();
        for (int i = 0; i < weeks * 7; i++)
        {
            DateOnly day = first.AddDays(i);
            if (day > today)
            {
                cells.Append("<span class=\"later\"></span>");
                continue;
            }
            long seconds = played.GetValueOrDefault(day);
            cells.Append($"<span class=\"l{Level(seconds)}\" title=\"{Encode(Format.Day(day) + " · " + Format.Hours(seconds))}\"></span>");
        }
        return new HtmlString($"<div class=\"act-grid\" aria-hidden=\"true\">{cells}</div>");
    }

    // The Monday the weeks start on: this week's, and the weeks before it
    public static DateOnly FirstOfWeeks(DateOnly today, int weeks) => today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7 * (weeks - 1));

    // How dark a day's square is: under a minute none, then under 1, 2 and 4 hours, then more
    internal static int Level(long seconds) => seconds < 60 ? 0 : seconds < 3600 ? 1 : seconds < 7200 ? 2 : seconds < 14400 ? 3 : 4;

    private static string D(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Encode(string text) => System.Net.WebUtility.HtmlEncode(text);
}
