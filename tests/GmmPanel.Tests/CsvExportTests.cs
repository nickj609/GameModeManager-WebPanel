using System.Reflection;

namespace GmmPanel.Tests;

// CSV exports (the audit log and Moderate's lists) hold what players typed: names, reasons, chat. A cell a spreadsheet
// would run as a formula has to stay text. Each page has its own private Cell; both are checked
public class CsvExportTests
{
    public static TheoryData<Type> Exports => new() { typeof(Pages.Audit.IndexModel), typeof(Pages.ModerateModel) };

    private static string Cell(Type page, string value) =>
        (string)page.GetMethod("Cell", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { value })!;

    [Theory]
    [MemberData(nameof(Exports))]
    public void FormulasStayText(Type page)
    {
        Assert.Equal("\"'=HYPERLINK(\"\"https://example.com\"\")\"", Cell(page, "=HYPERLINK(\"https://example.com\")"));
        Assert.Equal("\"'+1\"", Cell(page, "+1"));
        Assert.Equal("\"'-1\"", Cell(page, "-1"));
        Assert.Equal("\"'@SUM(A1)\"", Cell(page, "@SUM(A1)"));
        Assert.Equal("\"'\tx\"", Cell(page, "\tx"));
        Assert.Equal("\"'\rx\"", Cell(page, "\rx"));
    }

    [Theory]
    [MemberData(nameof(Exports))]
    public void TextIsQuoted(Type page)
    {
        Assert.Equal("\"\"", Cell(page, ""));
        Assert.Equal("\"Alex\"", Cell(page, "Alex"));
        Assert.Equal("\"say \"\"hi\"\", then go\"", Cell(page, "say \"hi\", then go"));
        Assert.Equal("\"a=b\"", Cell(page, "a=b"));   // Only the first character counts
    }
}
