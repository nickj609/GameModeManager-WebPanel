using System.Globalization;
using System.Text;
using GmmPanel.Data;
using Microsoft.AspNetCore.Html;

namespace GmmPanel.Pages;

// Player-count graphs as plain SVG drawn on the server (no chart library, nothing for the CSP to refuse).
// The 5-minute samples are averaged into buckets (10 minutes for a day, an hour for a week) so the line reads as a trend,
// not as noise; the height is scaled to the busiest bucket, not the server's slots, so the shape fills the box. A missing
// bucket (the server was offline) breaks the line. The day and hour marks under it are added by panel.js, in each
// viewer's own time zone and language, from data-from / data-to / data-marks.
public static class Graph
{
    public static IHtmlContent Players(IReadOnlyList<(DateTimeOffset At, int Players, int Max)> samples, DateTimeOffset from, DateTimeOffset to,
        int width, int height, string css, string label)
    {
        double total = Math.Max(1, (to - from).TotalSeconds);
        bool week = total > 2 * 86400;
        TimeSpan bucket = week ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(10);
        int count = (int)Math.Ceiling(total / bucket.TotalSeconds);

        // Average per bucket; null where the server sent nothing (offline)
        var sum = new double[count];
        var n = new int[count];
        foreach (var s in samples)
        {
            if (s.At < from || s.At > to)
                continue;
            int i = Math.Min(count - 1, (int)((s.At - from).TotalSeconds / bucket.TotalSeconds));
            sum[i] += s.Players;
            n[i]++;
        }
        var value = new double?[count];
        for (int i = 0; i < count; i++)
            value[i] = n[i] > 0 ? sum[i] / n[i] : null;

        double peak = value.Max(v => v ?? 0);
        double top = Math.Max(1, peak * 1.15);   // A little headroom over the busiest bucket
        string X(int i) => ((i + 0.5) * bucket.TotalSeconds / total * width).ToString("0.#", CultureInfo.InvariantCulture);
        string Y(double players) => (height - 1 - players / top * (height - 6)).ToString("0.#", CultureInfo.InvariantCulture);

        var line = new StringBuilder();
        var area = new StringBuilder();
        int? runStart = null, runEnd = null;
        for (int i = 0; i < count; i++)
        {
            if (value[i] is not double v)
            {
                if (runStart != null)
                    area.Append($"L{X(runEnd!.Value)},{height} L{X(runStart.Value)},{height} Z ");
                runStart = null;
                continue;
            }
            if (runStart == null)
            {
                runStart = i;
                line.Append($"M{X(i)},{Y(v)} ");
                area.Append($"M{X(i)},{height} L{X(i)},{Y(v)} ");
            }
            else
            {
                line.Append($"L{X(i)},{Y(v)} ");
                area.Append($"L{X(i)},{Y(v)} ");
            }
            runEnd = i;
        }
        if (runStart != null)
            area.Append($"L{X(runEnd!.Value)},{height} L{X(runStart.Value)},{height} Z");

        return new HtmlString(
            $"<div class=\"graph-wrap\" data-from=\"{from.ToUnixTimeMilliseconds()}\" data-to=\"{to.ToUnixTimeMilliseconds()}\" data-marks=\"{(week ? "days" : "hours")}\">" +
            $"<svg class=\"{css}\" viewBox=\"0 0 {width} {height}\" preserveAspectRatio=\"none\" role=\"img\" aria-label=\"{System.Net.WebUtility.HtmlEncode(label)}\">" +
            (line.Length == 0 ? "" : $"<path class=\"area\" d=\"{area}\"/><path class=\"line\" d=\"{line}\"/>") +
            "</svg><div class=\"graph-axis\" aria-hidden=\"true\"></div></div>");
    }

    // A bar a day (a server's month: each day's busiest moment), plain SVG as the lines are: scaled to the busiest day, each
    // bar rounded at its top and standing on the baseline. A day the server sent nothing has no bar; one it was up and empty,
    // a sliver. A pointer on a day shows its date and peak (an SVG title, no script). Under it each Monday's date, in the
    // page's language (the panel's days). The picture is for eyes: the page gives screen readers the same numbers as a table
    public static IHtmlContent Days(IReadOnlyList<int?> peaks, DateOnly first, int width, int height)
    {
        int count = Math.Max(1, peaks.Count);
        double top = Math.Max(1, peaks.Max(p => p ?? 0));
        double slot = (double)width / count, bar = slot * 0.64;
        var bars = new StringBuilder();
        var axis = new StringBuilder();
        for (int i = 0; i < peaks.Count; i++)
        {
            DateOnly day = first.AddDays(i);
            if (peaks[i] is int peak)
            {
                double h = BarHeight(peak, top, height), x = i * slot + (slot - bar) / 2, y = height - h, r = Math.Min(2, h / 2);
                bars.Append($"<g><title>{Encode(Format.Day(day) + " · " + Lang.F("peak {0}", Lang.Num(peak)))}</title>")
                    .Append($"<rect class=\"hit\" x=\"{D(i * slot)}\" y=\"0\" width=\"{D(slot)}\" height=\"{height}\"/>")
                    .Append($"<path class=\"{(peak == 0 ? "bar idle" : "bar")}\" d=\"M{D(x)},{height} V{D(y + r)} Q{D(x)},{D(y)} {D(x + r)},{D(y)} H{D(x + bar - r)} Q{D(x + bar)},{D(y)} {D(x + bar)},{D(y + r)} V{height} Z\"/></g>");
            }
            // Not at the very ends, where the date would stick out of the box
            bool label = day.DayOfWeek == DayOfWeek.Monday && i > 1 && i < peaks.Count - 2;
            axis.Append(label ? $"<span>{Encode(Format.Day(day))}</span>" : "<span></span>");
        }
        return new HtmlString($"<div class=\"day-graph\"><svg class=\"day-bars\" viewBox=\"0 0 {width} {height}\" preserveAspectRatio=\"none\" aria-hidden=\"true\">{bars}</svg>" +
            $"<div class=\"day-axis\" aria-hidden=\"true\">{axis}</div></div>");
    }

    // A bar's height: its share of the busiest day, 2 at least so an empty day still shows, 4 spare at the top
    internal static double BarHeight(int peak, double top, int height) => Math.Max(2, peak / top * (height - 4));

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
