using System.Text;

namespace GmmPanel.Data;

// CSV for the exports (Moderate's lists, the audit log). They hold what players typed, so a cell a spreadsheet would run as
// a formula stays text
public static class Csv
{
    public const string Type = "text/csv; charset=utf-8";

    // Quoted, quotes doubled, and a leading = + - @ made harmless
    public static string Cell(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    // The whole file, with a byte-order mark so Excel reads it as UTF-8
    public static byte[] File(IEnumerable<string> header, IEnumerable<IEnumerable<string>> rows)
    {
        var csv = new StringBuilder();
        foreach (IEnumerable<string> line in rows.Prepend(header))
            csv.AppendJoin(',', line.Select(Cell)).Append("\r\n");
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
    }
}
