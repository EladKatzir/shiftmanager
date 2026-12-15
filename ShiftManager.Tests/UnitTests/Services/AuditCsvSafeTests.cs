using FluentAssertions;
using ShiftManager.Pages.Admin;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>PT-24 (N12): the one shared CSV field guard (extracted from the Justice analytics export, not copied).</summary>
public sealed class AuditCsvSafeTests
{
    [Theory]
    [InlineData("plain", "\"plain\"")]
    [InlineData("", "\"\"")]
    [InlineData("Smith, \"Bob\"", "\"Smith, \"\"Bob\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("a=b", "\"a=b\"")]            // only a LEADING formula character matters
    [InlineData("1-2", "\"1-2\"")]
    public void Field_QuotesAndDoublesQuotes_AndLeavesAnInnerFormulaCharacterAlone(string raw, string expected)
        => CsvSafe.Field(raw).Should().Be(expected);

    [Fact]
    public void Field_NullIsAnEmptyCell()
        => CsvSafe.Field(null).Should().Be("\"\"");

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("@SUM(A1)")]
    [InlineData("\tcmd")]
    [InlineData("\rcmd")]
    public void Field_NeutralisesALeadingFormulaCharacterWithAQuotePrefix(string raw)
        => CsvSafe.Field(raw).Should().Be("\"'" + raw.Replace("\"", "\"\"") + "\"");

    [Theory]
    [InlineData("=1+1")]
    [InlineData("Smith, \"Bob\"")]
    [InlineData("plain")]
    [InlineData("")]
    public void TheJusticeExportUsesTheSameGuard(string raw)
        => AnalyticsModel.CsvText(raw).Should().Be(CsvSafe.Field(raw));
}
