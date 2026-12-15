using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-24 review I-1 and M-2, at the two audit pages. A chore title a desk-1 user typed ("user 20 shift instance 300") must never make
/// the desk audit page, or its CSV, show another desk's person or shift: the Owner's cross-desk search still names them. And the CSV
/// says what its timestamps are: the screen shows local time, the file keeps UTC, so the header says so (M-2).
/// </summary>
public sealed class AuditPagesCrossDeskTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    private const string Typed = "Created chore 'user 20 shift instance 300' on 2026-12-18";

    public async Task InitializeAsync()
    {
        _w = await AuditPagesWorld.CreateAsync();
        _w.Db.ShiftTypes.Add(new ShiftType { Id = 6, Key = ShiftType.KEY_MORNING, Start = new TimeOnly(6, 0), End = new TimeOnly(14, 0), MoleculeId = 1, CompanyId = 2 });
        _w.Db.ShiftInstances.Add(new ShiftInstance { Id = 300, CompanyId = 2, ShiftTypeId = 6, WorkDate = new DateOnly(2026, 12, 17), Name = "Other Desk Shift", StaffingRequired = 1 });
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();
        await _w.AddAuditAsync(companyId: 1, description: Typed);
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    [Fact]
    public async Task DeskPage_ATypedReferenceToAnotherDesksPersonAndShift_IsShownExactlyAsStored()
    {
        var page = _w.AdminPage();

        await page.OnGetAsync();

        page.DescriptionFor(page.AuditLogs.Single()).Should().Be(Typed);
    }

    [Fact]
    public async Task DeskCsv_ATypedReferenceToAnotherDesksPersonAndShift_IsWrittenExactlyAsStored()
    {
        var (text, rows) = AuditPagesWorld.CsvOf(await _w.AdminPage().OnGetExportCsvAsync());

        rows[1][5].Should().Be(Typed);
        text.Should().NotContain("Gimel Other").And.NotContain("Other Desk Shift");
    }

    [Fact]
    public async Task OwnerSearch_NamesTheSamePersonAndShift_BecauseItsViewerSeesEveryDesk()
    {
        var page = _w.SearchPage();

        await page.OnGetAsync();

        page.DescriptionFor(page.AuditLogs.Single()).Should()
            .Be("Created chore 'Gimel Other (20) Other Desk Shift 2026-12-17 (300)' on 2026-12-18");
    }

    [Fact]
    public async Task BothCsvFiles_SayThatTheirTimestampsAreUtc()
    {
        var desk = AuditPagesWorld.CsvOf(await _w.AdminPage().OnGetExportCsvAsync()).Rows;
        var owner = AuditPagesWorld.CsvOf(await _w.SearchPage().OnGetExportCsvAsync()).Rows;

        desk[0][0].Should().Be("Timestamp (UTC)");
        owner[0][0].Should().Be("Timestamp (UTC)");
    }
}
