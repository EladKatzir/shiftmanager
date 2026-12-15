using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b (deferred site): the "where to focus" list of the Justice drawer labelled an unfilled shift with the computed English
/// name of its shift type, whatever the viewer's language and whatever the desk had renamed it to. The label now uses the
/// company-localization resolver for the VIEWED desk (not the instance's stamp) in the UI language. The scope, the deficit
/// arithmetic and the order of the holes are untouched. Real SQLite; the resolver is a recording double.
/// </summary>
public sealed class JusticeHoleLabelNamesTests : IDisposable
{
    private const int ViewedDesk = 1;
    private const int StampDesk = 2;
    private static readonly DateOnly Day = new(2027, 7, 10);

    private readonly SqliteConnection _connection = new("DataSource=:memory:;Foreign Keys=False");
    private readonly AppDbContext _db;
    private readonly ShiftNameResolverDouble _names = new();
    private readonly JusticeService _service;

    public JusticeHoleLabelNamesTests()
    {
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "A", DisplayName = "A" });
        _db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M" });
        _db.Companies.AddRange(
            new Company { Id = ViewedDesk, MoleculeId = 1, Name = "Viewed", DisplayName = "Viewed" },
            new Company { Id = StampDesk, MoleculeId = 1, Name = "Stamp", DisplayName = "Stamp" });
        _db.ShiftTypes.Add(new ShiftType { Id = 700, Key = "MORNING_J", NameEn = "Morning J", NameHe = "בוקר ג", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), MoleculeId = 1, CompanyId = StampDesk });
        _db.ShiftInstances.Add(new ShiftInstance { Id = 7000, CompanyId = StampDesk, ShiftTypeId = 700, WorkDate = Day, StaffingRequired = 2 });
        _db.SaveChanges();

        _service = new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>(),
            names: _names.Object, tenantResolver: new PersonShiftWorld.PinnedDeskTenant(ViewedDesk));
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static JusticeQuery MoleculeShiftQuery() => new(
        Scope: JusticeScope.Molecule, ScopeId: 1,
        PeriodStart: new DateOnly(2027, 7, 1), PeriodEnd: new DateOnly(2027, 7, 31),
        WorkType: JusticeWorkType.Shift, ExcludeExemptShifts: false, Level: JusticeLevel.UsersInCompany);

    [Fact]
    public async Task AnUnfilledShiftHole_IsLabelledWithTheShiftTypesHebrewName_ForAHebrewViewer_AndTheViewedDesk()
    {
        using var _ = UiCulture.Set("he-IL");

        var view = await _service.GetInContextViewAsync(MoleculeShiftQuery());

        var hole = view.WhereToFocus.Should().ContainSingle().Subject;
        hole.Kind.Should().Be("shift");
        hole.Label.Should().EndWith("— בוקר ג");
        hole.Deficit.Should().Be(2, "the deficit arithmetic is untouched");
        _names.Calls.Should().ContainSingle().Which.Should().Be(new ShiftNameResolverDouble.Call("MORNING_J", ViewedDesk, "he-IL"),
            "the desk is the viewed desk (overrides are read through the tenant filter), not the instance's stamp");
    }

    [Fact]
    public async Task AnUnfilledShiftHole_InEnglish_IsLabelledWithTheEnglishName()
    {
        using var _ = UiCulture.Set("en-US");

        var view = await _service.GetInContextViewAsync(MoleculeShiftQuery());

        view.WhereToFocus.Should().ContainSingle().Which.Label.Should().EndWith("— Morning J");
    }

    [Fact]
    public async Task TheResolverIsAskedOncePerDistinctShiftType_NotOncePerHole()
    {
        _db.ShiftInstances.Add(new ShiftInstance { Id = 7001, CompanyId = StampDesk, ShiftTypeId = 700, WorkDate = Day.AddDays(1), StaffingRequired = 1 });
        await _db.SaveChangesAsync();
        using var _ = UiCulture.Set("he-IL");

        var view = await _service.GetInContextViewAsync(MoleculeShiftQuery());

        view.WhereToFocus.Should().HaveCount(2);
        _names.Calls.Should().ContainSingle("one call per distinct shift type");
    }

    [Fact]
    public async Task WithoutTheLocalizationStack_TheLabelKeepsTheLegacyComputedName()
    {
        var plain = new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>());
        using var _ = UiCulture.Set("he-IL");

        var view = await plain.GetInContextViewAsync(MoleculeShiftQuery());

        view.WhereToFocus.Should().ContainSingle().Which.Label.Should().Contain("Morning J");
    }
}
