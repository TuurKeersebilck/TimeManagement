using TimeManagementBackend.Helpers;

namespace TimeManagementBackend.Tests.Helpers;

/// <summary>Text that people type, in a file that a spreadsheet opens.</summary>
public class PayrollCsvTests
{
    private static string Export(string name) => PayrollCsv.Write(
        [new PayrollCsv.DayRow(new DateOnly(2026, 3, 2), name, 480, 0, "", null, false)], []);

    [Theory]
    [InlineData("Emma\rExtra", "\"Emma\rExtra\"")]
    [InlineData("Emma\nExtra", "\"Emma\nExtra\"")]
    [InlineData("Emma;Extra", "\"Emma;Extra\"")]
    [InlineData("Emma \"E\"", "\"Emma \"\"E\"\"\"")]
    public void TextStaysInItsOwnCell(string name, string cell) => Assert.Contains($";Monday;{cell};8;", Export(name));

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\t=1+1", "'\t=1+1")]
    [InlineData("\r=1+1", "\"'\r=1+1\"")]
    public void TextCannotRunAsAFormula(string name, string cell) => Assert.Contains($";Monday;{cell};8;", Export(name));

    [Theory]
    [InlineData("Emma Employee")]
    [InlineData("Zoë D'Hondt-Özgür")]
    public void OrdinaryNamesStayAsTheyAre(string name) => Assert.Contains($";Monday;{name};8;", Export(name));
}
