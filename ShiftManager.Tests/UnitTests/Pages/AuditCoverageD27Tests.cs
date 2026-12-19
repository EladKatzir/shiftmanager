using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Results;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Pages.Admin.Settings;
using ShiftManager.Pages.Calendar;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using DutyRotationPage = ShiftManager.Pages.Admin.DutyRotation.IndexModel;
using HomeTypesPage = ShiftManager.Pages.Admin.HomeTypes.IndexModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11 B1 (D27): the eight areas whose edits left no audit row - programs, master programs, home types, duty rotation, approval
/// rules, distribution lists, announcements and e-mail templates - now write ONE named row per successful handler, after the service
/// call has succeeded, and none for a refused or failed call. The handlers are run for real over SQLite with the recording audit
/// double (<see cref="PageAuditKit"/>); the services are doubles that answer success or failure. 34 handlers, one success case and one
/// failure case each, plus five cases of detail (the rule's own desk, a "+2 / -1 members" update, and the three "no text" pins).
/// </summary>
public sealed class AuditCoverageD27Tests : IDisposable
{
    private const int Actor = 1;
    private const int Desk = 1;
    private const int MolId = 5;

    /// <summary>A text that only a message body could carry; it must appear in no audit field.</summary>
    private const string BodySentinel = "SENTINEL-body-4f2a9c-never-log";

    private readonly PageAuditKit _kit = new();

    public AuditCoverageD27Tests()
    {
        _kit.AddUser(Actor, "the-owner", role: UserRole.Owner);
        _kit.Db.Areas.Add(new Area { Id = 3, ProjectId = 1, Name = "North", DisplayName = "North Area" });
        _kit.Db.Molecules.Add(new Molecule { Id = MolId, AreaId = 3, Name = "Workforce", DisplayName = "Workforce", Type = MoleculeType.Workforce });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();

        _kit.Double<ITenantResolver>().Setup(t => t.GetCurrentTenantId()).Returns(Desk);
        GrantsAllow(true);
        ManageableMolecules(MolId);
        // A page that refuses a call re-renders itself and reads the stored templates; a loose double would answer null.
        _kit.Double<IEmailTemplateService>().Setup(s => s.GetAllTemplatesAsync()).ReturnsAsync(new List<EmailTemplateCustomization>());
    }

    public void Dispose() => _kit.Dispose();

    // ---------------------------------------------------------------- shared helpers

    private void GrantsAllow(bool allow)
        => _kit.Double<IGrantService>().Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(),
            It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(allow);

    /// <summary>The molecules the signed-in person may manage for a grant (the page's scope check asks for exactly this set).</summary>
    private void ManageableMolecules(params int[] molecules)
        => _kit.Double<IGrantService>().Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(molecules.ToList());

    private RecordedAudit TheRow(string action, string entityType)
    {
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be(action);
        row.EntityType.Should().Be(entityType);
        row.ActorId.Should().Be(Actor);
        return row;
    }

    private void NoRow() => _kit.Audit.Entries.Should().BeEmpty();

    private static readonly DateOnly From = new(2026, 1, 4);
    private static readonly DateOnly To = new(2026, 1, 31);

    // ================================================================ Programs

    private static ShiftProgram Program(int id = 12, string name = "Weekday mornings", int companyId = Desk) => new()
    {
        Id = id, CompanyId = companyId, ShiftTypeId = 3, Name = name, DefaultStaffingRequired = 1,
        ProgramDays = new List<ProgramDay>
        {
            new() { ProgramId = id, DayOfWeek = DayOfWeek.Sunday },
            new() { ProgramId = id, DayOfWeek = DayOfWeek.Monday }
        }
    };

    private ProgramsModel Programs() => _kit.Page<ProgramsModel>(Actor);

    private Mock<IShiftProgramService> ProgramService() => _kit.Double<IShiftProgramService>();

    [Fact]
    public async Task Programs_Create_WritesOneRow_NamingTheProgram()
    {
        ProgramService().Setup(s => s.CreateProgramAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<List<DayOfWeek>>(),
            It.IsAny<int>(), It.IsAny<Dictionary<DayOfWeek, int>?>(), It.IsAny<int>())).ReturnsAsync(OperationResult<ShiftProgram>.Ok(Program()));
        var page = Programs();
        page.ProgramName = "Weekday mornings";
        page.ShiftTypeId = 3;
        page.SelectedDays = new List<DayOfWeek> { DayOfWeek.Sunday };

        await page.OnPostCreateProgramAsync();

