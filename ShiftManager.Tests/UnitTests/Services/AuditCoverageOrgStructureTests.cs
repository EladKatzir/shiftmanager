using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using OrgIndex = ShiftManager.Pages.Admin.Organization.IndexModel;
using SetupTasksIndex = ShiftManager.Pages.Admin.SetupTasks.IndexModel;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-25b (O9, sweep 8.B "Org structure"): creating, renaming and deleting a desk or a department, changing a molecule's approval
/// threshold or an area's defaults, and working a setup task leave ONE readable audit row each - who did it, to what, and for a rename
/// from what to what. The handlers are run for real over SQLite with the recording audit double (<see cref="PageAuditKit"/>); a refused
/// or empty-handed call writes no row. The Area palette and the Stores page are covered by source pins at the end of this file only
/// (see the note there): they are implemented, not behaviourally tested.
/// </summary>
public sealed class AuditCoverageOrgStructureTests : IDisposable
{
    private const int Owner = 1;

    private readonly PageAuditKit _kit = new();

    public AuditCoverageOrgStructureTests()
    {
        _kit.AddUser(Owner, "the-owner", role: UserRole.Owner);
        _kit.Db.Areas.Add(new Area { Id = 3, ProjectId = 1, Name = "North", DisplayName = "North Area" });
        _kit.Db.Molecules.AddRange(
            new Molecule { Id = 5, AreaId = 3, Name = "Workforce", DisplayName = "Workforce", Type = MoleculeType.Workforce },
            new Molecule { Id = 6, AreaId = 3, Name = "TechMol", DisplayName = "Tech", Type = MoleculeType.Tech });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
        _kit.Double<IGrantService>().Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(),
            It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        // The desk pages now require the grant over the desk (or administrator); this test is about the audit rows, so the actor is an administrator.
        _kit.Double<IGrantService>().Setup(g => g.HasGrantAsync(It.IsAny<int>(), "AdminAccess")).ReturnsAsync(true);
    }

    public void Dispose() => _kit.Dispose();

    private RecordedAudit TheRow(string action, string entityType)
    {
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be(action);
        row.EntityType.Should().Be(entityType);
        row.ActorId.Should().Be(Owner);
        return row;
    }

    // ---------------------------------------------------------------- Admin / Companies

    private CompaniesModel Companies() => _kit.Page<CompaniesModel>(Owner);

    [Fact]
    public async Task Companies_Add_WritesOneRow_WithTheDeskNamed_AndNoManagerData()
    {
        var page = Companies();
        page.CompanyName = "Gamma";
        page.CompanySlug = "gamma-desk";
        page.CompanyDisplayName = "Gamma";
        page.SelectedMoleculeId = 0;
        page.ManagerEmail = "gamma.manager@pt25b.test";
        page.ManagerDisplayName = "Gamma Manager";
        page.ManagerPassword = "Sentinel-Pwd-9z!";

        var result = await page.OnPostAddCompanyAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        var created = await _kit.Db.Companies.AsNoTracking().SingleAsync(c => c.Slug == "gamma-desk");
        var row = TheRow("DeskCreated", "Company");
        row.EntityId.Should().Be(created.Id);
        row.Description.Should().Be($"Created desk Gamma ({created.Id})");
        (row.Description + row.Details).ToUpperInvariant().Should().NotContain("SENTINEL-PWD").And.NotContain("GAMMA.MANAGER").And.NotContain("GAMMA MANAGER");
    }

