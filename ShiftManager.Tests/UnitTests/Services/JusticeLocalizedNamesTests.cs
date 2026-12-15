using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12a (O4b): the Justice table named desks, molecules and the per-user desk tag with the English slug (<c>Company.Name</c>,
/// <c>Molecule.Name</c>) whatever the viewer's language. The rule is the app's own: a desk shows <c>NameHe</c> in Hebrew and
/// <c>DisplayName ?? Name</c> otherwise (<see cref="Company.ResolveLocalizedName"/>); a molecule shows its <c>DisplayName</c> when it
/// has one, else its <c>Name</c>. Rows also carry the English slug in <see cref="JusticeRow.Key"/> (the CSV's trailing <c>Key</c>
/// column, Q18 = A), so a name never has to be reverse-engineered from the displayed text.
///
/// Real SQLite, the real <see cref="JusticeService"/>; the eligibility services are not used by the row builders.
/// </summary>
public sealed class JusticeLocalizedNamesTests : IDisposable
{
    private const int AreaId = 1;
    private const int MoleculeId = 1;      // "Oren" / "אורן"
    private const int OtherMoleculeId = 2; // "Gefen", no DisplayName at all (falls back to Name)
    private const int CampsId = 1;         // Name "Camps", NameHe "מחנות", DisplayName "Camps desk"
    private const int StaffId = 2;         // Name "Staff", NameHe "סגל", no DisplayName
    private const int HqId = 3;            // headquarters: never listed

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly JusticeService _service;

    public JusticeLocalizedNamesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = AreaId, ProjectId = 0, Name = "190", DisplayName = "190" });
        _db.Molecules.AddRange(
            new Molecule { Id = MoleculeId, AreaId = AreaId, Name = "Oren", DisplayName = "אורן" },
            new Molecule { Id = OtherMoleculeId, AreaId = AreaId, Name = "Gefen", DisplayName = "" });
        _db.Companies.AddRange(
            new Company { Id = CampsId, MoleculeId = MoleculeId, Name = "Camps", NameHe = "מחנות", DisplayName = "Camps desk" },
            new Company { Id = StaffId, MoleculeId = MoleculeId, Name = "Staff", NameHe = "סגל" },
            new Company { Id = HqId, MoleculeId = MoleculeId, Name = "HQ", NameHe = "מטה", IsHeadquarters = true });
        _db.Users.AddRange(
            new AppUser { Id = 101, Email = "a@camps.test", DisplayName = "Talia", CompanyId = CampsId, IsActive = true, Role = UserRole.Employee },
            new AppUser { Id = 102, Email = "b@staff.test", DisplayName = "Noa", CompanyId = StaffId, IsActive = true, Role = UserRole.Employee });
        _db.SaveChanges();

        _service = new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>());
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static JusticeQuery Query(JusticeLevel level, JusticeScope scope, int scopeId) => new(
        Scope: scope, ScopeId: scopeId,
        PeriodStart: new DateOnly(2026, 5, 1), PeriodEnd: new DateOnly(2026, 5, 31),
        WorkType: JusticeWorkType.Chore, ExcludeExemptShifts: false, Level: level);

    [Fact]
    public async Task CompaniesInMolecule_RowNames_AreHebrew_InHebrewUi()
    {
        using var _ = new CultureScope("he-IL");

        var view = await _service.GetJusticeViewAsync(Query(JusticeLevel.CompaniesInMolecule, JusticeScope.Molecule, MoleculeId));

        view.Rows.Select(r => r.Name).Should().BeEquivalentTo(new[] { "מחנות", "סגל" }, "HQ desks are never listed and the names are the viewer's language");
    }

    [Fact]
    public async Task CompaniesInMolecule_RowNames_FollowTheDisplayNameRule_InEnglishUi()
    {
        using var _ = new CultureScope("en-US");

        var view = await _service.GetJusticeViewAsync(Query(JusticeLevel.CompaniesInMolecule, JusticeScope.Molecule, MoleculeId));

        view.Rows.Select(r => r.Name).Should().BeEquivalentTo(new[] { "Camps desk", "Staff" }, "outside Hebrew a desk shows DisplayName, else Name");
    }

    [Fact]
    public async Task CompaniesInMolecule_RowKey_IsTheEnglishSlug_InEveryLanguage()
    {
        using var _ = new CultureScope("he-IL");

        var view = await _service.GetJusticeViewAsync(Query(JusticeLevel.CompaniesInMolecule, JusticeScope.Molecule, MoleculeId));

        view.Rows.Select(r => r.Key).Should().BeEquivalentTo(new[] { "Camps", "Staff" }, "the CSV's Key column carries the slug next to the localized name (Q18 = A)");
    }

    [Fact]
    public async Task MoleculesInArea_RowNames_UseTheMoleculeDisplayName_ElseTheName()
    {
        using var _ = new CultureScope("he-IL");

        var view = await _service.GetJusticeViewAsync(Query(JusticeLevel.MoleculesInArea, JusticeScope.Area, AreaId));

        view.Rows.Select(r => r.Name).Should().BeEquivalentTo(new[] { "אורן", "Gefen" }, "a blank DisplayName falls back to Name, never to an empty label");
        view.Rows.Select(r => r.Key).Should().BeEquivalentTo(new[] { "Oren", "Gefen" });
    }

    [Fact]
    public async Task UsersInMolecule_GroupTag_IsTheLocalizedDeskName_InHebrewUi()
    {
        using var _ = new CultureScope("he-IL");

        var view = await _service.GetJusticeViewAsync(Query(JusticeLevel.UsersInMolecule, JusticeScope.Molecule, MoleculeId));

        view.Rows.ToDictionary(r => r.Name, r => r.GroupLabel).Should().Equal(new Dictionary<string, string?>
        {
            ["Talia"] = "מחנות",
            ["Noa"] = "סגל",
        });
    }

    [Fact]
    public async Task UsersInMolecule_GroupTag_FollowsTheDisplayNameRule_InEnglishUi()
    {
        using var _ = new CultureScope("en-US");

        var view = await _service.GetJusticeViewAsync(Query(JusticeLevel.UsersInMolecule, JusticeScope.Molecule, MoleculeId));

        view.Rows.ToDictionary(r => r.Name, r => r.GroupLabel).Should().Equal(new Dictionary<string, string?>
        {
            ["Talia"] = "Camps desk",
            ["Noa"] = "Staff",
        });
    }
}
