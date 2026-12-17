using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 section 4.9 / 7.7 ("reach unchanged"): WHO the drawer helper lists is exactly what it was before the redesign,
/// including the odd fallback (a desk with no eligible people lists every active user of the desk). Written FIRST and green against
/// the pre-redesign code; the re-base only changes how a <see cref="HoleSelector"/> is built (the three factories at the bottom),
/// never the expected user sets.
///
/// <para>Users: <c>U1</c> no job type, <c>U2</c> job type A, <c>U3</c> job type B, <c>U4</c> not DoesShifts, <c>U5</c> group user,
/// <c>U6</c> inactive.</para>
/// </summary>
public sealed class JusticeReachTests : IDisposable
{
    private const int MoleculeId = 1;
    private const int DeskA = 1;       // the desk the hole is on
    private const int DeskB = 2;       // second desk of the same molecule
    private const int HqDesk = 3;      // headquarters of the same molecule
    private const int JobA = 11;
    private const int JobB = 12;

    private static readonly DateOnly Day = new(2026, 12, 16);

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly JusticeService _service;

    public JusticeReachTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "Area", DisplayName = "Area" });
        _db.Molecules.Add(new Molecule { Id = MoleculeId, AreaId = 1, Name = "Mol", DisplayName = "Mol" });
        _db.Companies.AddRange(
            new Company { Id = DeskA, MoleculeId = MoleculeId, Name = "A", DisplayName = "A" },
            new Company { Id = DeskB, MoleculeId = MoleculeId, Name = "B", DisplayName = "B" },
            new Company { Id = HqDesk, MoleculeId = MoleculeId, Name = "HQ", DisplayName = "HQ", IsHeadquarters = true });
        _db.SaveChanges();

        var shifts = new Mock<IShiftAssignmentService>();
        shifts.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, [], []));
        var chores = new Mock<IChoreService>();
        chores.Setup(s => s.ValidateChoreAssignmentAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChoreAssignmentValidation(true, [], []));
        var duties = new Mock<IOnDutyService>();
        duties.Setup(s => s.ValidateOnDutyAssignmentAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<OnDutyType>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OnDutyAssignmentValidation(true, [], []));

        _service = new JusticeService(_db, shifts.Object, chores.Object, duties.Object);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private AppUser User(int id, int desk, bool doesShifts = true, int? jobType = null, AccountType type = AccountType.Standard, bool active = true)
    {
        var user = new AppUser
        {
            Id = id, Email = $"u{id}@t.test", DisplayName = $"U{id}", CompanyId = desk, IsActive = active, Role = UserRole.Employee,
            DoesShifts = doesShifts, JobTypeId = jobType, AccountType = type,
        };
        _db.Users.Add(user);
        return user;
    }

    private async Task<int[]> ReachAsync(HoleSelector hole)
    {
        var result = await _service.GetEligibleCandidatesAsync(hole);
        return result.Candidates.Concat(result.HardBlocked).Select(c => c.UserId).OrderBy(id => id).ToArray();
    }

    [Fact]
    public async Task Shift_Primary_IsTheDoesShiftsNonGroupUsersOfTheInstanceDesk_CutByTheShiftTypesJobType()
    {
        User(1, DeskA);                                  // no job type: always passes the cut
        User(2, DeskA, jobType: JobA);
        User(3, DeskA, jobType: JobB);
        User(4, DeskA, doesShifts: false);               // not a shift-doer: not in the primary list
        User(5, DeskA, type: AccountType.GroupUser);     // a group user is never a row
        User(6, DeskA, active: false);                   // inactive
        User(7, DeskB);                                  // another desk
        await _db.SaveChangesAsync();

        (await ReachAsync(ShiftHole(DeskA, jobType: null))).Should().Equal(1, 2, 3);
        (await ReachAsync(ShiftHole(DeskA, jobType: JobA))).Should().Equal(new[] { 1, 2 }, "job type A keeps untyped and A people, cuts B");
    }

    [Fact]
    public async Task Shift_Fallback_IsEveryActiveUserOfTheDesk_WhenThePrimaryListIsEmpty()
    {
        User(1, DeskA, doesShifts: false);
        User(2, DeskA, type: AccountType.GroupUser);
        User(3, DeskA, active: false);
        User(4, DeskB);
        await _db.SaveChangesAsync();

        (await ReachAsync(ShiftHole(DeskA, jobType: null))).Should().Equal(new[] { 1, 2 },
            "no DoesShifts non-group user: today's fallback lists every ACTIVE user of the desk, group users and non-shift-doers included");
    }

    [Fact]
    public async Task Chore_Primary_IsEveryNonGroupUserOfTheTargetsDesk_WithoutADoesShiftsOrDoesChoresCut()
    {
        User(1, DeskA);
        User(2, DeskA, doesShifts: false);
        User(3, DeskA, type: AccountType.GroupUser);
        User(4, DeskA, active: false);
        User(5, DeskB);
        await _db.SaveChangesAsync();

        (await ReachAsync(ChoreHole(DeskA))).Should().Equal(1, 2);
    }

    [Fact]
    public async Task Chore_Fallback_IsEveryActiveUserOfTheDesk_WhenOnlyGroupUsersAreThere()
    {
        User(1, DeskA, type: AccountType.GroupUser);
        User(2, DeskA, active: false);
        User(3, DeskB);
        await _db.SaveChangesAsync();

        (await ReachAsync(ChoreHole(DeskA))).Should().Equal(1);
    }

    [Fact]
    public async Task OnDuty_IsEveryActiveUserOfTheNonHqDesksOfTheCallersMolecule()
    {
        User(1, DeskA);
        User(2, DeskB, doesShifts: false);
        User(3, DeskB, type: AccountType.GroupUser);
        User(4, HqDesk);                                  // headquarters are excluded from every count
        User(5, DeskA, active: false);
        _db.Molecules.Add(new Molecule { Id = 2, AreaId = 1, Name = "Other", DisplayName = "Other" });
        _db.Companies.Add(new Company { Id = 9, MoleculeId = 2, Name = "Elsewhere", DisplayName = "Elsewhere" });
        User(6, 9);                                       // a desk of another molecule
        await _db.SaveChangesAsync();

        (await ReachAsync(OnDutyHole(MoleculeId))).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task Shift_TheFallbackIsDecidedOnTheUncutPrimaryList_SoTheJobTypeCutRunsAfterIt()
    {
        // U1, U2 are shift-doers of job type B; U3 is active, not a shift-doer, job type A. The hole's shift type is job type A.
        User(1, DeskA, jobType: JobB);
        User(2, DeskA, jobType: JobB);
        User(3, DeskA, doesShifts: false, jobType: JobA);
        await _db.SaveChangesAsync();

        (await ReachAsync(ShiftHole(DeskA, jobType: JobA))).Should().BeEmpty(
            "the primary list (U1, U2) is not empty, so no fallback runs; the job-type cut then removes both. A cut-first re-base would list U3.");
    }

    // ---- how a HoleSelector is built (the only lines the re-base touches) -------------------------------------------------

    private static HoleSelector ShiftHole(int desk, int? jobType) => new(
        Kind: "shift", ShiftInstanceId: 500, Date: Day, CompanyId: desk, JobTypeId: jobType, DutyTypeValue: null, MoleculeId: null,
        ParentScope: new JusticeQuery(JusticeScope.Company, desk, Day.AddDays(-15), Day.AddDays(15), JusticeWorkType.Shift, true, JusticeLevel.UsersInCompany));

    private static HoleSelector ChoreHole(int desk) => new(
        Kind: "chore", ShiftInstanceId: null, Date: Day, CompanyId: desk, JobTypeId: null, DutyTypeValue: null, MoleculeId: MoleculeId,
        ParentScope: new JusticeQuery(JusticeScope.Company, desk, Day.AddDays(-15), Day.AddDays(15), JusticeWorkType.Chore, false, JusticeLevel.UsersInCompany));

    private static HoleSelector OnDutyHole(int molecule) => new(
        Kind: "onduty", ShiftInstanceId: null, Date: Day, CompanyId: null, JobTypeId: null, DutyTypeValue: (int)OnDutyType.Hakam, MoleculeId: molecule,
        ParentScope: new JusticeQuery(JusticeScope.Molecule, molecule, Day.AddDays(-15), Day.AddDays(15), JusticeWorkType.OnDuty, false, JusticeLevel.UsersInCompany));
}
