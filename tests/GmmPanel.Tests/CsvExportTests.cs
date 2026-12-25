using System.Text;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// CSV exports (the audit log and Moderate's lists) hold what players typed: names, reasons, chat. A cell a spreadsheet
// would run as a formula has to stay text
public class CsvExportTests
{
    [Theory]
    [InlineData("=HYPERLINK(\"https://example.com\")", "\"'=HYPERLINK(\"\"https://example.com\"\")\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("\tx", "\"'\tx\"")]
    [InlineData("\rx", "\"'\rx\"")]
    public void FormulasStayText(string value, string cell) => Assert.Equal(cell, Csv.Cell(value));

    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("Alex", "\"Alex\"")]
    [InlineData("say \"hi\", then go", "\"say \"\"hi\"\", then go\"")]
    [InlineData("a=b", "\"a=b\"")]   // Only the first character counts
    public void TextIsQuoted(string value, string cell) => Assert.Equal(cell, Csv.Cell(value));

    // A byte-order mark for Excel, the header, then a line per row
    [Fact]
    public void AFileIsItsHeaderAndRows()
    {
        byte[] file = Csv.File(new[] { "Player", "Reason" }, new[] { new[] { "Алекс", "=1+1" }, new[] { "Bo", "" } });
        Assert.Equal(Encoding.UTF8.GetPreamble(), file[..3]);
        Assert.Equal("\"Player\",\"Reason\"\r\n\"Алекс\",\"'=1+1\"\r\n\"Bo\",\"\"\r\n", Encoding.UTF8.GetString(file[3..]));
    }
}
