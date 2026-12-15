using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-24 (N12): what the two audit CSV exports write. A display name like <c>Smith, "Bob"</c> must stay ONE cell, and a text
/// field that starts with a formula character (<c>= + - @</c>) must be neutralised with a leading quote so Excel never runs it.
/// The files are parsed back with a real CSV reader, so what is asserted is what Excel/Sheets read.
/// </summary>
public sealed class AuditCsvExportSafetyTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync() => _w = await AuditPagesWorld.CreateAsync();

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private const string TrickyName = "Smith, \"Bob\"";

    [Fact]
    public async Task DeskPage_ADisplayNameWithACommaAndQuotes_IsOneEscapedCell()
    {
        await _w.AddAuditAsync(userDisplayName: TrickyName, description: "Plain");

        var (_, rows) = AuditPagesWorld.CsvOf(await _w.AdminPage().OnGetExportCsvAsync());

        rows.Should().HaveCount(2, "a header and one row");
        rows[1].Should().HaveCount(rows[0].Count, "a comma inside a name must not split the row into more cells");
        rows[1][1].Should().Be(TrickyName);
    }

    [Fact]
    public async Task OwnerSearch_ADisplayNameWithACommaAndQuotes_IsOneEscapedCell()
    {
        await _w.AddAuditAsync(companyId: 2, userDisplayName: TrickyName, description: "Plain");

        var (_, rows) = AuditPagesWorld.CsvOf(await _w.SearchPage().OnGetExportCsvAsync());

        rows.Should().HaveCount(2);
        rows[1].Should().HaveCount(rows[0].Count);
        rows[1][1].Should().Be(TrickyName);
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://evil\",\"x\")")]
    [InlineData("+1+1")]
    [InlineData("-2+3")]
    [InlineData("@SUM(1,1)")]
    public async Task DeskPage_ATextFieldThatStartsWithAFormulaCharacter_GetsALeadingQuote(string hostile)
    {
        await _w.AddAuditAsync(description: hostile, userDisplayName: hostile, action: hostile, entityType: hostile);

        var (_, rows) = AuditPagesWorld.CsvOf(await _w.AdminPage().OnGetExportCsvAsync());

        var row = rows[1];
        // columns: Timestamp,User,Action,Entity Type,Entity ID,Description,IP Address
        foreach (var column in new[] { 1, 2, 3, 5 })
            row[column].Should().Be("'" + hostile, $"column {rows[0][column]} must not start a formula");
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://evil\",\"x\")")]
    [InlineData("+1+1")]
    [InlineData("-2+3")]
    [InlineData("@SUM(1,1)")]
    public async Task OwnerSearch_ATextFieldThatStartsWithAFormulaCharacter_GetsALeadingQuote(string hostile)
    {
        await _w.AddAuditAsync(companyId: 2, description: hostile, userDisplayName: hostile, userEmail: hostile, action: hostile, entityType: hostile);

        var (_, rows) = AuditPagesWorld.CsvOf(await _w.SearchPage().OnGetExportCsvAsync());

        var row = rows[1];
        // columns: Timestamp,User,Email,Action,Entity Type,Entity ID,Description,IP Address,Company ID
        foreach (var column in new[] { 1, 2, 3, 4, 6 })
            row[column].Should().Be("'" + hostile, $"column {rows[0][column]} must not start a formula");
    }

    [Fact]
    public async Task APlainField_IsNotChanged()
    {
        await _w.AddAuditAsync(description: "Assigned a person to a shift");

        var (_, rows) = AuditPagesWorld.CsvOf(await _w.AdminPage().OnGetExportCsvAsync());

        rows[1][5].Should().Be("Assigned a person to a shift");
    }
}
