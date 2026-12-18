using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-26 (B3): the audit pages got a "Hide automatic change records" filter (<c>HideAutomatic</c>), and the entity filter stopped being case-sensitive.
/// <list type="bullet">
/// <item>The automatic capture writes one <c>Auto:{Entity}:{Operation}</c> row per saved entity; a person reading the log for what people DID can switch
/// those rows off. The screen, the page count and the CSV export share ONE filter (<c>AuditLogFilter</c>), so the file never lists what the screen hides.</item>
/// <item>The capture writes the entity types <c>company</c>, <c>molecule</c>, <c>area</c> (lower case), ten hand-written sites write <c>Company</c>,
/// <c>Molecule</c>, <c>Area</c>: choosing one entity in the dropdown must list both spellings, and the dropdown shows ONE entry.</item>
/// </list>
/// Real SQLite (the filter is translated to SQL).
/// </summary>
public sealed class AuditLogHideAutomaticTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync()
    {
        _w = await AuditPagesWorld.CreateAsync();
        await _w.AddAuditAsync(description: "auto modified", action: "Auto:ShiftType:Modified", entityType: "ShiftType");
        await _w.AddAuditAsync(description: "auto bulk", action: "Auto:Bulk", entityType: "Multiple");
        await _w.AddAuditAsync(description: "hand written color", action: "ShiftTypeColorChanged", entityType: "ShiftType");
        await _w.AddAuditAsync(description: "hand written test", action: "TestAction", entityType: "TestEntity");
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    [Fact]
    public async Task DeskPage_HideAutomatic_ListsOnlyTheHandWrittenRows()
    {
        var shown = _w.AdminPage();
        await shown.OnGetAsync();
        shown.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo("auto modified", "auto bulk", "hand written color", "hand written test");

        var hidden = _w.AdminPage();
        hidden.HideAutomatic = true;
        await hidden.OnGetAsync();

        hidden.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo("hand written color", "hand written test");
        hidden.TotalRecords.Should().Be(2, "the page count is the filtered count");
        hidden.Actions.Should().Contain("Auto:ShiftType:Modified", "the dropdown still lists every action that exists; the checkbox is what hides them");
    }

    [Fact]
    public async Task DeskPage_TheCsvHonoursHideAutomatic()
    {
        var shown = _w.AdminPage();
        var (_, allRows) = AuditPagesWorld.CsvOf(await shown.OnGetExportCsvAsync());
        allRows.Skip(1).Select(r => r[2]).Should().BeEquivalentTo("Auto:ShiftType:Modified", "Auto:Bulk", "ShiftTypeColorChanged", "TestAction");

        var hidden = _w.AdminPage();
        hidden.HideAutomatic = true;
        var (_, rows) = AuditPagesWorld.CsvOf(await hidden.OnGetExportCsvAsync());

        rows.Skip(1).Select(r => r[2]).Should().BeEquivalentTo("ShiftTypeColorChanged", "TestAction");
    }

    [Fact]
    public async Task OwnerSearch_HideAutomatic_ListsOnlyTheHandWrittenRows_AndTheCsvAgrees()
    {
        var hidden = _w.SearchPage();
        hidden.HideAutomatic = true;
        await hidden.OnGetAsync();
        var csv = _w.SearchPage();
        csv.HideAutomatic = true;
        var (_, rows) = AuditPagesWorld.CsvOf(await csv.OnGetExportCsvAsync());

        hidden.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo("hand written color", "hand written test");
        hidden.TotalRecords.Should().Be(2);
        rows.Skip(1).Select(r => r[3]).Should().BeEquivalentTo("ShiftTypeColorChanged", "TestAction");
    }

    [Fact]
    public async Task OnlyTheAutoPrefixIsHidden_AnActionThatMerelyContainsTheWordIsKept()
    {
        await _w.AddAuditAsync(description: "automation note", action: "AutomationRuleSaved", entityType: "TestEntity");
        await _w.AddAuditAsync(description: "mid word", action: "SomethingAuto:Else", entityType: "TestEntity");

        var page = _w.AdminPage();
        page.HideAutomatic = true;
        await page.OnGetAsync();

        page.AuditLogs.Select(a => a.Description).Should().Contain("automation note").And.Contain("mid word")
            .And.NotContain("auto modified").And.NotContain("auto bulk");
    }

    [Fact]
    public async Task TheEntityFilter_ListsBothSpellingsOfTheSameEntity()
    {
        await _w.AddAuditAsync(description: "hand written desk", action: "DeskRenamed", entityType: "Company");
        await _w.AddAuditAsync(description: "captured desk", action: "Auto:company:Modified", entityType: "company");
        await _w.AddAuditAsync(description: "a department", action: "DepartmentRenamed", entityType: "Department");

        foreach (var spelling in new[] { "Company", "company", "COMPANY" })
        {
            var page = _w.AdminPage();
            page.EntityType = spelling;
            await page.OnGetAsync();

            page.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo(
                new List<string> { "hand written desk", "captured desk" },
                $"the entity filter '{spelling}' must find the row however its type was spelled");
        }

        var owner = _w.SearchPage();
        owner.EntityType = "company";
        await owner.OnGetAsync();
        owner.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo("hand written desk", "captured desk");
    }

    [Fact]
    public async Task TheEntityDropdown_ShowsOneEntryForTwoSpellings()
    {
        await _w.AddAuditAsync(description: "hand written desk", action: "DeskRenamed", entityType: "Company");
        await _w.AddAuditAsync(description: "captured desk", action: "Auto:company:Modified", entityType: "company");

        var desk = _w.AdminPage();
        await desk.OnGetAsync();
        var owner = _w.SearchPage();
        await owner.OnGetAsync();

        desk.EntityTypes.Count(e => string.Equals(e, "company", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        owner.EntityTypes.Count(e => string.Equals(e, "company", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
    }
}
