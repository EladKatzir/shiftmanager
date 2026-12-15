using FluentAssertions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-15 (O4c, PD-1): the BR / "company on call" widget pinned BOTH stamps to one desk
/// (<c>si.CompanyId == desk</c> and <c>sa.CompanyId == desk</c>). The desk's person on a BR shift whose instance is stamped
/// with another desk (HQ) never showed; the desk's on-call people are the assignment rows stamped with the desk.
/// Real SQLite (the widget reads with IgnoreQueryFilters; the bound is <c>sa.CompanyId == desk</c>).
/// </summary>
public sealed class WidgetServiceBrCrossDeskTests : IDisposable
{
    private const int BrType = 302;
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public WidgetServiceBrCrossDeskTests()
    {
        _world.Db.ShiftTypes.Add(new ShiftType
        {
            Id = BrType,
            Key = "BR_ONCALL",
            NameEn = "BR on call",
            Scope = ShiftScope.Molecule,
            MoleculeId = ShiftAssignScopeWorld.Molecule1,
            JobTypeId = ShiftAssignScopeWorld.Alhut,
            Start = new TimeOnly(0, 0),
            End = new TimeOnly(23, 59)
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose() => _world.Dispose();

    private static WidgetService Service(AppDbContext db)
        => new(db, Mock.Of<IGrantService>(), Mock.Of<IStoreService>(), Mock.Of<IQuickInfoConfigService>(), new ShiftNameResolverDouble().Object,
            new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));

    private static readonly DateTime Date = PersonShiftWorld.Day(2).ToDateTime(TimeOnly.MinValue);

    [Fact]
    public async Task CompanyOnCall_ListsTheDesksPersonOnAnHqStampedBrInstance()
    {
        _world.Add(BrType, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var contacts = await Service(db).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date);

        contacts.Select(c => c.UserId).Should().Equal(new[] { PersonShiftWorld.Viewer });
    }

    [Fact]
    public async Task CompanyOnCall_NeverListsAnotherDesksPerson_OnAnInstanceStampedWithThisDesk()
    {
        _world.Add(BrType, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var contacts = await Service(db).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date);

        contacts.Should().BeEmpty();
    }

    [Fact]
    public async Task CompanyOnCall_BothDesksOnOneSharedInstance_EachSeesItsOwnPerson()
    {
        _world.Add(BrType, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await Service(db).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date)).Select(c => c.UserId).Should().Equal(new[] { PersonShiftWorld.Viewer });
        (await Service(db).GetCompanyOnCallAsync(PersonShiftWorld.Foreign, Date)).Select(c => c.UserId).Should().Equal(new[] { PersonShiftWorld.Other });
    }

    [Fact]
    public async Task CompanyOnCall_SingleDeskInstance_Unchanged()
    {
        _world.Add(BrType, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await Service(db).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date)).Select(c => c.UserId).Should().Equal(new[] { PersonShiftWorld.Viewer });
    }

    [Fact]
    public async Task CompanyOnCall_OtherDate_IsEmpty()
    {
        _world.Add(BrType, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await Service(db).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date)).Should().BeEmpty();
    }
}
