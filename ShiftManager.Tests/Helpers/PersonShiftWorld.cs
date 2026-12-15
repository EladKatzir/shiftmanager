using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-13a/13b/15 (O4c class): the "stamped desk" world, over the REAL SQLite database of
/// <see cref="ShiftAssignScopeWorld"/> (hierarchy, users and shift types) with the tenant query filters ON.
///
/// <para>The playtest bug: a molecule-wide <see cref="ShiftInstance"/> carries the CompanyId of the desk whose user
/// created it (provenance), while the person's <see cref="ShiftAssignment"/> carries their own desk. A reader that
/// goes through the tenant filter on the instance therefore loses every shift of a person whose desk differs from
/// the instance's stamp (talia, desk 3, on instances stamped HQ 16). Names here map to the playtest:
/// <see cref="Own"/> = talia's desk (3), <see cref="Hq"/> = the HQ desk that stamped her instances (16),
/// <see cref="Foreign"/> = another ordinary desk (4); <see cref="Viewer"/> = talia, <see cref="Other"/> = a person of
/// another desk.</para>
///
/// <para>Every context handed out by <see cref="ForDesk"/> carries the tenant filters of THAT desk, exactly as a page
/// request does; <see cref="Db"/> is the unfiltered seeding/assert context.</para>
/// </summary>
public sealed class PersonShiftWorld : IDisposable
{
    /// <summary>Talia's desk: the viewer's home desk and the tenant of the requests under test.</summary>
    public const int Own = ShiftAssignScopeWorld.DeskA1;
    /// <summary>The HQ desk of the same molecule: the desk that stamped the molecule-wide instances.</summary>
    public const int Hq = ShiftAssignScopeWorld.HqM1;
    /// <summary>Another ordinary desk of the same molecule.</summary>
    public const int Foreign = ShiftAssignScopeWorld.DeskA2;

    /// <summary>Talia: an employee of <see cref="Own"/>.</summary>
    public const int Viewer = ShiftAssignScopeWorld.EmpA1;
    /// <summary>A person of <see cref="Foreign"/>.</summary>
    public const int Other = ShiftAssignScopeWorld.EmpA2;
    /// <summary>Home <see cref="Own"/> with an extra membership of <see cref="Foreign"/> (a multi-desk user).</summary>
    public const int MultiDesk = ShiftAssignScopeWorld.MultiDesk;
    /// <summary>A second ordinary person of <see cref="Own"/> (a swap target / roster member).</summary>
    public const int Colleague = ShiftAssignScopeWorld.M1Admin;
    /// <summary>A trainee of <see cref="Own"/> (shadowing rows).</summary>
    public const int Trainee = 40;

    /// <summary>A normal shift type (Molecule 1, 08:00-16:00).</summary>
    public const int Normal = ShiftAssignScopeWorld.StM1;
    /// <summary>A HOME presence type (Molecule 1).</summary>
    public const int HomeType = 300;
    /// <summary>An OFFLINE presence type (Molecule 1).</summary>
    public const int OfflineType = 301;

    /// <summary>Sunday of the playtest week (2026-12-13); talia's shifts are Tue 15, Wed 16 and Thu 17.</summary>
    public static readonly DateOnly Sunday = new(2026, 12, 13);
    public static DateOnly Day(int offsetFromSunday) => Sunday.AddDays(offsetFromSunday);

    public ShiftAssignScopeWorld World { get; }

    /// <summary>The unfiltered context (seeding and assertions).</summary>
    public AppDbContext Db => World.Db;

    private PersonShiftWorld(ShiftAssignScopeWorld world) => World = world;

    public static PersonShiftWorld Create()
    {
        var world = new PersonShiftWorld(ShiftAssignScopeWorld.Create());
        world.SeedExtras();
        return world;
    }

    public void Dispose() => World.Dispose();

    /// <summary>A NEW context on the world's database carrying the tenant filters of <paramref name="deskId"/>.</summary>
    public AppDbContext ForDesk(int deskId) => new(World.Options, new PinnedDeskTenant(deskId));

