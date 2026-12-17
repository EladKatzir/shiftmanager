using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The real-SQLite world of the B3 tests (Shifts and Chores builders). One in-memory database, seeded through a plain context,
/// and read through FRESH contexts that carry a tenant resolver pinned to one desk, so the tenant query filters of
/// ShiftInstance, ShiftAssignment, Chore and AppUser are live: a builder that forgets <c>IgnoreQueryFilters</c> loses every row
/// of another desk and the golden numbers fail. This helper holds no test cases.
/// </summary>
internal sealed class JusticeB3World : IDisposable
{
    public const int AreaId = 1;
    public const int MoleculeId = 1;
    public const int JobTypeId = 1;

    /// <summary>"Today" of every B3 test (the plan's golden date, a Wednesday).</summary>
    public static readonly DateOnly Today = new(2026, 12, 16);

    public static readonly FairnessPeriod December =
        new(FairnessPeriodKind.Month, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), false);

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private int _nextInstance = 100000;

    public JusticeB3World()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        Seed = new AppDbContext(_options);
        Seed.Database.EnsureCreated();
    }

    /// <summary>The seeding context (no tenant resolver, so no filters).</summary>
    public AppDbContext Seed { get; }

    /// <summary>The desk the tenant resolver of <see cref="NewDb"/> is pinned to.</summary>
    public int ViewedDesk { get; set; } = 10;

    public void Dispose()
    {
        Seed.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>A fresh context over the same database with the tenant filters live (pinned to <see cref="ViewedDesk"/>).</summary>
    public AppDbContext NewDb(params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection);
        if (interceptors.Length > 0) builder.AddInterceptors(interceptors);
        return new AppDbContext(builder.Options, new PersonShiftWorld.PinnedDeskTenant(ViewedDesk));
    }

    public ShiftsFairnessBuilder ShiftsBuilder(AppDbContext db, TimeProvider? clock = null,
        ICompanyLocalizationService? names = null, bool withTenant = false)
        => new(db, clock ?? FixedClock.OnLocalDate(Today), names,
            withTenant ? new PersonShiftWorld.PinnedDeskTenant(ViewedDesk) : null);

    public static ChoresFairnessBuilder ChoresBuilder(AppDbContext db, TimeProvider? clock = null)
        => new(db, clock ?? FixedClock.OnLocalDate(Today), null, null);

    /// <summary>The façade over real builders, for compare (it builds twice and merges).</summary>
    public JusticeService Service(AppDbContext db, TimeProvider? clock = null, ICompanyLocalizationService? names = null)
        => new(db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>(),
            clock ?? FixedClock.OnLocalDate(Today), names, names is null ? null : new PersonShiftWorld.PinnedDeskTenant(ViewedDesk));

    // ----- seeding -----

    public void Hierarchy(int moleculeId = MoleculeId, MoleculeType type = MoleculeType.Workforce, string? name = null)
    {
        if (!Seed.Areas.Any(a => a.Id == AreaId))
            Seed.Areas.Add(new Area { Id = AreaId, ProjectId = 0, Name = "Area", DisplayName = "Area" });
        Seed.Molecules.Add(new Molecule { Id = moleculeId, AreaId = AreaId, Name = name ?? $"Mol{moleculeId}", DisplayName = name ?? $"Mol{moleculeId}", Type = type });
        Seed.SaveChanges();
    }

    public void JobType(int id, string name, int sortOrder = 0, int areaId = AreaId, int? moleculeId = null)
    {
        Seed.JobTypes.Add(new JobType { Id = id, AreaId = areaId, MoleculeId = moleculeId, Name = name, DisplayName = name, SortOrder = sortOrder });
        Seed.SaveChanges();
    }

    public void Desk(int id, string name, int moleculeId = MoleculeId, string? slug = null, bool hq = false, string? nameHe = null,
        string? displayName = null)
    {
        Seed.Companies.Add(new Company { Id = id, MoleculeId = moleculeId, Name = name, DisplayName = displayName ?? name, NameHe = nameHe, Slug = slug, IsHeadquarters = hq });
        Seed.SaveChanges();
    }

    public void User(int id, int deskId, string? name = null, int? jobTypeId = JobTypeId, bool doesShifts = true, bool doesChores = true,
        AccountType accountType = AccountType.Standard, bool active = true, string? avatar = null)
    {
        Seed.Users.Add(new AppUser
        {
            Id = id, CompanyId = deskId, Email = $"u{id}@test.local", DisplayName = name ?? $"User {id}", JobTypeId = jobTypeId,
            DoesShifts = doesShifts, DoesChores = doesChores, AccountType = accountType, IsActive = active,
            Role = UserRole.Employee, AvatarFileName = avatar
        });
        Seed.SaveChanges();
    }

    public void ShiftType(int id, string key, int startHour, int endHour, int? moleculeId = MoleculeId, int? jobTypeId = JobTypeId,
        string? nameEn = null, string? nameHe = null, ShiftScope scope = ShiftScope.Molecule, int? areaId = null,
        int startMinute = 0, int endMinute = 0)
    {
        Seed.ShiftTypes.Add(new ShiftType
        {
            Id = id, Key = key, Scope = scope, MoleculeId = moleculeId, JobTypeId = jobTypeId, AreaId = areaId,
            NameEn = nameEn ?? key, NameHe = nameHe,
            Start = new TimeOnly(startHour, startMinute), End = new TimeOnly(endHour, endMinute)
        });
        Seed.SaveChanges();
    }

    /// <summary>Queues one assignment on a fresh instance. <paramref name="instanceDesk"/> / <paramref name="rowDesk"/> are the two provenance stamps.</summary>
    public void Shift(int userId, int shiftTypeId, DateOnly date, int instanceDesk, int? rowDesk = null, int staffing = 1)
    {
        var instanceId = _nextInstance++;
        Seed.ShiftInstances.Add(new ShiftInstance { Id = instanceId, CompanyId = instanceDesk, ShiftTypeId = shiftTypeId, WorkDate = date, StaffingRequired = staffing });
        Seed.ShiftAssignments.Add(new ShiftAssignment { Id = instanceId, CompanyId = rowDesk ?? instanceDesk, ShiftInstanceId = instanceId, UserId = userId });
    }

    /// <summary>Queues a shift instance with nobody on it (a hole).</summary>
    public int EmptyInstance(int shiftTypeId, DateOnly date, int instanceDesk, int staffing)
    {
        var instanceId = _nextInstance++;
        Seed.ShiftInstances.Add(new ShiftInstance { Id = instanceId, CompanyId = instanceDesk, ShiftTypeId = shiftTypeId, WorkDate = date, StaffingRequired = staffing });
        return instanceId;
    }

    public void Chore(int userId, int deskId, DateOnly date, int minutes = 480, int? moleculeId = MoleculeId, bool canceled = false)
    {
        Seed.Chores.Add(new Chore
        {
            CompanyId = deskId, MoleculeId = moleculeId, UserId = userId, Date = date, WeightMinutes = minutes,
            Title = "chore", CreatedAt = DateTime.UtcNow, CanceledAt = canceled ? DateTime.UtcNow : null
        });
    }

    public void Save() => Seed.SaveChanges();

    // ----- the G3 data of plan 7.4 (Shifts, one molecule, one job type, period December 2026, today Dec 16) -----

    public const int DeskS = 10;
    public const int DeskL = 20;
    public const int DeskZ = 30;
    public const int DeskT = 40;
    public const int MorningType = 100;
    public const int NightType = 101;

    /// <summary>(Morning done, Morning planned, Night done, Night planned) of S1..S7; S2 has nothing.</summary>
    public static readonly (int Md, int Mp, int Nd, int Np)[] SShifts =
    {
        (4, 1, 2, 0), (0, 0, 0, 0), (3, 0, 3, 1), (3, 0, 3, 0), (3, 1, 2, 0), (3, 0, 2, 1), (1, 1, 1, 0),
    };

    public static int SUserId(int index) => 1000 + index;          // S1 = 1001 .. S7 = 1007
    public static int LUserId(int index) => 2000 + index;          // L1 = 2001 .. L20 = 2020
    public const int SNonDoerId = 1008;                            // S's DoesShifts = false person, 2 shifts
    public const int TraineeShadowerId = 1009;                     // used by tests that need one

    /// <summary>L's totals: L1 5, L2..L18 4, L19 and L20 none; 2 nights for L1..L5 else 1; L1..L13 have one planned Morning.</summary>
    public static int LTotal(int index) => index == 1 ? 5 : index <= 18 ? 4 : 0;
    public static int LNights(int index) => index > 18 ? 0 : index <= 5 ? 2 : 1;
    public static int LPlanned(int index) => index <= 13 ? 1 : 0;

    private static DateOnly DoneDate(int n) => new(2026, 12, 1 + (n % 16));          // Dec 1 .. Dec 16
    private static DateOnly PlannedDate(int n) => new(2026, 12, 17 + (n % 15));      // Dec 17 .. Dec 31

    /// <summary>
    /// Desks S (7 eligible, 35 = 30 + 5) and L (20 eligible, 73 = 60 + 13), plus a Z desk whose two people do not do shifts, an
    /// HQ desk and a seeded test desk. One of S1's shifts sits on an instance stamped with L on BOTH provenance columns; S has a
    /// non-DoesShifts person with two shifts. The viewed desk is S, so every row stamped with L is hidden by a tenant filter.
    /// </summary>
    public void Golden3()
    {
        Hierarchy(MoleculeId, MoleculeType.Workforce, "Golden A");
        JobType(JobTypeId, "Alhut");
        Desk(DeskS, "S"); Desk(DeskL, "L"); Desk(DeskZ, "Z");
        Desk(99, "HQ", hq: true);
        Desk(98, "Test desk", slug: "test-company-empty");
        ShiftType(MorningType, "MORNING", 8, 16);
        ShiftType(NightType, "NIGHT", 0, 8);

        var n = 0;
        for (var i = 1; i <= 7; i++)
        {
            User(SUserId(i), DeskS, $"S{i}");
            var (md, mp, nd, np) = SShifts[i - 1];
            for (var k = 0; k < md; k++)
            {
                // The trap: S1's first done Morning shift is stamped with L on the instance AND on the assignment row.
                if (i == 1 && k == 0) Shift(SUserId(i), MorningType, DoneDate(n++), instanceDesk: DeskL, rowDesk: DeskL);
                else Shift(SUserId(i), MorningType, DoneDate(n++), DeskS);
            }
            for (var k = 0; k < mp; k++) Shift(SUserId(i), MorningType, PlannedDate(n++), DeskS);
            for (var k = 0; k < nd; k++) Shift(SUserId(i), NightType, DoneDate(n++), DeskS);
            for (var k = 0; k < np; k++) Shift(SUserId(i), NightType, PlannedDate(n++), DeskS);
        }

        // The ineligible person of S: not DoesShifts, two shifts that must be counted nowhere.
        User(SNonDoerId, DeskS, "S non-doer", doesShifts: false);
        Shift(SNonDoerId, MorningType, DoneDate(n++), DeskS);
        Shift(SNonDoerId, MorningType, DoneDate(n++), DeskS);

        for (var i = 1; i <= 20; i++)
        {
            User(LUserId(i), DeskL, $"L{i}");
            var total = LTotal(i);
            var nights = LNights(i);
            var planned = LPlanned(i);
            for (var k = 0; k < nights; k++) Shift(LUserId(i), NightType, DoneDate(n++), DeskL);
            for (var k = 0; k < total - nights; k++)
            {
                var isPlanned = k < planned;
                Shift(LUserId(i), MorningType, isPlanned ? PlannedDate(n++) : DoneDate(n++), DeskL);
            }
        }

        // Z: people who do not do shifts (G3c).
        User(3001, DeskZ, "Z1", doesShifts: false);
        User(3002, DeskZ, "Z2", doesShifts: false);
        Shift(3001, MorningType, DoneDate(n++), DeskZ);

        // HQ and the seeded test desk: people with shifts that must never appear.
        User(9901, 99, "HQ person");
        User(9801, 98, "Test person");
        Shift(9901, MorningType, DoneDate(n++), 99);
        Shift(9801, MorningType, DoneDate(n++), 98);
        Save();
    }

    /// <summary>The "then" data of G4: 28 shifts of S and 80 of L in November (four per person, S2 included).</summary>
    public void GoldenThen()
    {
        for (var i = 1; i <= 7; i++)
            for (var k = 0; k < 4; k++) Shift(SUserId(i), MorningType, new DateOnly(2026, 11, 1 + k), DeskS);
        for (var i = 1; i <= 20; i++)
            for (var k = 0; k < 4; k++) Shift(LUserId(i), MorningType, new DateOnly(2026, 11, 1 + k), DeskL);
        Save();
    }

    /// <summary>G3b: desk T, 3 eligible people, 21 = 18 + 3 (Morning, Dec), joined to the G3 world.</summary>
    public void AddDeskT()
    {
        Desk(DeskT, "T");
        var n = 200;
        for (var i = 1; i <= 3; i++)
        {
            User(4000 + i, DeskT, $"T{i}");
            for (var k = 0; k < 7; k++)
            {
                var planned = (i - 1) * 7 + k >= 18;
                Shift(4000 + i, MorningType, planned ? PlannedDate(n++) : DoneDate(n++), DeskT);
            }
        }
        Save();
    }

    /// <summary>The smallest Shifts world: molecule 1, job type 1, desk 10 "Alpha", <paramref name="people"/> eligible people (ids 1..n), a Morning type (100).</summary>
    public void Basic(int people = 4)
    {
        Hierarchy(MoleculeId, MoleculeType.Workforce, "Golden A");
        JobType(JobTypeId, "Alhut");
        Desk(10, "Alpha");
        ShiftType(MorningType, "MORNING", 8, 16);
        for (var i = 1; i <= people; i++) User(i, 10, $"U{i}");
        Save();
    }

    /// <summary>Queues <paramref name="count"/> Morning shifts for a user on the given desk, one per day from Dec 1.</summary>
    public void Morning(int userId, int count, int instanceDesk = 10, int firstDay = 1, int typeId = MorningType)
    {
        for (var i = 0; i < count; i++) Shift(userId, typeId, new DateOnly(2026, 12, firstDay + i), instanceDesk);
    }

    // ----- the G5 data of plan 7.4 (Chores, one desk, one molecule, one job type; every chore 480 min) -----

    public const int ChoreDesk = 10;
    public const int PersonA = 501;
    public const int PersonB = 502;
    public const int PersonC = 503;
    public const int PersonD = 504;
    public const int PersonE = 505;   // not a chore-doer, holds one chore
    public const int PersonF = 506;   // G5b: a waiver holder, a doer
    public const int PersonQ = 507;   // a doer of the second job type (keeps the job-type level from collapsing)

    /// <summary>
    /// A 2 chores (16.0 h), B 1, C 1, D 0, all doers; E not a doer but holding one chore. All December, all before today. With
    /// <paramref name="secondJobType"/> a second job type (id 2) gets one doer with no chores, so the job-type level has two
    /// rows and its single-child skip does not descend past the row the test reads.
    /// </summary>
    public void Golden5(bool secondJobType = false)
    {
        Hierarchy(MoleculeId, MoleculeType.Workforce, "Golden A");
        JobType(JobTypeId, "Alhut");
        Desk(ChoreDesk, "S");
        User(PersonA, ChoreDesk, "A"); User(PersonB, ChoreDesk, "B"); User(PersonC, ChoreDesk, "C"); User(PersonD, ChoreDesk, "D");
        User(PersonE, ChoreDesk, "E", doesChores: false);
        Chore(PersonA, ChoreDesk, new DateOnly(2026, 12, 3));
        Chore(PersonA, ChoreDesk, new DateOnly(2026, 12, 10));
        Chore(PersonB, ChoreDesk, new DateOnly(2026, 12, 5));
        Chore(PersonC, ChoreDesk, new DateOnly(2026, 12, 8));
        Chore(PersonE, ChoreDesk, new DateOnly(2026, 12, 12));
        if (secondJobType)
        {
            JobType(2, "Second", sortOrder: 1);
            User(PersonQ, ChoreDesk, "Q", jobTypeId: 2);
        }
        Save();
    }

    /// <summary>
    /// The multi-level Chores world: area 1, molecules 1 and 2, job types 1 "Alhut" (sort 0) and 2 "Lead" (sort 1), desks 10 and 11
    /// (molecule 1) and 20 (molecule 2), seven doers, every chore 480 min and dated before today except P7's second one.
    /// <code>
    /// P1 desk 10 jt 1: 2 chores   P2 desk 10 jt 1: 1   P3 desk 11 jt 1: 0   P4 desk 11 jt 2: 1
    /// P5 desk 20 jt 1: 3          P6 desk 20 jt 2: 0   P7 desk 20 jt 2: 2 (one done, one planned Dec 20)
    /// </code>
    /// Job type 1 = 4 people, 2880 min, 6 chores; job type 2 = 3 people, 1440 min (960 done + 480 planned), 3 chores.
    /// Molecule 1 holds P1-P4, molecule 2 holds P5-P7.
    /// </summary>
    public void Multi()
    {
        Hierarchy(1, MoleculeType.Workforce, "Alpha M");
        Hierarchy(2, MoleculeType.Workforce, "Beta M");
        JobType(1, "Alhut", sortOrder: 0);
        JobType(2, "Lead", sortOrder: 1);
        Desk(10, "D10", moleculeId: 1);
        Desk(11, "D11", moleculeId: 1);
        Desk(20, "D20", moleculeId: 2);
        User(1, 10, "P1", jobTypeId: 1); User(2, 10, "P2", jobTypeId: 1);
        User(3, 11, "P3", jobTypeId: 1); User(4, 11, "P4", jobTypeId: 2);
        User(5, 20, "P5", jobTypeId: 1); User(6, 20, "P6", jobTypeId: 2); User(7, 20, "P7", jobTypeId: 2);
        Chore(1, 10, new DateOnly(2026, 12, 3)); Chore(1, 10, new DateOnly(2026, 12, 4));
        Chore(2, 10, new DateOnly(2026, 12, 5));
        Chore(4, 11, new DateOnly(2026, 12, 6));
        Chore(5, 20, new DateOnly(2026, 12, 7), moleculeId: 2); Chore(5, 20, new DateOnly(2026, 12, 8), moleculeId: 2);
        Chore(5, 20, new DateOnly(2026, 12, 9), moleculeId: 2);
        Chore(7, 20, new DateOnly(2026, 12, 10), moleculeId: 2); Chore(7, 20, new DateOnly(2026, 12, 20), moleculeId: 2);
        Save();
    }

    /// <summary>G5c: only A held one chore in November.</summary>
    public void Golden5Then()
    {
        Chore(PersonA, ChoreDesk, new DateOnly(2026, 11, 10));
        Save();
    }

    public static FairnessQuery ChoresQuery(ChoresPath? path = null, FairnessBasis basis = FairnessBasis.BySize,
        FairnessCompare? compare = null, int? preferredMoleculeId = null, int? viewerJobTypeId = null, int? areaId = AreaId,
        FairnessPeriod? period = null)
        => new(FairnessTab.Chores, period ?? December, null, null, areaId, path, preferredMoleculeId, viewerJobTypeId, basis,
            FairnessRowsMode.People, null, compare);

    public static FairnessQuery ShiftsQuery(FairnessPeriod? period = null, FairnessRowsMode rows = FairnessRowsMode.People,
        FairnessBasis basis = FairnessBasis.BySize, int? deskId = null, int? jobTypeId = JobTypeId, int? moleculeId = MoleculeId,
        FairnessCompare? compare = null)
        => new(FairnessTab.Shifts, period ?? December, moleculeId, jobTypeId, AreaId, null, Basis: basis, Rows: rows, DeskId: deskId, Compare: compare);

    public static FairnessCompare November
        => new(FairnessCompareKind.Previous, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);

    public static FairnessAccess Access(IEnumerable<int>? molecules = null, IEnumerable<int>? desks = null, bool allPeople = false)
        => new((molecules ?? Array.Empty<int>()).ToHashSet(), (desks ?? Array.Empty<int>()).ToHashSet(), allPeople);
}
