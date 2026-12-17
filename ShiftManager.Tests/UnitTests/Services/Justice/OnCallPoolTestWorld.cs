using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The shared fixture of the B4 on-call tests (pool rule, builder, where-to-focus, query budget): a real SQLite database (never
/// the in-memory provider, which hides translation bugs) with one project, two areas and this shape. This helper holds no test cases;
/// it is B4's own file (batch-specific name) so no other batch's helper is edited.
/// <code>
/// Area 1 (the area under test)
///   Molecule A (id 1): Desk A1 (1), Desk A2 (2), HQ desk (4, IsHeadquarters), seeded test desk (5, "test-company-empty")
///   Molecule B (id 2): Desk B1 (3)
/// Area 2 (another area)
///   Molecule C (id 3): Desk C1 (6)
/// </code>
/// </summary>
internal sealed class OnCallPoolTestWorld : IDisposable
{
    public const int AreaId = 1;
    public const int OtherAreaId = 2;
    public const int MoleculeA = 1;
    public const int MoleculeB = 2;
    public const int MoleculeC = 3;
    public const int DeskA1 = 1;
    public const int DeskA2 = 2;
    public const int DeskB1 = 3;
    public const int DeskHq = 4;
    public const int DeskTest = 5;
    public const int DeskC1 = 6;

    private readonly SqliteConnection _connection;

    public OnCallPoolTestWorld(AnnotationQueryCounter? counter = null)
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection);
        if (counter != null) options.AddInterceptors(counter);
        Db = new AppDbContext(options.Options);
        Db.Database.EnsureCreated();
        SeedHierarchy();
    }

    public AppDbContext Db { get; }

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }

    private void SeedHierarchy()
    {
        Db.Projects.Add(new Project { Id = 1, Name = "Project", DisplayName = "Project" });
        Db.Areas.AddRange(
            new Area { Id = AreaId, ProjectId = 1, Name = "Area One", DisplayName = "Area One" },
            new Area { Id = OtherAreaId, ProjectId = 1, Name = "Area Two", DisplayName = "Area Two" });
        Db.Molecules.AddRange(
            new Molecule { Id = MoleculeA, AreaId = AreaId, Name = "Mol A", DisplayName = "Mol A", Type = MoleculeType.Workforce },
            new Molecule { Id = MoleculeB, AreaId = AreaId, Name = "Mol B", DisplayName = "Mol B", Type = MoleculeType.Workforce },
            new Molecule { Id = MoleculeC, AreaId = OtherAreaId, Name = "Mol C", DisplayName = "Mol C", Type = MoleculeType.Workforce });
        Db.Companies.AddRange(
            new Company { Id = DeskA1, Name = "Desk A1", DisplayName = "Desk A1", NameHe = "דסק א1", Slug = "desk-a1", MoleculeId = MoleculeA },
            new Company { Id = DeskA2, Name = "Desk A2", DisplayName = "Desk A2", Slug = "desk-a2", MoleculeId = MoleculeA },
            new Company { Id = DeskB1, Name = "Desk B1", DisplayName = "Desk B1", Slug = "desk-b1", MoleculeId = MoleculeB },
            new Company { Id = DeskHq, Name = "HQ", DisplayName = "HQ", Slug = "hq-a", MoleculeId = MoleculeA, IsHeadquarters = true },
            new Company
            {
                Id = DeskTest, Name = "Test Desk", DisplayName = "Test Desk", Slug = TestDataSeed.TestCompanies.EmptyCalendarCompanySlug,
                MoleculeId = MoleculeA,
            },
            new Company { Id = DeskC1, Name = "Desk C1", DisplayName = "Desk C1", Slug = "desk-c1", MoleculeId = MoleculeC });
        Db.SaveChanges();
    }

    /// <summary>A person on <paramref name="deskId"/> (default Desk A1), saved.</summary>
    public AppUser User(string name, int deskId = DeskA1, MilitaryRank rank = MilitaryRank.Turai, bool active = true,
        AccountType accountType = AccountType.Standard, string? avatarFileName = null)
    {
        var user = new AppUser
        {
            CompanyId = deskId,
            Email = name.ToLowerInvariant().Replace(' ', '.') + "@test.local",
            DisplayName = name,
            Rank = rank,
            IsActive = active,
            AccountType = accountType,
            AvatarFileName = avatarFileName,
        };
        Db.Users.Add(user);
        Db.SaveChanges();
        return user;
    }

    /// <summary>One on-duty row (active unless <paramref name="canceled"/>), created at <paramref name="createdAtUtc"/>, saved.</summary>
    public OnDuty Duty(AppUser user, DateOnly date, DateTime createdAtUtc, int type = 0, bool canceled = false)
    {
        var duty = new OnDuty
        {
            UserId = user.Id,
            Date = date,
            Type = (OnDutyType)type,
            CreatedBy = user.Id,
            CreatedAt = createdAtUtc,
            CanceledAt = canceled ? createdAtUtc.AddHours(1) : null,
            CanceledBy = canceled ? user.Id : null,
        };
        Db.OnDuties.Add(duty);
        Db.SaveChanges();
        return duty;
    }

    /// <summary>An explicit pool switch, saved.</summary>
    public UserOnDutyPool Pool(AppUser user, int typeValue, OnCallPoolMode mode, DateTime setAtUtc, int? setBy = null)
    {
        var row = new UserOnDutyPool { UserId = user.Id, TypeValue = typeValue, Mode = mode, SetAt = setAtUtc, SetByUserId = setBy };
        Db.UserOnDutyPools.Add(row);
        Db.SaveChanges();
        return row;
    }

    /// <summary>A custom duty type (config row), saved.</summary>
    public OnDutyTypeConfig CustomType(int typeValue, string nameEn, string nameHe, bool active = true, bool officerOnly = false)
    {
        var config = new OnDutyTypeConfig
        {
            TypeValue = typeValue, NameEn = nameEn, NameHe = nameHe, IsActive = active, RequiresOfficerRank = officerOnly, CreatedBy = 1,
        };
        Db.OnDutyTypeConfigs.Add(config);
        Db.SaveChanges();
        return config;
    }

    /// <summary>A staged-only on-call draft cell naming <paramref name="user"/> (no OnDuty row exists), saved.</summary>
    public DraftDutyCell StagedDraft(AppUser user, DateOnly date, int dutyTypeValue = 0)
    {
        var cell = new DraftDutyCell
        {
            DraftSessionId = 1,
            DutyTypeValue = dutyTypeValue,
            WorkDate = date,
            BaselineUserIds = "",
            StagedUserIds = user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        Db.DraftDutyCells.Add(cell);
        Db.SaveChanges();
        return cell;
    }

    /// <summary>UTC noon of a calendar day, the "created at" / "set at" stamp used throughout the on-call tests.</summary>
    public static DateTime Utc(int year, int month, int day, int hour = 12)
        => new(year, month, day, hour, 0, 0, DateTimeKind.Utc);
}