        var row = TheRow("ShiftProgramCreated", "ShiftProgram");
        row.EntityId.Should().Be(12);
        row.Description.Should().Be("Created program Weekday mornings (12)");
    }

    [Fact]
    public async Task Programs_Create_WhenTheServiceRefuses_WritesNoRow()
    {
        ProgramService().Setup(s => s.CreateProgramAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<List<DayOfWeek>>(),
            It.IsAny<int>(), It.IsAny<Dictionary<DayOfWeek, int>?>(), It.IsAny<int>())).ReturnsAsync(OperationResult<ShiftProgram>.Fail("k", "refused"));
        var page = Programs();
        page.ProgramName = "Weekday mornings";
        page.ShiftTypeId = 3;
        page.SelectedDays = new List<DayOfWeek> { DayOfWeek.Sunday };

        await page.OnPostCreateProgramAsync();

        NoRow();
    }

    [Fact]
    public async Task Programs_Update_WritesOneRow_NamingWhatChanged()
    {
        ProgramService().Setup(s => s.GetProgramAsync(12)).ReturnsAsync(Program());
        ProgramService().Setup(s => s.UpdateProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<List<DayOfWeek>>(), It.IsAny<int>(),
            It.IsAny<Dictionary<DayOfWeek, int>?>(), It.IsAny<int>())).ReturnsAsync(OperationResult.Ok());
        var page = Programs();
        page.EditProgramId = 12;
        page.ProgramName = "Weekday evenings";
        page.SelectedDays = new List<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Monday };
        page.DefaultStaffing = 2;

        await page.OnPostUpdateProgramAsync();

        var row = TheRow("ShiftProgramUpdated", "ShiftProgram");
        row.EntityId.Should().Be(12);
        row.Description.Should().Be("Updated program Weekday evenings (12) (changed: Name, DefaultStaffing)");
    }

    [Fact]
    public async Task Programs_Update_WhenTheServiceRefuses_WritesNoRow()
    {
        ProgramService().Setup(s => s.GetProgramAsync(12)).ReturnsAsync(Program());
        ProgramService().Setup(s => s.UpdateProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<List<DayOfWeek>>(), It.IsAny<int>(),
            It.IsAny<Dictionary<DayOfWeek, int>?>(), It.IsAny<int>())).ReturnsAsync(OperationResult.Fail("k", "refused"));
        var page = Programs();
        page.EditProgramId = 12;
        page.ProgramName = "Weekday evenings";
        page.SelectedDays = new List<DayOfWeek> { DayOfWeek.Sunday };

        await page.OnPostUpdateProgramAsync();

        NoRow();
    }

    [Fact]
    public async Task Programs_Update_OfAProgramOfAnotherDesk_ChangesNothingAndWritesNoRow()
    {
        ProgramService().Setup(s => s.GetProgramAsync(12)).ReturnsAsync(Program(companyId: 2));
        var page = Programs();
        page.EditProgramId = 12;
        page.ProgramName = "Weekday evenings";
        page.SelectedDays = new List<DayOfWeek> { DayOfWeek.Sunday };

        await page.OnPostUpdateProgramAsync();

        NoRow();
        ProgramService().Verify(s => s.UpdateProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<List<DayOfWeek>>(), It.IsAny<int>(),
            It.IsAny<Dictionary<DayOfWeek, int>?>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Programs_Delete_WritesOneRow_NamingTheProgram()
    {
        ProgramService().Setup(s => s.GetProgramAsync(12)).ReturnsAsync(Program());
        ProgramService().Setup(s => s.DeleteProgramAsync(12, Actor)).ReturnsAsync(OperationResult.Ok());

        await Programs().OnPostDeleteProgramAsync(12);

        var row = TheRow("ShiftProgramDeleted", "ShiftProgram");
        row.EntityId.Should().Be(12);
        row.Description.Should().Be("Deleted program Weekday mornings (12)");
    }

    [Fact]
    public async Task Programs_Delete_OfAMissingProgram_WritesNoRow()
    {
        ProgramService().Setup(s => s.GetProgramAsync(12)).ReturnsAsync((ShiftProgram?)null);

        await Programs().OnPostDeleteProgramAsync(12);

        NoRow();
        ProgramService().Verify(s => s.DeleteProgramAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Programs_Generate_WritesOneRow_WithTheCountAndTheRange()
    {
        ProgramService().Setup(s => s.GetProgramAsync(12)).ReturnsAsync(Program());
        ProgramService().Setup(s => s.ApplyProgramToDateRangeAsync(12, From, To, false)).ReturnsAsync(OperationResult<int>.Ok(5));
        var page = Programs();
        page.GenerateProgramId = 12;
        page.GenerateStartDate = From;
        page.GenerateEndDate = To;

        await page.OnPostGenerateInstancesAsync();

        var row = TheRow("ShiftProgramGenerated", "ShiftProgram");
        row.EntityId.Should().Be(12);
        row.Description.Should().Be("Generated 5 shift instances from program Weekday mornings (12) for 2026-01-04..2026-01-31");
    }

    [Fact]
    public async Task Programs_Generate_WhenNothingWasGenerated_WritesNoRow()
    {
        ProgramService().Setup(s => s.GetProgramAsync(12)).ReturnsAsync(Program());
        ProgramService().Setup(s => s.ApplyProgramToDateRangeAsync(12, From, To, false)).ReturnsAsync(OperationResult<int>.Ok(0));
        var page = Programs();
        page.GenerateProgramId = 12;
        page.GenerateStartDate = From;
        page.GenerateEndDate = To;

        await page.OnPostGenerateInstancesAsync();

        NoRow();
    }

    // ================================================================ Master programs

    private static MasterProgram Master(int id = 7, string name = "Full week", int companyId = Desk) => new()
    {
        Id = id, CompanyId = companyId, Name = name,
        Items = new List<MasterProgramItem>
        {
            new() { MasterProgramId = id, ProgramId = 12, SortOrder = 0 },
            new() { MasterProgramId = id, ProgramId = 13, SortOrder = 1 }
        }
    };

    private MasterProgramsModel Masters() => _kit.Page<MasterProgramsModel>(Actor);

    private Mock<IMasterProgramService> MasterService() => _kit.Double<IMasterProgramService>();

    [Fact]
    public async Task MasterPrograms_Create_WritesOneRow_NamingTheMasterProgram()
    {
        MasterService().Setup(s => s.CreateMasterProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<List<int>>(), It.IsAny<int>()))
            .ReturnsAsync(OperationResult<MasterProgram>.Ok(Master()));
        var page = Masters();
        page.MasterProgramName = "Full week";
        page.SelectedProgramIds = new List<int> { 12, 13 };

        await page.OnPostCreateMasterProgramAsync();

        var row = TheRow("MasterProgramCreated", "MasterProgram");
        row.EntityId.Should().Be(7);
        row.Description.Should().Be("Created master program Full week (7) with 2 programs");
    }

    [Fact]
    public async Task MasterPrograms_Create_WhenTheServiceRefuses_WritesNoRow()
    {
        MasterService().Setup(s => s.CreateMasterProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<List<int>>(), It.IsAny<int>()))
            .ReturnsAsync(OperationResult<MasterProgram>.Fail("k", "refused"));
        var page = Masters();
        page.MasterProgramName = "Full week";
        page.SelectedProgramIds = new List<int> { 12 };

        await page.OnPostCreateMasterProgramAsync();

        NoRow();
    }

    [Fact]
    public async Task MasterPrograms_Update_WritesOneRow_NamingWhatChanged()
    {
        MasterService().Setup(s => s.GetMasterProgramAsync(7)).ReturnsAsync(Master());
        MasterService().Setup(s => s.UpdateMasterProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<List<int>>(), It.IsAny<int>()))
            .ReturnsAsync(OperationResult.Ok());
        var page = Masters();
        page.EditMasterProgramId = 7;
        page.MasterProgramName = "Whole week";
        page.SelectedProgramIds = new List<int> { 12, 13 };

        await page.OnPostUpdateMasterProgramAsync();

        var row = TheRow("MasterProgramUpdated", "MasterProgram");
        row.EntityId.Should().Be(7);
        row.Description.Should().Be("Updated master program Whole week (7) (changed: Name)");
    }

    [Fact]
    public async Task MasterPrograms_Update_WhenTheServiceRefuses_WritesNoRow()
    {
        MasterService().Setup(s => s.GetMasterProgramAsync(7)).ReturnsAsync(Master());
        MasterService().Setup(s => s.UpdateMasterProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<List<int>>(), It.IsAny<int>()))
            .ReturnsAsync(OperationResult.Fail("k", "refused"));
        var page = Masters();
        page.EditMasterProgramId = 7;
        page.MasterProgramName = "Whole week";
        page.SelectedProgramIds = new List<int> { 12 };

        await page.OnPostUpdateMasterProgramAsync();

        NoRow();
    }

    [Fact]
    public async Task MasterPrograms_Update_OfAMasterProgramOfAnotherDesk_ChangesNothingAndWritesNoRow()
    {
        MasterService().Setup(s => s.GetMasterProgramAsync(7)).ReturnsAsync(Master(companyId: 2));
        var page = Masters();
        page.EditMasterProgramId = 7;
        page.MasterProgramName = "Whole week";
        page.SelectedProgramIds = new List<int> { 12 };

        await page.OnPostUpdateMasterProgramAsync();

        NoRow();
        MasterService().Verify(s => s.UpdateMasterProgramAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<List<int>>(),
            It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task MasterPrograms_Delete_WritesOneRow_NamingTheMasterProgram()
    {
        MasterService().Setup(s => s.GetMasterProgramAsync(7)).ReturnsAsync(Master());
        MasterService().Setup(s => s.DeleteMasterProgramAsync(7, Actor)).ReturnsAsync(OperationResult.Ok());

        await Masters().OnPostDeleteMasterProgramAsync(7);

        var row = TheRow("MasterProgramDeleted", "MasterProgram");
        row.EntityId.Should().Be(7);
        row.Description.Should().Be("Deleted master program Full week (7)");
    }

    [Fact]
    public async Task MasterPrograms_Delete_OfAMissingMasterProgram_WritesNoRow()
    {
        MasterService().Setup(s => s.GetMasterProgramAsync(7)).ReturnsAsync((MasterProgram?)null);

        await Masters().OnPostDeleteMasterProgramAsync(7);

        NoRow();
    }

    [Fact]
    public async Task MasterPrograms_Generate_WritesOneRow_WithTheCounts()
    {
        MasterService().Setup(s => s.GetMasterProgramAsync(7)).ReturnsAsync(Master());
        MasterService().Setup(s => s.GenerateFromMasterProgramAsync(7, From, To, false)).ReturnsAsync(
            OperationResult<Dictionary<int, List<ShiftInstance>>>.Ok(new Dictionary<int, List<ShiftInstance>>
            {
                [12] = new() { new ShiftInstance(), new ShiftInstance(), new ShiftInstance() },
                [13] = new() { new ShiftInstance() }
            }));
        var page = Masters();
        page.GenerateMasterProgramId = 7;
        page.GenerateStartDate = From;
        page.GenerateEndDate = To;

        await page.OnPostGenerateFromMasterAsync();

        var row = TheRow("MasterProgramGenerated", "MasterProgram");
        row.EntityId.Should().Be(7);
        row.Description.Should().Be("Generated 4 shift instances from master program Full week (7) (2 programs) for 2026-01-04..2026-01-31");
    }

    [Fact]
    public async Task MasterPrograms_Generate_WhenNothingWasGenerated_WritesNoRow()
    {
        MasterService().Setup(s => s.GetMasterProgramAsync(7)).ReturnsAsync(Master());
        MasterService().Setup(s => s.GenerateFromMasterProgramAsync(7, From, To, false)).ReturnsAsync(
            OperationResult<Dictionary<int, List<ShiftInstance>>>.Ok(new Dictionary<int, List<ShiftInstance>>()));
        var page = Masters();
        page.GenerateMasterProgramId = 7;
        page.GenerateStartDate = From;
        page.GenerateEndDate = To;

        await page.OnPostGenerateFromMasterAsync();

        NoRow();
    }

    // ================================================================ Home types

    private HomeTypesPage HomeTypes() => _kit.Page<HomeTypesPage>(Actor);

    private Mock<IHomeTypeService> HomeTypeService() => _kit.Double<IHomeTypeService>();

    /// <summary>
    /// Combined merge: the page now brings the calendars in line after a rule, active or override change, and reads the result. The double
    /// answers with an empty result (an unset double returns null, which would end the handler before the row under test is written).
    /// </summary>
    private void SyncAnswersNothing()
    {
        var none = new HomeSyncResult(0, 0, 0, new List<GenerationConflict>());
        HomeTypeService().Setup(s => s.SyncHomeTypeUsersAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(none);
        HomeTypeService().Setup(s => s.SyncUserHomeAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<DateOnly?>())).ReturnsAsync(none);
    }

    /// <summary>
    /// Combined merge: the page builds the rotation rule from the editor card's fields; without a home day and a week the handler refuses
    /// and writes nothing (so a test of the row posts a valid rule, like the card does).
    /// </summary>
    private static void PostARule(HomeTypesPage page)
    {
        page.RuleHomeDays = new List<DayOfWeek> { DayOfWeek.Monday };
        page.RuleWeekOffsets = new List<int> { 0 };
    }

    private static HomeType Rotation(int id = 41, string name = "Rotation A", bool active = true) => new()
    {
        Id = id, CompanyId = Desk, MoleculeId = MolId, Name = name, IsActive = active, DerivedRule = null
    };

    /// <summary>The home type as the page's own context sees it (the generate and override handlers touch the row directly).</summary>
    private void SeedHomeTypeRow(int id = 41)
    {
        _kit.Db.HomeTypes.Add(Rotation(id));
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    private void AddPerson(int id, string name, int? homeTypeId = null)
    {
        _kit.AddUser(id, name, Desk);
        if (homeTypeId.HasValue)
        {
            _kit.Db.Users.Where(u => u.Id == id).ExecuteUpdate(s => s.SetProperty(u => u.HomeTypeId, homeTypeId));
            _kit.Db.ChangeTracker.Clear();
        }
    }

    [Fact]
    public async Task HomeTypes_Create_WritesOneRow_UnderTheMoleculesDesk()
    {
        HomeTypeService().Setup(s => s.CreateHomeTypeAsync(It.IsAny<HomeType>()))
            .Returns<HomeType>(h => { h.Id = 41; return Task.FromResult(h); });
        var page = HomeTypes();
        page.Name = "Rotation A";
        page.CreateMoleculeId = MolId;
        PostARule(page);

        await page.OnPostCreateAsync();

        var row = TheRow("HomeTypeCreated", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Created home type Rotation A (41)");
        row.CompanyId.Should().Be(Desk, "the row belongs to the desk the home type was filed under (the molecule's first desk)");
    }

    [Fact]
    public async Task HomeTypes_Create_OutsideTheCallersScope_WritesNoRow()
    {
        ManageableMolecules();
        var page = HomeTypes();
        page.Name = "Rotation A";
        page.CreateMoleculeId = MolId;

        var result = await page.OnPostCreateAsync();

        result.Should().BeOfType<ForbidResult>();
        NoRow();
    }

    [Fact]
    public async Task HomeTypes_Edit_WritesOneRow_NamingWhatChanged()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.UpdateHomeTypeAsync(It.IsAny<HomeType>())).ReturnsAsync(true);
        SyncAnswersNothing();
        var page = HomeTypes();
        page.EditId = 41;
        page.EditName = "Rotation B";
        PostARule(page);

        await page.OnPostEditAsync();

        var row = TheRow("HomeTypeUpdated", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Updated home type Rotation B (41) (changed: Name, Rule)");
        row.CompanyId.Should().Be(Desk);
    }

    [Fact]
    public async Task HomeTypes_Edit_WhenTheSaveWritesNothing_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.UpdateHomeTypeAsync(It.IsAny<HomeType>())).ReturnsAsync(false);
        SyncAnswersNothing();
        var page = HomeTypes();
        page.EditId = 41;
        page.EditName = "Rotation B";
        PostARule(page);

        await page.OnPostEditAsync();

        NoRow();
    }

    [Fact]
    public async Task HomeTypes_Delete_WritesOneRow_NamingTheHomeType()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.DeleteHomeTypeAsync(41)).ReturnsAsync(true);

        await HomeTypes().OnPostDeleteAsync(41);

        var row = TheRow("HomeTypeDeleted", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Deleted home type Rotation A (41)");
        row.CompanyId.Should().Be(Desk);
    }

    [Fact]
    public async Task HomeTypes_Delete_OfAMissingHomeType_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync((HomeType?)null);
        HomeTypeService().Setup(s => s.DeleteHomeTypeAsync(41)).ReturnsAsync(false);

        await HomeTypes().OnPostDeleteAsync(41);

        NoRow();
    }

    [Fact]
    public async Task HomeTypes_ToggleActive_WritesOneRow_SayingWhichWay()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation(active: true));
        HomeTypeService().Setup(s => s.UpdateHomeTypeAsync(It.IsAny<HomeType>())).ReturnsAsync(true);
        SyncAnswersNothing();

        await HomeTypes().OnPostToggleActiveAsync(41);

        var row = TheRow("HomeTypeActiveChanged", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Deactivated home type Rotation A (41)");
    }

    [Fact]
    public async Task HomeTypes_ToggleActive_OfAMissingHomeType_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync((HomeType?)null);

        await HomeTypes().OnPostToggleActiveAsync(41);

        NoRow();
    }

    [Fact]
    public async Task HomeTypes_AssignUsers_WritesOneRow_WithTheNumberOfPeople()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.AssignUsersAsync(41, It.IsAny<List<int>>())).ReturnsAsync(new[] { 20, 21 });
        AddPerson(20, "Dana Levi");
        AddPerson(21, "Noa Bar");
        var page = HomeTypes();
        page.AssignHomeTypeId = 41;
        page.AssignUserIds = "20,21";

        await page.OnPostAssignUsersAsync();

        var row = TheRow("HomeTypeUsersAssigned", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Assigned 2 people to home type Rotation A (41)");
        row.SubjectUserId.Should().BeNull("two people are not one subject");
    }

    [Fact]
    public async Task HomeTypes_AssignUsers_OfOneActivePerson_CarriesTheSubject()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.AssignUsersAsync(41, It.IsAny<List<int>>())).ReturnsAsync(new[] { 20 });
        AddPerson(20, "Dana Levi");
        var page = HomeTypes();
        page.AssignHomeTypeId = 41;
        page.AssignUserIds = "20";

        await page.OnPostAssignUsersAsync();

        var row = TheRow("HomeTypeUsersAssigned", "HomeType");
        row.Description.Should().Be("Assigned Dana Levi (20) to home type Rotation A (41)");
        row.SubjectUserId.Should().Be(20);
    }

    [Fact]
    public async Task HomeTypes_AssignUsers_NamesExactlyThePeopleTheServiceReports_F2()
    {
        // Two people are posted, the service assigns only one (the other is outside the molecule's desks): the row says so.
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.AssignUsersAsync(41, It.IsAny<List<int>>())).ReturnsAsync(new[] { 21 });
        AddPerson(20, "Dana Levi");
        AddPerson(21, "Noa Bar");
        var page = HomeTypes();
        page.AssignHomeTypeId = 41;
        page.AssignUserIds = "20,21";

        await page.OnPostAssignUsersAsync();

        var row = TheRow("HomeTypeUsersAssigned", "HomeType");
        row.Description.Should().Be("Assigned Noa Bar (21) to home type Rotation A (41)");
        row.SubjectUserId.Should().Be(21);
    }

    [Fact]
    public async Task HomeTypes_AssignUsers_WhenTheServiceAssignsNobody_WritesNoRow_F2()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.AssignUsersAsync(41, It.IsAny<List<int>>())).ReturnsAsync(Array.Empty<int>());
        AddPerson(20, "Dana Levi");
        var page = HomeTypes();
        page.AssignHomeTypeId = 41;
        page.AssignUserIds = "20";

        await page.OnPostAssignUsersAsync();

        NoRow();
    }

    [Fact]
    public async Task HomeTypes_AssignUsers_WithNobodyChosen_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        var page = HomeTypes();
        page.AssignHomeTypeId = 41;
        page.AssignUserIds = "";

        await page.OnPostAssignUsersAsync();

        NoRow();
    }

    [Fact]
    public async Task HomeTypes_UnassignUser_WritesOneRow_ForThatPerson()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        AddPerson(20, "Dana Levi", homeTypeId: 41);
        var page = HomeTypes();
        page.UnassignHomeTypeId = 41;
        page.UnassignUserId = 20;

        await page.OnPostUnassignUserAsync();

        var row = TheRow("HomeTypeUserUnassigned", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Removed Dana Levi (20) from home type Rotation A (41)");
        row.SubjectUserId.Should().Be(20);
    }

    [Fact]
    public async Task HomeTypes_UnassignUser_OfSomeoneNotAssigned_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        AddPerson(20, "Dana Levi");
        var page = HomeTypes();
        page.UnassignHomeTypeId = 41;
        page.UnassignUserId = 20;

        await page.OnPostUnassignUserAsync();

        NoRow();
    }

    [Fact]
    public async Task HomeTypes_Generate_WritesOneRow_WithTheCountsAndTheRange()
    {
        SeedHomeTypeRow();
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.GetUsersForHomeTypeAsync(41)).ReturnsAsync(new List<AppUser> { new() { Id = 20 } });
        HomeTypeService().Setup(s => s.GenerateHomeShiftsAsync(41, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<List<int>>(), Actor,
            It.IsAny<RegenerationMode>())).ReturnsAsync(new GenerationResult(6, 1, new List<GenerationConflict>()));
        var page = HomeTypes();
        page.GenerateHomeTypeId = 41;
        page.GenerateStartDate = "2026-02-01";
        page.GenerateEndDate = "2026-02-28";

        await page.OnPostGenerateAsync();

        var row = TheRow("HomeTypeGenerated", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Generated 6 HOME shifts for home type Rotation A (41) for 2026-02-01..2026-02-28 (skipped 1, conflicts 0)");
    }

    [Fact]
    public async Task HomeTypes_Generate_WhenNobodyIsAssigned_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.GetUsersForHomeTypeAsync(41)).ReturnsAsync(new List<AppUser>());
        var page = HomeTypes();
        page.GenerateHomeTypeId = 41;

        await page.OnPostGenerateAsync();

        NoRow();
        HomeTypeService().Verify(s => s.GenerateHomeShiftsAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<List<int>>(),
            It.IsAny<int>(), It.IsAny<RegenerationMode>()), Times.Never);
    }

    [Fact]
    public async Task HomeTypes_Resync_WritesOneRow_WithTheTotals()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());
        HomeTypeService().Setup(s => s.SyncHomeTypeUsersAsync(41, It.IsAny<int>()))
            .ReturnsAsync(new HomeSyncResult(3, 12, 0, new List<GenerationConflict>()));

        var result = await HomeTypes().OnPostResyncAsync(41);

        result.Should().BeOfType<RedirectToPageResult>();
        var row = TheRow("HomeTypeGenerated", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Updated the calendars of home type Rotation A (41) (HOME rows removed 3, created 12)");
        row.Details.Should().Be("Mode=Resync", "the row's details say which way the rows were derived, never a person's dates");
        row.CompanyId.Should().Be(Desk);
    }

    [Fact]
    public async Task HomeTypes_Resync_OfAMissingHomeType_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync((HomeType?)null);

        await HomeTypes().OnPostResyncAsync(41);

        NoRow();
        HomeTypeService().Verify(s => s.SyncHomeTypeUsersAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task HomeTypes_Resync_OutsideTheCallersScope_WritesNoRow()
    {
        ManageableMolecules();
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());

        var result = await HomeTypes().OnPostResyncAsync(41);

        result.Should().BeOfType<ForbidResult>();
        NoRow();
        HomeTypeService().Verify(s => s.SyncHomeTypeUsersAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task HomeTypes_SaveOverride_WritesOneRow_ForThatPerson()
    {
        SeedHomeTypeRow();
        AddPerson(20, "Dana Levi", homeTypeId: 41);
        SyncAnswersNothing();
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync(Rotation());

        var result = await HomeTypes().OnPostSaveOverrideAsync(new HomeTypesPage.OverrideRequest(20, 41, new List<string> { "2026-02-03", "2026-02-04" }));

        result.Should().BeOfType<JsonResult>();
        var row = TheRow("HomeTypeOverrideSaved", "HomeType");
        row.EntityId.Should().Be(41);
        row.Description.Should().Be("Saved 2 override dates of Dana Levi (20) in home type Rotation A (41)");
        row.SubjectUserId.Should().Be(20);
    }

    [Fact]
    public async Task HomeTypes_SaveOverride_OfAMissingHomeType_WritesNoRow()
    {
        HomeTypeService().Setup(s => s.GetHomeTypeAsync(41)).ReturnsAsync((HomeType?)null);

        var result = await HomeTypes().OnPostSaveOverrideAsync(new HomeTypesPage.OverrideRequest(20, 41, new List<string> { "2026-02-03" }));

        result.Should().BeOfType<NotFoundResult>();
        NoRow();
    }

    // ================================================================ Duty rotation

    private DutyRotationPage Rotations() => _kit.Page<DutyRotationPage>(Actor);

    private Mock<IDutyRotationService> RotationService() => _kit.Double<IDutyRotationService>();

    /// <summary>A rotation of this desk with <paramref name="activeEntries"/> people in its queue (what the service's own read returns: active entries only).</summary>
    private static ShiftManager.Models.DutyRotation Duty(int id = 9, string name = "Night queue", int activeEntries = 0)
    {
        var rotation = new ShiftManager.Models.DutyRotation
        {
            Id = id, CompanyId = Desk, Name = name, Frequency = RotationFrequency.Weekly, IncludeWeekends = false, MaxConsecutiveDays = 1, IsActive = true
        };
        for (var i = 0; i < activeEntries; i++)
            rotation.Entries.Add(new DutyRotationEntry { Id = i + 1, DutyRotationId = id, UserId = 20 + i, Position = i, IsActive = true });
        return rotation;
    }

    /// <summary>The rotation is of another desk: the service's read goes through the desk filter and finds nothing.</summary>
    private void RotationOfAnotherDesk(int id = 9) => RotationService().Setup(s => s.GetRotationAsync(id)).ReturnsAsync((ShiftManager.Models.DutyRotation?)null);

    [Fact]
    public async Task DutyRotation_Create_WritesOneRow_NamingTheRotation()
    {
        RotationService().Setup(s => s.CreateRotationAsync(It.IsAny<string>(), It.IsAny<OnDutyType>(), It.IsAny<RotationFrequency>(), It.IsAny<bool>(),
            It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(Duty());
        var page = Rotations();
        page.RotationName = "Night queue";

        await page.OnPostCreateAsync();

        var row = TheRow("DutyRotationCreated", "DutyRotation");
        row.EntityId.Should().Be(9);
        row.Description.Should().Be("Created duty rotation Night queue (9)");
    }

    [Fact]
    public async Task DutyRotation_Create_WhenTheServiceThrows_WritesNoRow()
    {
        RotationService().Setup(s => s.CreateRotationAsync(It.IsAny<string>(), It.IsAny<OnDutyType>(), It.IsAny<RotationFrequency>(), It.IsAny<bool>(),
            It.IsAny<int>(), It.IsAny<int>())).ThrowsAsync(new InvalidOperationException("db is busy"));
        var page = Rotations();
        page.RotationName = "Night queue";

        await page.OnPostCreateAsync();

        NoRow();
    }

    [Fact]
    public async Task DutyRotation_Update_WritesOneRow_NamingWhatChanged()
    {
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty());
        RotationService().Setup(s => s.UpdateRotationAsync(9, It.IsAny<string?>(), It.IsAny<RotationFrequency?>(), It.IsAny<bool?>(), It.IsAny<int?>(),
            It.IsAny<bool?>())).ReturnsAsync(true);
        var page = Rotations();
        page.EditRotationId = 9;
        page.EditName = "Night queue 2";
        page.EditFrequency = RotationFrequency.Weekly;
        page.EditMaxConsecutive = 1;
        page.EditIsActive = true;

        await page.OnPostUpdateAsync();

        var row = TheRow("DutyRotationUpdated", "DutyRotation");
        row.EntityId.Should().Be(9);
        row.Description.Should().Be("Updated duty rotation Night queue 2 (9) (changed: Name)");
    }

    [Fact]
    public async Task DutyRotation_Update_OfAMissingRotation_WritesNoRow()
    {
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync((ShiftManager.Models.DutyRotation?)null);
        RotationService().Setup(s => s.UpdateRotationAsync(9, It.IsAny<string?>(), It.IsAny<RotationFrequency?>(), It.IsAny<bool?>(), It.IsAny<int?>(),
            It.IsAny<bool?>())).ReturnsAsync(false);
        var page = Rotations();
        page.EditRotationId = 9;
        page.EditName = "Night queue 2";

        await page.OnPostUpdateAsync();

        NoRow();
    }

    [Fact]
    public async Task DutyRotation_Delete_WritesOneRow_NamingTheRotation()
    {
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty());
        RotationService().Setup(s => s.DeleteRotationAsync(9)).ReturnsAsync(true);

        await Rotations().OnPostDeleteAsync(9);

        var row = TheRow("DutyRotationDeleted", "DutyRotation");
        row.EntityId.Should().Be(9);
        row.Description.Should().Be("Deleted duty rotation Night queue (9)");
    }

    [Fact]
    public async Task DutyRotation_Delete_OfAMissingRotation_WritesNoRow()
    {
        RotationService().Setup(s => s.DeleteRotationAsync(9)).ReturnsAsync(false);

        await Rotations().OnPostDeleteAsync(9);

        NoRow();
    }

    [Fact]
    public async Task DutyRotation_AddUser_WritesOneRow_ForThatPerson()
    {
        _kit.AddUser(20, "Dana Levi", Desk);
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty());
        RotationService().Setup(s => s.AddUserToQueueAsync(9, 20)).ReturnsAsync(true);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.QueueUserId = 20;

        await page.OnPostAddUserAsync();

        var row = TheRow("DutyRotationMemberAdded", "DutyRotation");
        row.EntityId.Should().Be(9);
        row.Description.Should().Be("Added Dana Levi (20) to duty rotation Night queue (9)");
        row.SubjectUserId.Should().Be(20);
    }

    [Fact]
    public async Task DutyRotation_AddUser_WhenAlreadyInTheQueue_WritesNoRow()
    {
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty());
        RotationService().Setup(s => s.AddUserToQueueAsync(9, 20)).ReturnsAsync(false);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.QueueUserId = 20;

        await page.OnPostAddUserAsync();

        NoRow();
    }

    [Fact]
    public async Task DutyRotation_RemoveUser_WritesOneRow_ForThatPerson()
    {
        _kit.AddUser(20, "Dana Levi", Desk);
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty());
        RotationService().Setup(s => s.RemoveUserFromQueueAsync(9, 20)).ReturnsAsync(true);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.QueueUserId = 20;

        await page.OnPostRemoveUserAsync();

        var row = TheRow("DutyRotationMemberRemoved", "DutyRotation");
        row.EntityId.Should().Be(9);
        row.Description.Should().Be("Removed Dana Levi (20) from duty rotation Night queue (9)");
        row.SubjectUserId.Should().Be(20);
    }

    [Fact]
    public async Task DutyRotation_RemoveUser_WhoIsNotInTheQueue_WritesNoRow()
    {
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty());
        RotationService().Setup(s => s.RemoveUserFromQueueAsync(9, 20)).ReturnsAsync(false);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.QueueUserId = 20;

        await page.OnPostRemoveUserAsync();

        NoRow();
    }

    [Fact]
    public async Task DutyRotation_Reorder_WritesOneRow_WithTheNumberOfMembersAndNoList()
    {
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty(activeEntries: 3));
        RotationService().Setup(s => s.ReorderQueueAsync(9, It.IsAny<List<int>>())).ReturnsAsync(true);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.ReorderUserIds = "22,20,21";

        await page.OnPostReorderQueueAsync();

        var row = TheRow("DutyRotationReordered", "DutyRotation");
        row.EntityId.Should().Be(9);
        row.Description.Should().Be("Reordered the queue of duty rotation Night queue (9): new order of 3 members");
        (row.Description + row.Details).Should().NotContain("22").And.NotContain("21", "the new order is not listed");
    }

    [Fact]
    public async Task DutyRotation_Reorder_OfAnEmptyQueue_WritesNoRow()
    {
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty());
        RotationService().Setup(s => s.ReorderQueueAsync(9, It.IsAny<List<int>>())).ReturnsAsync(false);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.ReorderUserIds = "22,20,21";

        await page.OnPostReorderQueueAsync();

        NoRow();
    }

    [Fact]
    public async Task DutyRotation_Reorder_CountsTheQueuesActivePeople_NotTheIdsThatWerePosted()
    {
        // The posted list can hold ids that are not in the queue (the service ignores them) or leave people out: the row says how many
        // people the queue really holds.
        RotationService().Setup(s => s.GetRotationAsync(9)).ReturnsAsync(Duty(activeEntries: 3));
        RotationService().Setup(s => s.ReorderQueueAsync(9, It.IsAny<List<int>>())).ReturnsAsync(true);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.ReorderUserIds = "22,999,998,997,996";

        await page.OnPostReorderQueueAsync();

        TheRow("DutyRotationReordered", "DutyRotation").Description
            .Should().Be("Reordered the queue of duty rotation Night queue (9): new order of 3 members");
    }

    // A queue entry carries no desk of its own and the service finds entries by the rotation's id alone, so the page must first prove the
    // rotation is one this desk can see. Otherwise a holder of the on-duty grant could change another desk's queue, unrecorded.

    [Fact]
    public async Task DutyRotation_AddUser_ToARotationThisDeskCannotSee_NeverCallsTheServiceAndWritesNoRow()
    {
        RotationOfAnotherDesk();
        RotationService().Setup(s => s.AddUserToQueueAsync(9, 20)).ReturnsAsync(true);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.QueueUserId = 20;

        var result = await page.OnPostAddUserAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        RotationService().Verify(s => s.AddUserToQueueAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        page.TempData["ErrorMessage"].Should().Be("Error_RotationNotFound");
        NoRow();
    }

    [Fact]
    public async Task DutyRotation_RemoveUser_FromARotationThisDeskCannotSee_NeverCallsTheServiceAndWritesNoRow()
    {
        RotationOfAnotherDesk();
        RotationService().Setup(s => s.RemoveUserFromQueueAsync(9, 20)).ReturnsAsync(true);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.QueueUserId = 20;

        var result = await page.OnPostRemoveUserAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        RotationService().Verify(s => s.RemoveUserFromQueueAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        page.TempData["ErrorMessage"].Should().Be("Error_RotationNotFound");
        NoRow();
    }

    [Fact]
    public async Task DutyRotation_Reorder_OfARotationThisDeskCannotSee_NeverCallsTheServiceAndWritesNoRow()
    {
        RotationOfAnotherDesk();
        RotationService().Setup(s => s.ReorderQueueAsync(9, It.IsAny<List<int>>())).ReturnsAsync(true);
        var page = Rotations();
        page.QueueRotationId = 9;
        page.ReorderUserIds = "22,20,21";

        var result = await page.OnPostReorderQueueAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        RotationService().Verify(s => s.ReorderQueueAsync(It.IsAny<int>(), It.IsAny<List<int>>()), Times.Never);
        page.TempData["ErrorMessage"].Should().Be("Error_RotationNotFound");
        NoRow();
    }

    // ================================================================ Approval rules

    private ApprovalRulesModel Rules() => _kit.Page<ApprovalRulesModel>(Actor);

    private Mock<IVacationApprovalService> RuleService() => _kit.Double<IVacationApprovalService>();

    private void SeedRule(int id, int companyId)
    {
        _kit.Db.VacationApprovalRules.Add(new VacationApprovalRule
        {
            Id = id, CompanyId = companyId, ApproverGrantKey = "ApproveVacations", MaxAutoApproveDays = 0, Priority = 0, IsActive = true
        });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task ApprovalRules_Create_WritesOneRow_UnderTheRulesDesk_NamingTheJobType()
    {
        RuleService().Setup(s => s.CreateRuleAsync(It.IsAny<VacationApprovalRule>()))
            .Returns<VacationApprovalRule>(r => { r.Id = 31; return Task.FromResult(r); });
        _kit.Double<IJobTypeService>().Setup(s => s.GetJobTypeAsync(4)).ReturnsAsync(new JobType { Id = 4, Name = "Alhut", DisplayName = "Alhut" });
        var page = Rules();
        page.Form.JobTypeId = 4;
        page.Form.Priority = 2;

        await page.OnPostCreateAsync();

        var row = TheRow("ApprovalRuleCreated", "VacationApprovalRule");
        row.EntityId.Should().Be(31);
        row.Description.Should().Be("Created approval rule for job type Alhut (31)");
        row.CompanyId.Should().Be(Desk);
    }

    [Fact]
    public async Task ApprovalRules_Create_WithoutADeskClaim_WritesNoRow()
    {
        var page = Rules();
        page.PageContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "1") }, "t"));

        await page.OnPostCreateAsync();

        NoRow();
        RuleService().Verify(s => s.CreateRuleAsync(It.IsAny<VacationApprovalRule>()), Times.Never);
    }

    [Fact]
    public async Task ApprovalRules_Update_WritesOneRow_NamingWhatChanged()
    {
        SeedRule(31, Desk);
        RuleService().Setup(s => s.UpdateRuleAsync(It.IsAny<VacationApprovalRule>())).ReturnsAsync(true);
        var page = Rules();
        page.Form.Id = 31;
        page.Form.Priority = 3;
        page.Form.IsActive = true;

        await page.OnPostUpdateAsync();

        var row = TheRow("ApprovalRuleUpdated", "VacationApprovalRule");
        row.EntityId.Should().Be(31);
        row.Description.Should().Be("Updated approval rule for all job types (31) (changed: Priority)");
        row.CompanyId.Should().Be(Desk);
    }

    [Fact]
    public async Task ApprovalRules_Update_OfAMissingRule_WritesNoRow()
    {
        RuleService().Setup(s => s.UpdateRuleAsync(It.IsAny<VacationApprovalRule>())).ReturnsAsync(false);
        var page = Rules();
        page.Form.Id = 31;

        await page.OnPostUpdateAsync();

        NoRow();
    }

    [Fact]
    public async Task ApprovalRules_Update_OfARuleOfAnotherDesk_WritesTheRowUnderTheRulesOwnDesk()
    {
        SeedRule(31, companyId: 2);
        RuleService().Setup(s => s.UpdateRuleAsync(It.IsAny<VacationApprovalRule>())).ReturnsAsync(true);
        var page = Rules();   // the signed-in person's CompanyId CLAIM is desk 1
        page.Form.Id = 31;
        page.Form.Priority = 3;
        page.Form.IsActive = true;

        await page.OnPostUpdateAsync();

        var row = TheRow("ApprovalRuleUpdated", "VacationApprovalRule");
        row.CompanyId.Should().Be(2, "the row lands on the desk the rule belongs to, not on the claim's desk");
    }

    [Fact]
    public async Task ApprovalRules_Delete_WritesOneRow_NamingTheRule()
    {
        SeedRule(31, Desk);
        RuleService().Setup(s => s.DeleteRuleAsync(31)).ReturnsAsync(true);

        await Rules().OnPostDeleteAsync(31);

        var row = TheRow("ApprovalRuleDeleted", "VacationApprovalRule");
        row.EntityId.Should().Be(31);
        row.Description.Should().Be("Deleted approval rule for all job types (31)");
        row.CompanyId.Should().Be(Desk);
    }

    [Fact]
    public async Task ApprovalRules_Delete_OfAMissingRule_WritesNoRow()
    {
        RuleService().Setup(s => s.DeleteRuleAsync(31)).ReturnsAsync(false);

        await Rules().OnPostDeleteAsync(31);

        NoRow();
    }

    // ================================================================ Distribution lists

    private ManageDistributionListsModel Lists() => _kit.Page<ManageDistributionListsModel>(Actor);

    private Mock<IDistributionListService> ListService() => _kit.Double<IDistributionListService>();

    private void SeedList(int id = 15, string name = "Blue", params int[] members)
    {
        var list = new DistributionList { Id = id, CompanyId = Desk, MoleculeId = MolId, Name = name, CreatedBy = Actor };
        foreach (var userId in members)
            list.Members.Add(new DistributionListMember { UserId = userId });
        _kit.Db.DistributionLists.Add(list);
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task DistributionLists_Create_WritesOneRow_NamingTheList()
    {
        ListService().Setup(s => s.CreateAsync(Actor, MolId, It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>()))
            .ReturnsAsync(new DistributionListResult(DistributionListOutcome.Ok, 15));

        var result = await Lists().OnPostCreateAsync(new ManageDistributionListsModel.CreateListRequest { MoleculeId = MolId, Name = " Blue ", UserIds = { 20, 21 } });

        result.Should().BeOfType<JsonResult>();
        var row = TheRow("DistributionListCreated", "DistributionList");
        row.EntityId.Should().Be(15);
        row.Description.Should().Be("Created distribution list Blue (15) with 2 members");
    }

    [Fact]
    public async Task DistributionLists_Create_WhenTheNameIsTaken_WritesNoRow()
    {
        ListService().Setup(s => s.CreateAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>()))
            .ReturnsAsync(new DistributionListResult(DistributionListOutcome.NameTaken));

        await Lists().OnPostCreateAsync(new ManageDistributionListsModel.CreateListRequest { MoleculeId = MolId, Name = "Blue", UserIds = { 20 } });

        NoRow();
    }

    [Fact]
    public async Task DistributionLists_Update_WritesOneRow_WithTheMemberCountsAsPlusAndMinus()
    {
        SeedList(15, "Blue", 20, 21);
        ListService().Setup(s => s.UpdateAsync(Actor, 15, "Blue", It.IsAny<IReadOnlyCollection<int>>()))
            .ReturnsAsync(new DistributionListResult(DistributionListOutcome.Ok, 15));

        await Lists().OnPostUpdateAsync(new ManageDistributionListsModel.UpdateListRequest { ListId = 15, Name = "Blue", UserIds = { 21, 22, 23 } });

        var row = TheRow("DistributionListUpdated", "DistributionList");
        row.EntityId.Should().Be(15);
        row.Description.Should().Be("Updated distribution list Blue (15): +2 / -1 members");
    }

    [Fact]
    public async Task DistributionLists_Update_WhenForbidden_WritesNoRow()
    {
        SeedList(15, "Blue", 20);
        ListService().Setup(s => s.UpdateAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>()))
            .ReturnsAsync(new DistributionListResult(DistributionListOutcome.Forbidden));

        var result = await Lists().OnPostUpdateAsync(new ManageDistributionListsModel.UpdateListRequest { ListId = 15, Name = "Blue", UserIds = { 20, 21 } });

        ((JsonResult)result).StatusCode.Should().Be(403);
        NoRow();
    }

    [Fact]
    public async Task DistributionLists_Delete_WritesOneRow_NamingTheList()
    {
        SeedList(15, "Blue", 20);
        ListService().Setup(s => s.DeleteAsync(Actor, 15)).ReturnsAsync(new DistributionListResult(DistributionListOutcome.Ok, 15));

        await Lists().OnPostDeleteAsync(new ManageDistributionListsModel.DeleteListRequest { ListId = 15 });

        var row = TheRow("DistributionListDeleted", "DistributionList");
        row.EntityId.Should().Be(15);
        row.Description.Should().Be("Deleted distribution list Blue (15)");
    }

    [Fact]
    public async Task DistributionLists_Delete_OfAMissingList_WritesNoRow()
    {
        ListService().Setup(s => s.DeleteAsync(Actor, 15)).ReturnsAsync(new DistributionListResult(DistributionListOutcome.NotFound));

        await Lists().OnPostDeleteAsync(new ManageDistributionListsModel.DeleteListRequest { ListId = 15 });

        NoRow();
    }

    // ================================================================ Announcements

    private AnnouncementsModel Announcements() => _kit.Page<AnnouncementsModel>(Actor);

    private Mock<IAnnouncementService> AnnouncementService() => _kit.Double<IAnnouncementService>();

    private static Announcement Notice(bool active = true) => new()
    {
        Id = 51, CompanyId = Desk, Title = "Maintenance window", Content = BodySentinel, IsActive = active
    };

    [Fact]
    public async Task Announcements_Create_WritesOneRow_WithTheTitleAndNeverTheText()
    {
        AnnouncementService().Setup(s => s.CreateAsync(It.IsAny<Announcement>(), It.IsAny<int>()))
            .Returns<Announcement, int>((a, _) => { a.Id = 51; return Task.FromResult(a); });
        var page = Announcements();
        page.Title = "Maintenance window";
        page.AnnouncementContent = BodySentinel;

        await page.OnPostCreateAsync();

        var row = TheRow("AnnouncementCreated", "Announcement");
        row.EntityId.Should().Be(51);
        row.Description.Should().Be("Created announcement Maintenance window (51)");
        (row.Action + row.EntityType + row.Description + row.Details).Should().NotContain(BodySentinel, "the announcement text is never recorded");
    }

    [Fact]
    public async Task Announcements_Create_WithoutATitle_WritesNoRow()
    {
        var page = Announcements();
        page.Title = " ";
        page.AnnouncementContent = "text";

        await page.OnPostCreateAsync();

        NoRow();
    }

    [Fact]
    public async Task Announcements_ToggleActive_WritesOneRow_SayingWhichWay()
    {
        AnnouncementService().Setup(s => s.GetByIdAsync(51)).ReturnsAsync(Notice(active: true));

        await Announcements().OnPostToggleActiveAsync(51);

        var row = TheRow("AnnouncementActiveChanged", "Announcement");
        row.EntityId.Should().Be(51);
        row.Description.Should().Be("Deactivated announcement Maintenance window (51)");
    }

    [Fact]
    public async Task Announcements_ToggleActive_FlashMessage_IsAPlainString()
    {
        // TempData is serialised after the handler returns; a LocalizedString in it throws on the real provider, after the change and its row are saved.
        AnnouncementService().Setup(s => s.GetByIdAsync(51)).ReturnsAsync(Notice(active: true));
        var page = Announcements();

        await page.OnPostToggleActiveAsync(51);

        page.TempData["SuccessMessage"].Should().BeOfType<string>();
    }

    [Fact]
    public async Task Announcements_ToggleActive_OfAMissingAnnouncement_WritesNoRow()
    {
        AnnouncementService().Setup(s => s.GetByIdAsync(51)).ReturnsAsync((Announcement?)null);

        await Announcements().OnPostToggleActiveAsync(51);

        NoRow();
    }

    [Fact]
    public async Task Announcements_Delete_WritesOneRow_NamingTheAnnouncement()
    {
        AnnouncementService().Setup(s => s.GetByIdAsync(51)).ReturnsAsync(Notice());

        await Announcements().OnPostDeleteAsync(51);

        var row = TheRow("AnnouncementDeleted", "Announcement");
        row.EntityId.Should().Be(51);
        row.Description.Should().Be("Deleted announcement Maintenance window (51)");
    }

    [Fact]
    public async Task Announcements_Delete_OfAMissingAnnouncement_WritesNoRow()
    {
        AnnouncementService().Setup(s => s.GetByIdAsync(51)).ReturnsAsync((Announcement?)null);

        await Announcements().OnPostDeleteAsync(51);

        NoRow();
        AnnouncementService().Verify(s => s.DeleteAsync(It.IsAny<int>()), Times.Never);
    }

    // ================================================================ E-mail templates

    private EmailTemplatesModel Templates() => _kit.Page<EmailTemplatesModel>(Actor);

    private Mock<IEmailTemplateService> TemplateService() => _kit.Double<IEmailTemplateService>();

    [Fact]
    public async Task EmailTemplates_Save_WritesOneRow_WithTheTypeAndNeverTheMessage()
    {
        TemplateService().Setup(s => s.SaveTemplateAsync(EmailTemplateType.ShiftAssigned, It.IsAny<string>(), true, Actor))
            .ReturnsAsync(new EmailTemplateCustomization { Id = 61, CompanyId = Desk, TemplateType = EmailTemplateType.ShiftAssigned });
        var page = Templates();
        page.EditingTemplateType = EmailTemplateType.ShiftAssigned;
        page.CustomMessage = BodySentinel;
        page.IsEnabled = true;

        await page.OnPostSaveTemplateAsync();

        var row = TheRow("EmailTemplateSaved", "EmailTemplate");
        row.EntityId.Should().Be(61);
        row.Description.Should().Be("Saved e-mail template ShiftAssigned (61), enabled");
        (row.Action + row.EntityType + row.Description + row.Details).Should().NotContain(BodySentinel, "the template message is never recorded");
    }

    [Fact]
    public async Task EmailTemplates_Save_WhenTheServiceThrows_WritesNoRow()
    {
        TemplateService().Setup(s => s.SaveTemplateAsync(It.IsAny<EmailTemplateType>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("db is busy"));
        var page = Templates();
        page.EditingTemplateType = EmailTemplateType.ShiftAssigned;
        page.CustomMessage = "text";

        await page.OnPostSaveTemplateAsync();

        NoRow();
    }

    [Fact]
    public async Task EmailTemplates_Reset_WritesOneRow_WithTheType()
    {
        TemplateService().Setup(s => s.SaveTemplateAsync(EmailTemplateType.ShiftChanged, string.Empty, false, Actor))
            .ReturnsAsync(new EmailTemplateCustomization { Id = 62, CompanyId = Desk, TemplateType = EmailTemplateType.ShiftChanged });

        await Templates().OnPostResetTemplateAsync(EmailTemplateType.ShiftChanged);

        var row = TheRow("EmailTemplateReset", "EmailTemplate");
        row.EntityId.Should().Be(62);
        row.Description.Should().Be("Reset e-mail template ShiftChanged (62)");
    }

    [Fact]
    public async Task EmailTemplates_Reset_WhenTheServiceThrows_WritesNoRow()
    {
        TemplateService().Setup(s => s.SaveTemplateAsync(It.IsAny<EmailTemplateType>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>()))
            .ThrowsAsync(new InvalidOperationException("db is busy"));

        await Templates().OnPostResetTemplateAsync(EmailTemplateType.ShiftChanged);

        NoRow();
    }

    [Fact]
    public async Task EmailTemplates_ApplyToAllDesks_WritesOneRow_ForAllTheDesks_AndNeverTheMessage()
    {
        var page = Templates();
        page.EditingTemplateType = EmailTemplateType.ShiftAssigned;
        page.CustomMessage = BodySentinel;
        page.IsEnabled = true;

        await page.OnPostApplyToAllCompaniesAsync();

        var row = TheRow("EmailTemplateAppliedToAllDesks", "EmailTemplate");
        row.EntityId.Should().BeNull("one row for many desks has no single record");
        row.Description.Should().Be("Applied e-mail template ShiftAssigned to 2 desks");
        (row.Action + row.EntityType + row.Description + row.Details).Should().NotContain(BodySentinel);
        (await _kit.Db.EmailTemplateCustomizations.IgnoreQueryFilters().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task EmailTemplates_ApplyToAllDesks_WithATooLongMessage_WritesNoRow()
    {
        var page = Templates();
        page.EditingTemplateType = EmailTemplateType.ShiftAssigned;
        page.CustomMessage = new string('x', 2001);

        await page.OnPostApplyToAllCompaniesAsync();

        NoRow();
        (await _kit.Db.EmailTemplateCustomizations.IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }
}
