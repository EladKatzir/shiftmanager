using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-24 (O9a display time, N12 page defects): the two audit pages (the desk page and the Owner search) on a real SQLite
/// database. Inactive people stay selectable in the person filter, the action and entity-type dropdowns cost ONE distinct
/// query, the screen and the CSV search the same fields, and the details toggle is a keyboard-operable button.
/// </summary>
public sealed class AuditLogPageFixesTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync() => _w = await AuditPagesWorld.CreateAsync();

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private int DistinctQueriesOnAuditLogs() =>
        _w.Counter.Commands.Count(sql => sql.Contains("DISTINCT", StringComparison.OrdinalIgnoreCase)
                                         && sql.Contains("\"AuditLogs\"", StringComparison.Ordinal));

    // ---- the person filter ------------------------------------------------------------------------------------------

    [Fact]
    public async Task DeskPage_PersonFilter_ListsInactivePeopleToo()
    {
        var page = _w.AdminPage();

        await page.OnGetAsync();

        page.Users.Select(u => u.Id).Should().Contain(new[] { AuditPagesWorld.ActiveUser, AuditPagesWorld.InactiveUser },
            "an inactive person's rows are still in the log, so he must be selectable");
        page.Users.Select(u => u.Id).Should().NotContain(AuditPagesWorld.OtherDeskUser, "the desk page stays tenant-scoped");
    }

    [Fact]
    public async Task OwnerSearch_PersonFilter_ListsInactivePeopleToo_OfEveryDesk()
    {
        var page = _w.SearchPage();

        await page.OnGetAsync();

        page.Users.Select(u => u.Id).Should().Contain(new[]
        {
            AuditPagesWorld.ActiveUser, AuditPagesWorld.InactiveUser, AuditPagesWorld.OtherDeskUser
        });
    }

    // ---- one distinct query for the dropdowns -----------------------------------------------------------------------

    [Fact]
    public async Task DeskPage_ActionAndEntityTypeDropdowns_ComeFromOneDistinctQuery()
    {
        await _w.AddAuditAsync(action: "BAction", entityType: "Zebra");
        await _w.AddAuditAsync(action: "AAction", entityType: "Apple");
        await _w.AddAuditAsync(action: "AAction", entityType: "Zebra");
        var page = _w.AdminPage();
        _w.Counter.Reset();

        await page.OnGetAsync();

        DistinctQueriesOnAuditLogs().Should().Be(1, "the two dropdowns share one SELECT DISTINCT, not one each");
        page.Actions.Should().Equal("AAction", "BAction");
        page.EntityTypes.Should().Equal("Apple", "Zebra");
    }

    [Fact]
    public async Task OwnerSearch_ActionAndEntityTypeDropdowns_ComeFromOneDistinctQuery()
    {
        await _w.AddAuditAsync(companyId: 1, action: "BAction", entityType: "Zebra");
        await _w.AddAuditAsync(companyId: 2, action: "AAction", entityType: "Apple");
        var page = _w.SearchPage();
        _w.Counter.Reset();

        await page.OnGetAsync();

        DistinctQueriesOnAuditLogs().Should().Be(1);
        page.Actions.Should().Equal("AAction", "BAction");
        page.EntityTypes.Should().Equal("Apple", "Zebra");
    }

    // ---- the screen and the file search the same fields -------------------------------------------------------------

    [Theory]
    [InlineData("Zed Match")]       // the actor's name
    [InlineData("zed@test")]        // the actor's e-mail
    public async Task DeskPage_TheCsvSearchesTheSameFieldsAsTheScreen(string term)
    {
        await _w.AddAuditAsync(description: "Something unrelated", userDisplayName: "Zed Match", userEmail: "zed@test");
        await _w.AddAuditAsync(description: "Another unrelated row");
        var screen = _w.AdminPage();
        screen.SearchTerm = term;
        await screen.OnGetAsync();
        var csvPage = _w.AdminPage();
        csvPage.SearchTerm = term;

        var (_, rows) = AuditPagesWorld.CsvOf(await csvPage.OnGetExportCsvAsync());

        screen.AuditLogs.Should().ContainSingle("the screen finds the row by the actor's name or e-mail");
        rows.Skip(1).Should().HaveCount(screen.AuditLogs.Count, "the CSV holds exactly the rows the screen shows");
    }

    [Fact]
    public async Task OwnerSearch_TheCsvSearchesTheSameFieldsAsTheScreen_IncludingDetails()
    {
        await _w.AddAuditAsync(companyId: 2, description: "Row with details", details: "marker-in-details-only");
        await _w.AddAuditAsync(companyId: 2, description: "Other row");
        var screen = _w.SearchPage();
        screen.SearchTerm = "marker-in-details-only";
        await screen.OnGetAsync();
        var csvPage = _w.SearchPage();
        csvPage.SearchTerm = "marker-in-details-only";

        var (_, rows) = AuditPagesWorld.CsvOf(await csvPage.OnGetExportCsvAsync());

        screen.AuditLogs.Should().ContainSingle();
        rows.Skip(1).Should().HaveCount(1, "the screen searches Details, so the file must too");
    }

    // ---- the details toggle -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Pages", "Admin", "AuditLog.cshtml")]
    [InlineData("Pages", "Owner", "Hub", "AuditSearch.cshtml")]
    public void TheDetailsToggle_IsAButtonWithAriaExpanded_NotAMouseOnlyRowClick(params string[] path)
    {
        var markup = CssTestHelpers.ReadRepoFile(path);

        markup.Should().NotContain("onclick=\"toggleDetails", "a table row with an onclick is mouse-only");
        markup.Should().NotContain("function toggleDetails", "one delegated handler replaces a script per row");
        markup.Should().Contain("<button type=\"button\"").And.Contain("aria-expanded=\"false\"").And.Contain("aria-controls=\"details");
    }
}