    [Fact]
    public async Task Companies_Add_WithoutAName_WritesNoRow()
    {
        var page = Companies();
        page.CompanyName = " ";
        page.CompanySlug = "x";

        var result = await page.OnPostAddCompanyAsync();

        result.Should().BeOfType<PageResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Companies_Rename_WritesOneRow_FromWhatToWhat()
    {
        var page = Companies();
        page.RenameCompanyId = 2;
        page.NewCompanyName = "Desk Two Renamed";

        await page.OnPostRenameCompanyAsync();

        var row = TheRow("DeskRenamed", "Company");
        row.EntityId.Should().Be(2);
        row.Description.Should().Be("Renamed desk DeskTwo (2) to Desk Two Renamed");
    }

    [Fact]
    public async Task Companies_Rename_OfAMissingDesk_WritesNoRow()
    {
        var page = Companies();
        page.RenameCompanyId = 999;
        page.NewCompanyName = "x";

        await page.OnPostRenameCompanyAsync();

        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Companies_Delete_WritesOneRow()
    {
        await Companies().OnPostDeleteCompanyAsync(2);

        var row = TheRow("DeskDeleted", "Company");
        row.EntityId.Should().Be(2);
        row.Description.Should().Be("Deleted desk DeskTwo (2)");
        (await _kit.Db.Companies.AnyAsync(c => c.Id == 2)).Should().BeFalse();
    }

    [Fact]
    public async Task Companies_Delete_OfADeskWithAnOwner_WritesNoRow()
    {
        _kit.AddUser(20, "second-owner", companyId: 2, role: UserRole.Owner);

        await Companies().OnPostDeleteCompanyAsync(2);

        _kit.Audit.Entries.Should().BeEmpty();
        (await _kit.Db.Companies.AnyAsync(c => c.Id == 2)).Should().BeTrue();
    }

    // ---------------------------------------------------------------- Admin / Organization (hierarchy page)

    private OrgIndex Org() => _kit.Page<OrgIndex>(Owner);

    [Fact]
    public async Task Org_AddDesk_WritesOneRow_WithTheMoleculeNamed()
    {
        var page = Org();
        page.ParentMoleculeId = 5;
        page.EntityName = "Gamma";

        await page.OnPostAddCompanyAsync();

        var created = await _kit.Db.Companies.AsNoTracking().SingleAsync(c => c.Name == "Gamma");
        var row = TheRow("DeskCreated", "Company");
        row.EntityId.Should().Be(created.Id);
        row.Description.Should().Be($"Created desk Gamma ({created.Id}) in molecule Workforce (5)");
    }

    [Fact]
    public async Task Org_AddDesk_ToATechMolecule_WritesNoRow()
    {
        var page = Org();
        page.ParentMoleculeId = 6;
        page.EntityName = "Gamma";

        await page.OnPostAddCompanyAsync();

        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Org_RenameDesk_WritesOneRow_FromWhatToWhat()
    {
        var page = Org();
        page.EntityId = 1;
        page.EntityName = "Renamed";

        await page.OnPostRenameCompanyAsync();

        var row = TheRow("DeskRenamed", "Company");
        row.EntityId.Should().Be(1);
        row.Description.Should().Be("Renamed desk DeskOne (1) to Renamed");
    }

    [Fact]
    public async Task Org_DeleteDesk_WritesOneRow()
    {
        await _kit.Db.Companies.Where(c => c.Id == 2).ExecuteUpdateAsync(s => s.SetProperty(c => c.MoleculeId, 5));
        var page = Org();
        page.EntityId = 2;

        await page.OnPostDeleteCompanyAsync();

        var row = TheRow("DeskDeleted", "Company");
        row.EntityId.Should().Be(2);
        row.Description.Should().Be("Deleted desk DeskTwo (2)");
    }

    [Fact]
    public async Task Org_DeleteDesk_WithActiveUsers_WritesNoRow()
    {
        var page = Org();
        page.EntityId = 1;   // desk 1 holds the active owner

        await page.OnPostDeleteCompanyAsync();

        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Org_AddDepartment_WritesOneRow_WithTheMoleculeNamed()
    {
        var page = Org();
        page.ParentMoleculeId = 6;
        page.EntityName = "Ops";

        await page.OnPostAddDepartmentAsync();

        var created = await _kit.Db.Departments.AsNoTracking().SingleAsync(d => d.Name == "Ops");
        var row = TheRow("DepartmentCreated", "Department");
        row.EntityId.Should().Be(created.Id);
        row.Description.Should().Be($"Created department Ops ({created.Id}) in molecule Tech (6)");
    }

    [Fact]
    public async Task Org_RenameDepartment_WritesOneRow_FromWhatToWhat()
    {
        _kit.Db.Departments.Add(new Department { Id = 1, MoleculeId = 6, Name = "Ops", DisplayName = "Ops" });
        await _kit.Db.SaveChangesAsync();
        var page = Org();
        page.EntityId = 1;
        page.EntityName = "Operations";

        await page.OnPostRenameDepartmentAsync();

        var row = TheRow("DepartmentRenamed", "Department");
        row.EntityId.Should().Be(1);
        row.Description.Should().Be("Renamed department Ops (1) to Operations");
    }

    [Fact]
    public async Task Org_DeleteDepartment_WritesOneRow()
    {
        _kit.Db.Departments.Add(new Department { Id = 1, MoleculeId = 6, Name = "Ops", DisplayName = "Ops" });
        await _kit.Db.SaveChangesAsync();
        var page = Org();
        page.EntityId = 1;

        await page.OnPostDeleteDepartmentAsync();

        var row = TheRow("DepartmentDeleted", "Department");
        row.EntityId.Should().Be(1);
        row.Description.Should().Be("Deleted department Ops (1)");
    }

    // ---------------------------------------------------------------- Molecule approval settings

    [Fact]
    public async Task ApprovalSettings_Save_WritesOneRow_WithTheOldValue()
    {
        _kit.Db.RoleTemplates.Add(new RoleTemplate { Id = 900, Key = "MoleculeAdmin", NameKey = "n", DescriptionKey = "d" });
        await _kit.Db.Users.Where(u => u.Id == Owner).ExecuteUpdateAsync(s => s.SetProperty(u => u.RoleTemplateId, 900));
        await _kit.Db.SaveChangesAsync();

        var first = _kit.Page<ShiftManager.Pages.Admin.Molecules.ApprovalSettingsModel>(Owner);
        first.MoleculeId = 5;
        first.DualApprovalDayThreshold = 14;
        await first.OnPostAsync();
        var second = _kit.Page<ShiftManager.Pages.Admin.Molecules.ApprovalSettingsModel>(Owner);
        second.MoleculeId = 5;
        second.DualApprovalDayThreshold = 21;
        await second.OnPostAsync();

        _kit.Audit.Entries.Should().HaveCount(2);
        _kit.Audit.Entries[0].Action.Should().Be("ApprovalSettingsChanged");
        _kit.Audit.Entries[0].EntityType.Should().Be("Molecule");
        _kit.Audit.Entries[0].EntityId.Should().Be(5);
        _kit.Audit.Entries[0].Description.Should().Be("Set the dual-approval threshold of molecule Workforce (5) to 14 days (was the default, 7)");
        _kit.Audit.Entries[1].Description.Should().Be("Set the dual-approval threshold of molecule Workforce (5) to 21 days (was 14)");
    }

    [Fact]
    public async Task ApprovalSettings_Save_ByAPersonWhoMayNotEdit_WritesNoRow()
    {
        var page = _kit.Page<ShiftManager.Pages.Admin.Molecules.ApprovalSettingsModel>(Owner);   // no MoleculeAdmin/Director template
        page.MoleculeId = 5;
        page.DualApprovalDayThreshold = 14;

        var result = await page.OnPostAsync();

        result.Should().BeOfType<ForbidResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- Area defaults

    [Fact]
    public async Task AreaConfig_Save_WritesOneRow_WithTheOldValues()
    {
        var first = _kit.Page<AreaConfigModel>(Owner);
        first.EditAreaId = 3;
        first.DefaultRestHours = 10;
        first.DefaultWeeklyCap = 50;
        await first.OnPostUpdateSettingsAsync();
        var second = _kit.Page<AreaConfigModel>(Owner);
        second.EditAreaId = 3;
        second.DefaultRestHours = 11;
        second.DefaultWeeklyCap = 55;
        await second.OnPostUpdateSettingsAsync();

        _kit.Audit.Entries.Should().HaveCount(2);
        _kit.Audit.Entries.Should().OnlyContain(e => e.Action == "AreaSettingsChanged" && e.EntityType == "Area" && e.EntityId == 3 && e.ActorId == Owner);
        _kit.Audit.Entries[0].Description.Should().Be("Set the defaults of area North Area (3): rest hours 10, weekly cap 50");
        _kit.Audit.Entries[1].Description.Should().Be("Set the defaults of area North Area (3): rest hours 11 (was 10), weekly cap 55 (was 50)");
    }

    [Fact]
    public async Task AreaConfig_Save_WithAnInvalidValue_WritesNoRow()
    {
        var page = _kit.Page<AreaConfigModel>(Owner);
        page.EditAreaId = 3;
        page.DefaultRestHours = 99;
        page.DefaultWeeklyCap = 50;

        await page.OnPostUpdateSettingsAsync();

        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- Setup tasks

    private async Task SetupTaskAsync()
    {
        _kit.Db.SetupTasks.Add(new SetupTask
        {
            Id = 7, Type = SetupTaskType.AssignDirector, Title = "t", Description = "d", Status = SetupTaskStatus.Pending, AssignedToUserId = Owner
        });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task SetupTasks_Complete_Skip_Start_EachWriteOneRow()
    {
        await SetupTaskAsync();
        var service = _kit.Double<ISetupTaskService>();
        service.Setup(s => s.CompleteTaskAsync(7, Owner)).ReturnsAsync(true);
        service.Setup(s => s.SkipTaskAsync(7, Owner)).ReturnsAsync(true);
        service.Setup(s => s.UpdateTaskStatusAsync(7, SetupTaskStatus.InProgress, Owner)).ReturnsAsync(true);

        await _kit.Page<SetupTasksIndex>(Owner).OnPostCompleteAsync(7);
        await _kit.Page<SetupTasksIndex>(Owner).OnPostSkipAsync(7);
        await _kit.Page<SetupTasksIndex>(Owner).OnPostStartAsync(7);

        _kit.Audit.Entries.Select(e => e.Action).Should().Equal("SetupTaskCompleted", "SetupTaskSkipped", "SetupTaskStarted");
        _kit.Audit.Entries.Should().OnlyContain(e => e.EntityType == "SetupTask" && e.EntityId == 7 && e.ActorId == Owner);
        _kit.Audit.Entries.Select(e => e.Description).Should().Equal(
            "Completed setup task AssignDirector (7)", "Skipped setup task AssignDirector (7)", "Started setup task AssignDirector (7)");
    }

    [Fact]
    public async Task SetupTasks_ATaskThatIsNotFound_WritesNoRow()
    {
        _kit.Double<ISetupTaskService>().Setup(s => s.CompleteTaskAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(false);

        await _kit.Page<SetupTasksIndex>(Owner).OnPostCompleteAsync(999);

        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- source pins (implemented, NOT behaviourally tested)
    //
    // The Area palette and the Stores page sit behind grant and hierarchy lookups (GetAccessibleAreaIdsAsync, CanEditAreaPaletteAsync)
    // that need a full grant world to run; the controller wrap-up day left no room for it. These pins only prove that each handler
    // of the page contains its audit call with the named action; they do NOT prove the row's text or that a refused call writes none.

    private static string HandlerBody(string source, string handler)
    {
        var start = source.IndexOf($" {handler}(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, $"{handler} must exist");
        var next = source.IndexOf("\n    public ", start + 10, StringComparison.Ordinal);
        var end = next < 0 ? source.IndexOf("\n    private ", start + 10, StringComparison.Ordinal) : next;
        return source.Substring(start, (end < 0 ? source.Length : end) - start);
    }

    [Theory]
    [InlineData("Pages/Admin/Organization/AreaPalette/Index.cshtml.cs", "OnPostSaveAsync", "AreaPaletteSaved")]
    [InlineData("Pages/Admin/Organization/AreaPalette/Index.cshtml.cs", "OnPostResetAsync", "AreaPaletteReset")]
    [InlineData("Pages/Admin/Organization/Stores/Index.cshtml.cs", "OnPostCreateAsync", "StoreCreated")]
    [InlineData("Pages/Admin/Organization/Stores/Index.cshtml.cs", "OnPostUpdateAsync", "StoreUpdated")]
    [InlineData("Pages/Admin/Organization/Stores/Index.cshtml.cs", "OnPostDeleteAsync", "StoreDeleted")]
    [InlineData("Pages/Admin/Organization/Stores/Index.cshtml.cs", "OnPostSetHoursAsync", "StoreHoursSet")]
    public void SourcePin_TheHandlerWritesItsAuditRow(string file, string handler, string action)
    {
        var source = CssTestHelpers.ReadRepoFile(file.Split('/'));

        HandlerBody(source, handler).Should().Contain($"\"{action}\"").And.Contain("_auditLogService.Try");
    }
}
