using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-24 acceptance (O9a, display time): the owner's old row "Assigned user 662 to shift instance 126" reads with names on both
/// audit pages and in both CSV files, the stored row is untouched, and the names are encoded for the medium they are shown in.
/// </summary>
public sealed class AuditLogPageNamesOldRowsTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync()
    {
        _w = await AuditPagesWorld.CreateAsync();
        _w.Db.Users.Add(new AppUser { Id = 662, Email = "p662@test", DisplayName = "=cmd|' /C calc'!A0", CompanyId = 2, IsActive = true });
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private const string OldRow = "Assigned user 662 to shift instance 100";
    private const string Named = "Assigned =cmd|' /C calc'!A0 (662) to Named Shift 2026-12-15 (100)";

    [Fact]
    public async Task DeskPage_ShowsTheOldRowWithNames_AndKeepsTheStoredText()
    {
        await _w.AddAuditAsync(description: OldRow);
        var page = _w.AdminPage();

        await page.OnGetAsync();

        var log = page.AuditLogs.Should().ContainSingle().Subject;
        page.DescriptionFor(log).Should().Be(Named);
        log.Description.Should().Be(OldRow, "the stored row is never rewritten");
    }

    [Fact]
    public async Task OwnerSearch_ShowsTheOldRowWithNames_AndKeepsTheStoredText()
    {
        await _w.AddAuditAsync(companyId: 2, description: OldRow);
        var page = _w.SearchPage();

        await page.OnGetAsync();

        var log = page.AuditLogs.Should().ContainSingle().Subject;
        page.DescriptionFor(log).Should().Be(Named);
        log.Description.Should().Be(OldRow);
    }

    [Fact]
    public async Task ARowWithNothingToName_ShowsItsStoredText()
    {
        await _w.AddAuditAsync(description: "Assigned Talia Katz (618) to Morning Shift 2026-12-15 (121)");
        var page = _w.AdminPage();

        await page.OnGetAsync();

        page.DescriptionFor(page.AuditLogs.Single()).Should().Be("Assigned Talia Katz (618) to Morning Shift 2026-12-15 (121)");
    }

    [Fact]
    public async Task TheCsvFilesCarryTheNamedText_AndTheFormulaGuardIsAppliedAfterTheNameIsInserted()
    {
        await _w.AddAuditAsync(description: OldRow);
        await _w.AddAuditAsync(companyId: 2, description: "user 662 logged out");

        var desk = AuditPagesWorld.CsvOf(await _w.AdminPage().OnGetExportCsvAsync()).Rows;
        var owner = AuditPagesWorld.CsvOf(await _w.SearchPage().OnGetExportCsvAsync()).Rows;

        desk[1][5].Should().Be(Named);
        owner.Skip(1).Select(r => r[6]).Should().Contain(Named)
            .And.Contain("'=cmd|' /C calc'!A0 (662) logged out", "a described row that now STARTS with a formula character is neutralised");
    }

    [Theory]
    [InlineData("Pages", "Admin", "AuditLog.cshtml")]
    [InlineData("Pages", "Owner", "Hub", "AuditSearch.cshtml")]
    public void TheViewsShowTheNamedText_ThroughRazorEncoding(params string[] path)
    {
        var markup = CssTestHelpers.ReadRepoFile(path);

        markup.Should().Contain("@Model.DescriptionFor(log)");
        markup.Should().NotContain("@log.Description");
        markup.Should().NotContain("Html.Raw(Model.DescriptionFor", "a name is data: Razor must HTML-encode it");
    }
}
