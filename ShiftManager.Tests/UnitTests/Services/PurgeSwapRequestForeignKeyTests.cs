using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-3 (open-items C28, owner-approved 2026-12-14): a purge must not fail with a database foreign-key error because
/// an old swap request points at a shift assignment that the purge deletes.
///
/// SwapRequest has two references into ShiftAssignment: FromAssignmentId (ON DELETE CASCADE, required) and
/// ToAssignmentId (optional, NO cascade: the database refuses the delete). The purge only picked the swap requests whose
/// FROM assignment sits on an old shift, so a swap whose TO assignment sits on a purged shift (while its FROM
/// assignment is on a kept shift) made the whole purge roll back with an FK error: "Purge failed and was rolled back".
/// The same for the OFFLINE-shift clean-up of the TimeOff step and for the own assignments the C19-1 rule deletes
/// from a kept, shared instance. A swap request that points at a purged assignment can never be carried out, so it is
/// deleted in the purge's own transaction and reported with the swap requests.
///
/// Everything runs against a real SQLite FILE database under %TEMP%\fx3 with foreign keys ON (an InMemory database
/// does not enforce the constraint and would hide this whole bug class), and an <see cref="AppDbContext"/> that has
/// the tenant resolver, so the company query filters are registered exactly as in production. The purge goes through
/// the public <c>PurgeDataAsync</c> (backup, transaction and all).
/// </summary>
public sealed class PurgeSwapRequestForeignKeyTests : IDisposable
{
    private const int DeskX = 1;
    private const int DeskY = 2;
    private const int CurrentUserId = 100;
    private static readonly string[] OnlySwapRequests = { "SwapRequests" };
    private static readonly DateOnly Cutoff = new(2026, 6, 1);
    private static readonly DateOnly OldDay = new(2026, 1, 10);
    private static readonly DateOnly NewDay = new(2026, 7, 1);

    private readonly string _dir;
    private readonly string _dbPath;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly StubTenant _tenant = new() { Tenant = DeskX };
    private readonly Mock<IArchiveService> _archive = new();
    private readonly Mock<IAuditLogService> _audit = new();
    private readonly Mock<ICompanyCacheService> _companyCache = new();
    private readonly Mock<IHttpContextAccessor> _accessor = new();
    private readonly IConfiguration _configuration;
    private readonly List<string> _backups = new();

    public PurgeSwapRequestForeignKeyTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "fx3", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "app.db");

        // Not pooled, so disposing really closes the file and the temp folder can be deleted. Foreign keys ON, as in the app.
        var connectionString = new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false, ForeignKeys = true }.ToString();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
        using (var schema = new AppDbContext(_options))
        {
            schema.Database.EnsureCreated();
        }

        _archive.Setup(a => a.ValidateFreshArchiveAsync(It.IsAny<DateOnly>(), It.IsAny<ArchiveDataTypes>())).ReturnsAsync(true);
        _companyCache.Setup(c => c.GetCompanyAsync(DeskX)).ReturnsAsync(new Company { Id = DeskX, Name = "DeskX", DisplayName = "Desk X", MoleculeId = 1 });
        _companyCache.Setup(c => c.GetCompanyAsync(DeskY)).ReturnsAsync(new Company { Id = DeskY, Name = "DeskY", DisplayName = "Desk Y", MoleculeId = 1 });

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, CurrentUserId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "TestAuth"))
        };
        _accessor.Setup(a => a.HttpContext).Returns(httpContext);

        _configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Data Source=" + _dbPath })
            .Build();
    }

    public void Dispose()
    {
        foreach (var backup in _backups.Where(File.Exists))
        {
            File.Delete(backup);
        }
        // Deliberately not best-effort: a failure here means a connection was left open.
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Keeps the exception the purge logged when it rolled back, so a failing assertion shows the database error itself.</summary>
    private sealed class CapturingLogger : ILogger<PurgeService>
    {
        public List<string> Failures { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception != null) Failures.Add(exception.GetBaseException().Message);
        }
    }

    private readonly CapturingLogger _logger = new();

    /// <summary>The purge's error plus the root database error it logged, for the assertion message.</summary>
    private string Why(PurgeResult result) => result.Error + " | " + string.Join(" | ", _logger.Failures);

    private sealed class StubTenant : ITenantResolver
    {
        public int Tenant;
        public int GetCurrentTenantId() => Tenant;
        public void SetCurrentTenantId(int companyId) => Tenant = companyId;
        public bool HasTenant() => true;
        public int? GetDirectorSelectedMoleculeId() => null;
    }

    // ---------------------------------------------------------------------------------------------
    // The world. Desks X (1) and Y (2) share one molecule. Dates before Cutoff are "old".
    //
    //  desk X instances                         assignments
    //    Old1, Old2, Old3   old  (MORNING)       aOld1 (x1), aOld2 (x2), aOld3 (x1)
    //    New1, New2         new  (MORNING)       aNew1 (x1), aNew2 (x2)
    //    OfflineOld         old  (OFFLINE)       aOff  (x1)
    //    SharedOld          old  (MORNING)       aShX (x2, desk X) + aShY (y1, desk Y): the C19-1 kept instance
    //  desk Y instance
    //    YNew               new  (MORNING)       aYNew1 (y1), aYNew2 (y2)
    // ---------------------------------------------------------------------------------------------

    private sealed class World
    {
        public int UserX1, UserX2, UserY1, UserY2;
        public int Old1, Old2, Old3, New1, New2, OfflineOld, SharedOld, YNew;
        public int AOld1, AOld2, AOld3, ANew1, ANew2, AOff, AShX, AShY, AYNew1, AYNew2;
    }

    private AppDbContext Raw() => new(_options);   // no tenant resolver: no query filters, sees every desk

    private World Seed()
    {
        using var db = Raw();
        var project = new Project { Name = "P", DisplayName = "P" };
        db.Projects.Add(project);
        db.SaveChanges();
        var area = new Area { ProjectId = project.Id, Name = "A", DisplayName = "A" };
        db.Areas.Add(area);
        db.SaveChanges();
        var molecule = new Molecule { AreaId = area.Id, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce };
        db.Molecules.Add(molecule);
        db.SaveChanges();
        db.Companies.AddRange(
            new Company { Id = DeskX, Name = "DeskX", DisplayName = "Desk X", MoleculeId = molecule.Id },
            new Company { Id = DeskY, Name = "DeskY", DisplayName = "Desk Y", MoleculeId = molecule.Id });
        db.SaveChanges();

        var ux1 = new AppUser { CompanyId = DeskX, Email = "x1@example.test", DisplayName = "X1" };
        var ux2 = new AppUser { CompanyId = DeskX, Email = "x2@example.test", DisplayName = "X2" };
        var uy1 = new AppUser { CompanyId = DeskY, Email = "y1@example.test", DisplayName = "Y1" };
        var uy2 = new AppUser { CompanyId = DeskY, Email = "y2@example.test", DisplayName = "Y2" };
        db.Users.AddRange(ux1, ux2, uy1, uy2);
        var morning = new ShiftType { Scope = ShiftScope.Molecule, Key = "MORNING", MoleculeId = molecule.Id };
        var offline = new ShiftType { Scope = ShiftScope.Molecule, Key = ShiftType.KEY_OFFLINE, MoleculeId = molecule.Id };
        db.ShiftTypes.AddRange(morning, offline);
        db.SaveChanges();

        ShiftInstance Inst(int desk, ShiftType type, DateOnly day, string name) =>
            new() { CompanyId = desk, ShiftTypeId = type.Id, WorkDate = day, Name = name, StaffingRequired = 2 };
        var old1 = Inst(DeskX, morning, OldDay, "old 1");
        var old2 = Inst(DeskX, morning, OldDay.AddDays(1), "old 2");
        var old3 = Inst(DeskX, morning, OldDay.AddDays(2), "old 3");
        var new1 = Inst(DeskX, morning, NewDay, "new 1");
        var new2 = Inst(DeskX, morning, NewDay.AddDays(1), "new 2");
        var offlineOld = Inst(DeskX, offline, OldDay, "offline old");
        var sharedOld = Inst(DeskX, morning, OldDay.AddDays(3), "shared old");
        var yNew = Inst(DeskY, morning, NewDay, "y new");
        db.ShiftInstances.AddRange(old1, old2, old3, new1, new2, offlineOld, sharedOld, yNew);
        db.SaveChanges();

        ShiftAssignment Asg(int desk, ShiftInstance instance, AppUser user) =>
            new() { CompanyId = desk, ShiftInstanceId = instance.Id, UserId = user.Id };
        var aOld1 = Asg(DeskX, old1, ux1);
        var aOld2 = Asg(DeskX, old2, ux2);
        var aOld3 = Asg(DeskX, old3, ux1);
        var aNew1 = Asg(DeskX, new1, ux1);
        var aNew2 = Asg(DeskX, new2, ux2);
        var aOff = Asg(DeskX, offlineOld, ux1);
        var aShX = Asg(DeskX, sharedOld, ux2);
        var aShY = Asg(DeskY, sharedOld, uy1);
        var aYNew1 = Asg(DeskY, yNew, uy1);
        var aYNew2 = Asg(DeskY, yNew, uy2);
        db.ShiftAssignments.AddRange(aOld1, aOld2, aOld3, aNew1, aNew2, aOff, aShX, aShY, aYNew1, aYNew2);
        db.SaveChanges();

        return new World
        {
            UserX1 = ux1.Id, UserX2 = ux2.Id, UserY1 = uy1.Id, UserY2 = uy2.Id,
            Old1 = old1.Id, Old2 = old2.Id, Old3 = old3.Id, New1 = new1.Id, New2 = new2.Id, OfflineOld = offlineOld.Id, SharedOld = sharedOld.Id, YNew = yNew.Id,
            AOld1 = aOld1.Id, AOld2 = aOld2.Id, AOld3 = aOld3.Id, ANew1 = aNew1.Id, ANew2 = aNew2.Id, AOff = aOff.Id,
            AShX = aShX.Id, AShY = aShY.Id, AYNew1 = aYNew1.Id, AYNew2 = aYNew2.Id
        };
    }

    private int AddSwap(int desk, int fromAssignment, int? toAssignment, int fromUser, int toUser, RequestStatus status = RequestStatus.Pending)
    {
        using var db = Raw();
        var swap = new SwapRequest { CompanyId = desk, FromAssignmentId = fromAssignment, ToAssignmentId = toAssignment, FromUserId = fromUser, ToUserId = toUser, Status = status };
        db.SwapRequests.Add(swap);
        db.SaveChanges();
        return swap.Id;
    }

    private async Task<PurgeResult> PurgeAsync(int desk, ArchiveDataTypes types)
    {
        _tenant.Tenant = desk;
        var name = desk == DeskX ? "DeskX" : "DeskY";
        var request = new PurgeRequest
        {
            CutoffDate = Cutoff,
            Types = types,
            ArchiveConfirmed = true,
            TypedConfirmation = $"DELETE {name.ToUpperInvariant()} BEFORE {Cutoff:yyyy-MM-dd}"
        };

        for (var attempt = 0; ; attempt++)
        {
            // A fresh context per purge, as a request has. The backup is <current directory>\Backups\pre_purge_<second>.db
            // and refuses to overwrite: it is deleted again below, and a collision with another test class running in the
            // same second (the purge then aborts before deleting anything) is retried once.
            using var db = new AppDbContext(_options, _tenant);
            var service = new PurgeService(db, _tenant, _archive.Object, _audit.Object, _logger,
                _configuration, _accessor.Object, _companyCache.Object);
            var result = await service.PurgeDataAsync(request);

            if (!result.Success && attempt == 0 && result.Error?.Contains("pre-purge backup", StringComparison.Ordinal) == true)
            {
                await Task.Delay(1100);
                continue;
            }

            if (!string.IsNullOrEmpty(result.BackupPath) && File.Exists(result.BackupPath))
            {
                _backups.Add(result.BackupPath);
                File.Delete(result.BackupPath);
            }
            return result;
        }
    }

    private HashSet<int> InstanceIds() { using var db = Raw(); return db.ShiftInstances.AsNoTracking().Select(i => i.Id).ToHashSet(); }

    private HashSet<int> AssignmentIds() { using var db = Raw(); return db.ShiftAssignments.AsNoTracking().Select(a => a.Id).ToHashSet(); }

    private HashSet<int> SwapIds() { using var db = Raw(); return db.SwapRequests.AsNoTracking().Select(s => s.Id).ToHashSet(); }

    // ---------------------------------------------------------------------------------------------
    // C28 reproductions: the purge fails with an FK error (RED on 47aed69)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsAndSwaps_SwapFromAKeptShiftToAPurgedShift_PurgeSucceeds_AndTheSwapGoes()
    {
        var w = Seed();
        var swap = AddSwap(DeskX, w.ANew1, w.AOld3, w.UserX1, w.UserX1);   // FROM on a new shift, TO on an old one

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts | ArchiveDataTypes.SwapRequests);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().NotContain(swap, "a swap request that points at a purged assignment can never be carried out");
        AssignmentIds().Should().NotContain(w.AOld3);
        AssignmentIds().Should().Contain(w.ANew1, "the kept shift keeps its assignment");
        InstanceIds().Should().Contain(w.New1);
        result.DeletedCounts["SwapRequests"].Should().Be(1, "the dependent swap request is reported with the swap requests");
    }

    [Fact]
    public async Task ShiftsOnly_SwapFromAKeptShiftToAPurgedShift_PurgeSucceeds_AndTheSwapGoes()
    {
        var w = Seed();
        var swap = AddSwap(DeskX, w.ANew1, w.AOld3, w.UserX1, w.UserX1);

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().NotContain(swap);
        AssignmentIds().Should().NotContain(w.AOld3);
        AssignmentIds().Should().Contain(w.ANew1);
        result.DeletedCounts["SwapRequests"].Should().Be(1, "a swap request deleted with its assignment is reported, even when the swap type was not selected");
    }

    [Fact]
    public async Task ShiftsOnly_SwapToTheDeskXAssignmentOnAKeptSharedInstance_PurgeSucceeds_AndDeskYRowsStay()
    {
        var w = Seed();
        // aShX (desk X) sits on the shared old instance that the C19-1 rule keeps (desk Y's aShY is on it): the purge
        // deletes aShX explicitly. A swap from a new shift to aShX has to go with it.
        var swap = AddSwap(DeskX, w.ANew2, w.AShX, w.UserX2, w.UserX2);

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().NotContain(swap);
        AssignmentIds().Should().NotContain(w.AShX);
        AssignmentIds().Should().Contain(new[] { w.AShY, w.ANew2 });
        InstanceIds().Should().Contain(w.SharedOld, "the instance still carries desk Y's assignment");
        result.KeptCounts["ShiftInstances"].Should().Be(1);
    }

    [Fact]
    public async Task TimeOffPurge_SwapToAnOldOfflineShift_PurgeSucceeds_AndTheSwapGoes()
    {
        var w = Seed();
        var swap = AddSwap(DeskX, w.ANew1, w.AOff, w.UserX1, w.UserX1);   // TO on an old OFFLINE assignment

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.TimeOff);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().NotContain(swap);
        AssignmentIds().Should().NotContain(w.AOff);
        AssignmentIds().Should().Contain(w.ANew1);
        result.DeletedCounts["SwapRequests"].Should().Be(1);
    }

    [Fact]
    public async Task AllTypes_SwapsOfEveryShape_PurgeSucceeds_AndCountsEachSwapOnce()
    {
        var w = Seed();
        var fromOldToOld = AddSwap(DeskX, w.AOld1, w.AOld2, w.UserX1, w.UserX2);        // picked by the swap step
        var fromOldToNew = AddSwap(DeskX, w.AOld3, w.ANew2, w.UserX1, w.UserX2);        // picked by the swap step
        var fromNewToOld = AddSwap(DeskX, w.ANew1, w.AOld2, w.UserX1, w.UserX2);        // only reachable through TO
        var fromNewToOffline = AddSwap(DeskX, w.ANew2, w.AOff, w.UserX2, w.UserX1);     // only reachable through TO
        var fromNewToNew = AddSwap(DeskX, w.ANew1, w.ANew2, w.UserX1, w.UserX2);        // untouched

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.All);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().BeEquivalentTo(new[] { fromNewToNew });
        result.DeletedCounts["SwapRequests"].Should().Be(4, "two swaps picked by the swap step plus two dependent ones, none counted twice");
    }

    // ---------------------------------------------------------------------------------------------
    // Pins: pass before and after the fix
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsAndSwaps_SwapBetweenTwoPurgedShifts_IsDeletedOnce()
    {
        var w = Seed();
        var swap = AddSwap(DeskX, w.AOld1, w.AOld2, w.UserX1, w.UserX2);

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts | ArchiveDataTypes.SwapRequests);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().NotContain(swap);
        result.DeletedCounts["SwapRequests"].Should().Be(1);
    }

    [Fact]
    public async Task SwapsOnly_SwapToAKeptShift_IsDeleted_AndNothingElseGoes()
    {
        var w = Seed();
        var swap = AddSwap(DeskX, w.AOld1, w.ANew1, w.UserX1, w.UserX1);   // picked by its FROM side, the TO side is a new shift
        var before = AssignmentIds();

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.SwapRequests);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().NotContain(swap);
        AssignmentIds().Should().BeEquivalentTo(before, "a swap-only purge never deletes an assignment");
        result.DeletedCounts.Keys.Should().BeEquivalentTo(OnlySwapRequests);
        result.DeletedCounts["SwapRequests"].Should().Be(1);
    }

    [Fact]
    public async Task Purge_WithOnlyNewSwaps_LeavesEverySwapAndAddsNoSwapCount()
    {
        var w = Seed();
        var deskX = AddSwap(DeskX, w.ANew1, w.ANew2, w.UserX1, w.UserX2);
        var deskY = AddSwap(DeskY, w.AYNew1, w.AYNew2, w.UserY1, w.UserY2);

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().BeEquivalentTo(new[] { deskX, deskY });
        result.DeletedCounts.Should().NotContainKey("SwapRequests", "no swap request was deleted, so none is reported");
    }

    [Fact]
    public async Task PurgeOfDeskX_NeverDeletesDeskYsSwapRequest()
    {
        var w = Seed();
        // Desk Y's swap sits on Y's assignment on the kept shared instance and on a new shift of Y.
        var deskY = AddSwap(DeskY, w.AShY, w.AYNew1, w.UserY1, w.UserY1);
        var deskX = AddSwap(DeskX, w.ANew1, w.AOld3, w.UserX1, w.UserX1);

        var result = await PurgeAsync(DeskX, ArchiveDataTypes.All);

        result.Success.Should().BeTrue(Why(result));
        SwapIds().Should().NotContain(deskX, "desk X's own swap request points at a purged assignment");
        SwapIds().Should().BeEquivalentTo(new[] { deskY }, "desk Y's swap request is never touched");
        AssignmentIds().Should().Contain(new[] { w.AShY, w.AYNew1 });
    }
}