    /// <summary>
    /// One instance (type, date) stamped <paramref name="instanceDesk"/> with one slot per entry: the user id (null =
    /// an empty slot) and the desk the slot is stamped with (null = the instance's desk).
    /// </summary>
    public (int InstanceId, int[] SlotIds) Add(int shiftTypeId, DateOnly date, int instanceDesk,
        params (int? UserId, int? SlotDesk)[] slots)
        => World.AddInstance(shiftTypeId, date, instanceDesk, slots);

    /// <summary>Talia's playtest week: Tue/Wed on instances stamped HQ, Thu on one stamped with her own desk, plus noise.</summary>
    /// <remarks>
    /// Mon 14: instance stamped Own, one slot of a Foreign person (must never appear in talia's own-shift readers; for
    /// the desk readers of Own it is NOT an Own row).<br/>
    /// Tue 15: instance stamped HQ: talia (slot Own) + a Foreign person (slot Foreign).<br/>
    /// Wed 16: instance stamped HQ: talia (slot Own).<br/>
    /// Thu 17: instance stamped Own: talia (slot Own).<br/>
    /// Fri 18: a HOME instance stamped HQ: talia (slot Own) - a presence status, never a shift.
    /// </remarks>
    public TaliaWeek SeedTaliaWeek()
    {
        var mon = Add(Normal, Day(1), Own, (Other, Foreign));
        var tue = Add(Normal, Day(2), Hq, (Viewer, Own), (Other, Foreign));
        var wed = Add(Normal, Day(3), Hq, (Viewer, Own));
        var thu = Add(Normal, Day(4), Own, (Viewer, Own));
        var fri = Add(HomeType, Day(5), Hq, (Viewer, Own));
        return new TaliaWeek(mon, tue, wed, thu, fri);
    }

    public sealed record TaliaWeek(
        (int InstanceId, int[] SlotIds) Mon,
        (int InstanceId, int[] SlotIds) Tue,
        (int InstanceId, int[] SlotIds) Wed,
        (int InstanceId, int[] SlotIds) Thu,
        (int InstanceId, int[] SlotIds) Fri);

    private void SeedExtras()
    {
        Db.ShiftTypes.AddRange(
            PresenceType(HomeType, ShiftType.KEY_HOME),
            PresenceType(OfflineType, ShiftType.KEY_OFFLINE));
        Db.Users.Add(new AppUser
        {
            Id = Trainee,
            CompanyId = Own,
            Email = string.Create(CultureInfo.InvariantCulture, $"u{Trainee}@pt.test"),
            DisplayName = string.Create(CultureInfo.InvariantCulture, $"User {Trainee}"),
            IsActive = true,
            DoesShifts = true,
            JobTypeId = ShiftAssignScopeWorld.Alhut,
            Role = UserRole.Trainee,
            Rank = MilitaryRank.Seren
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    private static ShiftType PresenceType(int id, string key) => new()
    {
        Id = id,
        Key = key,
        NameEn = key,
        Scope = ShiftScope.Molecule,
        MoleculeId = ShiftAssignScopeWorld.Molecule1,
        JobTypeId = ShiftAssignScopeWorld.Alhut,
        // a whole-day presence window, so a window-overlap reader would see it (a 00:00-00:00 row overlaps nothing)
        Start = new TimeOnly(0, 0),
        End = new TimeOnly(23, 59)
    };

    /// <summary>A tenant resolver pinned to one desk (the viewed desk of a request).</summary>
    public sealed class PinnedDeskTenant : ITenantResolver
    {
        private int _deskId;

        public PinnedDeskTenant(int deskId) => _deskId = deskId;

        public int GetCurrentTenantId() => _deskId;

        public void SetCurrentTenantId(int companyId) => _deskId = companyId;

        public bool HasTenant() => _deskId > 0;

        public int? GetDirectorSelectedMoleculeId() => null;
    }
}
