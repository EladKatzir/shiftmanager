using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-16 (N1): one organisation over a REAL SQLite database with foreign keys ON (the cascade ShiftInstance → ShiftAssignment is
/// the bug, so it has to be real), shared by the service, the two delete pages and the molecule move tests.
///
/// <para>Project 1 / Area 1 = { M1 = { HqM1 (2, HQ), DeskB (3), DeskC (4), DeskA (10) },  M2 = { DeskD (20) },
///                              M3 = { DeskE (30), HqM3 (31, HQ) },  M4 = { DeskG (40) } }.</para>
///
/// <para>The leaving desk is <see cref="DeskA"/>. HqM1 has a LOWER id than DeskB on purpose: the fallback desk has to be the lowest
/// non-headquarters desk (R78, as <c>ShiftAssignScope</c> stamps), not the lowest id.</para>
///
/// <para>Instances stamped with DeskA (A) and who has an assignment on them:
/// Shared = A + B · ThreeDesk = A + B + C · ForeignOnly = B only · OwnOnly = A only · Empty = nobody · AreaWide (a type of
/// Scope Area) = D only. Instances of other desks: OnB (stamped B) = B + A's own row. HqOnly (stamped E, molecule M3) = D only: the
/// only other desk of M3 is its headquarters. Lonely (stamped G, alone in M4) = D only.</para>
///
/// <para>Two contexts share one open connection: <see cref="Raw"/> has no query filters and sees every desk (seeding and
/// assertions); <see cref="Filtered"/> carries the tenant filters of the given desk, as a request has.</para>
/// </summary>
public sealed class DeskReleaseWorld : IDisposable
{
    public const int Project = 1, Area = 1;
    public const int M1 = 1, M2 = 2, M3 = 3, M4 = 4;
    public const int HqM1 = 2, DeskB = 3, DeskC = 4, DeskA = 10, DeskD = 20, DeskE = 30, HqM3 = 31, DeskG = 40;

    private readonly SqliteConnection _conn;
    private readonly DbContextOptions<AppDbContext> _options;

    public int UserA, UserB1, UserB2, UserC, UserD;
    public int TypeM1, TypeArea, TypeM3, TypeM4;
    public int Shared, ThreeDesk, ForeignOnly, OwnOnly, Empty, OnB, AreaWide, HqOnly, Lonely;
    public int AShared, BShared, AThree, BThree, CThree, BForeign, AOwn, BOnB, AOnB, DArea, DHq, DLonely;

    private DeskReleaseWorld()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        _conn.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options;
        using var schema = new AppDbContext(_options);
        SchemaTemplate.EnsureCreated(schema);
    }

    public static DeskReleaseWorld Create()
    {
        var world = new DeskReleaseWorld();
        world.Seed();
        return world;
    }

    public void Dispose() => _conn.Dispose();

    /// <summary>No query filters: sees every desk. The caller disposes it.</summary>
    public AppDbContext Raw() => new(_options);

    /// <summary>The query filters of <paramref name="tenantDesk"/> are live, as in a request of that desk's admin. The caller disposes it.</summary>
    public AppDbContext Filtered(int tenantDesk) => new(_options, new StubTenant(tenantDesk));

    /// <summary>Like <see cref="Filtered"/>, with an EF interceptor on the same connection (to interleave a second writer). The caller disposes it.</summary>
    public AppDbContext FilteredWith(int tenantDesk, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).AddInterceptors(interceptor).Options;
        return new AppDbContext(options, new StubTenant(tenantDesk));
    }

    private sealed class StubTenant : ITenantResolver
    {
        private int _tenant;
        public StubTenant(int tenant) => _tenant = tenant;
        public int GetCurrentTenantId() => _tenant;
        public void SetCurrentTenantId(int companyId) => _tenant = companyId;
        public bool HasTenant() => true;
        public int? GetDirectorSelectedMoleculeId() => null;
    }

    private void Seed()
    {
        using var db = Raw();
        db.Projects.Add(new Project { Id = Project, Name = "P", DisplayName = "P" });
        db.SaveChanges();
        db.Areas.Add(new Area { Id = Area, ProjectId = Project, Name = "A", DisplayName = "A" });
        db.SaveChanges();
        db.Molecules.AddRange(
            new Molecule { Id = M1, AreaId = Area, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce },
            new Molecule { Id = M2, AreaId = Area, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce },
            new Molecule { Id = M3, AreaId = Area, Name = "M3", DisplayName = "M3", Type = MoleculeType.Workforce },
            new Molecule { Id = M4, AreaId = Area, Name = "M4", DisplayName = "M4", Type = MoleculeType.Workforce });
        db.SaveChanges();
        db.Companies.AddRange(
            new Company { Id = HqM1, Name = "HqM1", DisplayName = "HqM1", MoleculeId = M1, IsHeadquarters = true },
            new Company { Id = DeskB, Name = "DeskB", DisplayName = "DeskB", MoleculeId = M1 },
            new Company { Id = DeskC, Name = "DeskC", DisplayName = "DeskC", MoleculeId = M1 },
            new Company { Id = DeskA, Name = "DeskA", DisplayName = "DeskA", MoleculeId = M1 },
            new Company { Id = DeskD, Name = "DeskD", DisplayName = "DeskD", MoleculeId = M2 },
            new Company { Id = DeskE, Name = "DeskE", DisplayName = "DeskE", MoleculeId = M3 },
            new Company { Id = HqM3, Name = "HqM3", DisplayName = "HqM3", MoleculeId = M3, IsHeadquarters = true },
            new Company { Id = DeskG, Name = "DeskG", DisplayName = "DeskG", MoleculeId = M4 });
        db.SaveChanges();

        var ua = new AppUser { CompanyId = DeskA, Email = "a@example.test", DisplayName = "A", IsActive = false };
        var ub1 = new AppUser { CompanyId = DeskB, Email = "b1@example.test", DisplayName = "B1" };
        var ub2 = new AppUser { CompanyId = DeskB, Email = "b2@example.test", DisplayName = "B2" };
        var uc = new AppUser { CompanyId = DeskC, Email = "c@example.test", DisplayName = "C" };
        var ud = new AppUser { CompanyId = DeskD, Email = "d@example.test", DisplayName = "D" };
        db.Users.AddRange(ua, ub1, ub2, uc, ud);

        var m1 = new ShiftType { Scope = ShiftScope.Molecule, Key = "MORNING", MoleculeId = M1 };
        var area = new ShiftType { Scope = ShiftScope.Area, Key = "AREAWIDE", AreaId = Area };
        var m3 = new ShiftType { Scope = ShiftScope.Molecule, Key = "M3SHIFT", MoleculeId = M3 };
        var m4 = new ShiftType { Scope = ShiftScope.Molecule, Key = "M4SHIFT", MoleculeId = M4 };
        db.ShiftTypes.AddRange(m1, area, m3, m4);
        db.SaveChanges();

        var day = new DateOnly(2026, 12, 20);
        ShiftInstance Inst(int desk, ShiftType type, int dayOffset, string name) =>
            new() { CompanyId = desk, ShiftTypeId = type.Id, WorkDate = day.AddDays(dayOffset), Name = name, StaffingRequired = 2 };
        var shared = Inst(DeskA, m1, 0, "shared");
        var three = Inst(DeskA, m1, 1, "three desks");
        var foreign = Inst(DeskA, m1, 2, "foreign only");
        var own = Inst(DeskA, m1, 3, "own only");
        var empty = Inst(DeskA, m1, 4, "empty");
        var onB = Inst(DeskB, m1, 0, "on B");
        var areaWide = Inst(DeskA, area, 5, "area wide");
        var hqOnly = Inst(DeskE, m3, 0, "hq only");
        var lonely = Inst(DeskG, m4, 0, "lonely");
        db.ShiftInstances.AddRange(shared, three, foreign, own, empty, onB, areaWide, hqOnly, lonely);
        db.SaveChanges();

        ShiftAssignment Asg(int desk, ShiftInstance instance, AppUser user) =>
            new() { CompanyId = desk, ShiftInstanceId = instance.Id, UserId = user.Id };
        var aShared = Asg(DeskA, shared, ua);
        var bShared = Asg(DeskB, shared, ub1);
        var aThree = Asg(DeskA, three, ua);
        var bThree = Asg(DeskB, three, ub2);
        var cThree = Asg(DeskC, three, uc);
        var bForeign = Asg(DeskB, foreign, ub1);
        var aOwn = Asg(DeskA, own, ua);
        var bOnB = Asg(DeskB, onB, ub2);
        var aOnB = Asg(DeskA, onB, ua);
        var dArea = Asg(DeskD, areaWide, ud);
        var dHq = Asg(DeskD, hqOnly, ud);
        var dLonely = Asg(DeskD, lonely, ud);
        db.ShiftAssignments.AddRange(aShared, bShared, aThree, bThree, cThree, bForeign, aOwn, bOnB, aOnB, dArea, dHq, dLonely);
        db.SaveChanges();

        UserA = ua.Id; UserB1 = ub1.Id; UserB2 = ub2.Id; UserC = uc.Id; UserD = ud.Id;
        TypeM1 = m1.Id; TypeArea = area.Id; TypeM3 = m3.Id; TypeM4 = m4.Id;
        Shared = shared.Id; ThreeDesk = three.Id; ForeignOnly = foreign.Id; OwnOnly = own.Id; Empty = empty.Id;
        OnB = onB.Id; AreaWide = areaWide.Id; HqOnly = hqOnly.Id; Lonely = lonely.Id;
        AShared = aShared.Id; BShared = bShared.Id; AThree = aThree.Id; BThree = bThree.Id; CThree = cThree.Id;
        BForeign = bForeign.Id; AOwn = aOwn.Id; BOnB = bOnB.Id; AOnB = aOnB.Id;
        DArea = dArea.Id; DHq = dHq.Id; DLonely = dLonely.Id;
    }

    // ---- D3: a desk that owns shift types ------------------------------------------------------------------------

    /// <summary>A shift type owned by a desk (<c>ShiftType.CompanyId</c>) and the instances stamped with it.</summary>
    public sealed record DeskOwnType(int TypeId, List<int> SharedInstanceIds, List<int> OtherDeskAssignmentIds, int? OwnOnlyInstanceId);

    /// <summary>
    /// Adds a desk-owned shift type (not part of the default world, so the default totals stay as they are) with
    /// <paramref name="sharedInstances"/> instances that carry an assignment of the owner AND of the other desk, plus one instance
    /// that carries only the owner's own assignment.
    /// </summary>
    public DeskOwnType AddDeskOwnShiftType(int ownerDesk, int ownerUser, int otherDesk, int otherUser, int sharedInstances)
    {
        using var db = Raw();
        var type = new ShiftType { Scope = ShiftScope.Company, Key = "OWN" + ownerDesk, CompanyId = ownerDesk, MoleculeId = M1 };
        db.ShiftTypes.Add(type);
        db.SaveChanges();

        var day = new DateOnly(2027, 1, 10);
        var shared = new List<ShiftInstance>();
        for (var i = 0; i < sharedInstances; i++)
            shared.Add(new ShiftInstance { CompanyId = ownerDesk, ShiftTypeId = type.Id, WorkDate = day.AddDays(i), Name = "own type shared " + i, StaffingRequired = 2 });
        var ownOnly = new ShiftInstance { CompanyId = ownerDesk, ShiftTypeId = type.Id, WorkDate = day.AddDays(40), Name = "own type own only", StaffingRequired = 2 };
        db.ShiftInstances.AddRange(shared);
        db.ShiftInstances.Add(ownOnly);
        db.SaveChanges();

        var others = new List<ShiftAssignment>();
        foreach (var instance in shared)
        {
            db.ShiftAssignments.Add(new ShiftAssignment { CompanyId = ownerDesk, ShiftInstanceId = instance.Id, UserId = ownerUser });
            var other = new ShiftAssignment { CompanyId = otherDesk, ShiftInstanceId = instance.Id, UserId = otherUser };
            db.ShiftAssignments.Add(other);
            others.Add(other);
        }
        db.ShiftAssignments.Add(new ShiftAssignment { CompanyId = ownerDesk, ShiftInstanceId = ownOnly.Id, UserId = ownerUser });
        db.SaveChanges();

        return new DeskOwnType(type.Id, shared.Select(s => s.Id).ToList(), others.Select(o => o.Id).ToList(), ownOnly.Id);
    }

    /// <summary>Everything a refused delete or move must leave exactly as it was.</summary>
    public sealed record Snapshot(HashSet<int> Instances, HashSet<int> Assignments, HashSet<int> Companies, HashSet<int> ShiftTypes, Dictionary<int, int?> DeskMolecules);

    public Snapshot TakeSnapshot()
    {
        using var db = Raw();
        return new Snapshot(
            db.ShiftInstances.AsNoTracking().Select(i => i.Id).ToHashSet(),
            db.ShiftAssignments.AsNoTracking().Select(a => a.Id).ToHashSet(),
            db.Companies.AsNoTracking().Select(c => c.Id).ToHashSet(),
            db.ShiftTypes.AsNoTracking().Select(t => t.Id).ToHashSet(),
            db.Companies.AsNoTracking().ToDictionary(c => c.Id, c => c.MoleculeId));
    }

    // ---- assertions' reads (no filters) ---------------------------------------------------------------------------

    public HashSet<int> InstanceIds() { using var db = Raw(); return db.ShiftInstances.AsNoTracking().Select(i => i.Id).ToHashSet(); }

    public HashSet<int> AssignmentIds() { using var db = Raw(); return db.ShiftAssignments.AsNoTracking().Select(a => a.Id).ToHashSet(); }

    /// <summary>The desk an instance is stamped with; null when the instance is gone.</summary>
    public int? InstanceDesk(int instanceId)
    {
        using var db = Raw();
        return db.ShiftInstances.AsNoTracking().Where(i => i.Id == instanceId).Select(i => (int?)i.CompanyId).FirstOrDefault();
    }

    /// <summary>Every assignment id the desk owns (CompanyId = desk), wherever the instance sits.</summary>
    public HashSet<int> AssignmentsOf(int desk)
    {
        using var db = Raw();
        return db.ShiftAssignments.AsNoTracking().Where(a => a.CompanyId == desk).Select(a => a.Id).ToHashSet();
    }

    public static HashSet<int> Ids(params int[] ids) => ids.ToHashSet();
}
