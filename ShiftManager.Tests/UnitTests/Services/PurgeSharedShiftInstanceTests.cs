using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// C19-1 (open-items C19 item 1, owner-approved 2026-12-12): purging one desk (company) must not delete another desk's
/// shift assignments.
///
/// Shifts are molecule-scoped, so one <see cref="ShiftInstance"/> stamped on desk X can carry <see cref="ShiftAssignment"/>
/// rows whose CompanyId is desk Y. Desk X's archive does not carry those rows (the archive reads assignments through the
/// tenant query filter, so only CompanyId = X, on X's own instances), yet the purge hard-deleted X's instances and the
/// database cascade (ShiftAssignment.ShiftInstanceId is ON DELETE CASCADE) destroyed Y's rows with them: data that was
/// never archived. The purge's delete set must be the archive's set.
///
/// Everything runs against a real SQLite FILE database under %TEMP%\c19-1 with foreign keys ON (the cascade is the bug,
/// so the cascade has to be real) and an <see cref="AppDbContext"/> that has the tenant resolver, so the company query
/// filters are registered exactly as in production. The purge goes through the public <c>PurgeDataAsync</c> (backup,
/// transaction and all), and the archive authority is the real <see cref="ArchiveService"/>.
///
/// C19-1 reproductions (RED on f44e733): the shared-instance, foreign-only-instance, counts, archive-authority, swap,
/// Y-side and OFFLINE tests. Pins (pass before and after): the control that the cascade is real, the desk with only
/// its own rows, desk Y purging, the backup content and the rollback.
/// </summary>
public sealed class PurgeSharedShiftInstanceTests : IDisposable
{
    private const int DeskX = 1;
    private const int DeskY = 2;
    private const int CurrentUserId = 100;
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

    public PurgeSharedShiftInstanceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "c19-1", Guid.NewGuid().ToString("N"));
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

    private sealed class CapturingLogger : ILogger<PurgeService>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class StubTenant : ITenantResolver
    {
        public int Tenant;
        public int GetCurrentTenantId() => Tenant;
        public void SetCurrentTenantId(int companyId) => Tenant = companyId;
        public bool HasTenant() => true;
        public int? GetDirectorSelectedMoleculeId() => null;
    }

    // ---------------------------------------------------------------------------------------------
    // The world. Desks X (1) and Y (2) are in one molecule. Dates before Cutoff are "old".
    //
    //  desk X instances (CompanyId = X)
    //    Shared       old  a_x1 (X) + a_y1 (Y)     carries another desk's row
    //    OwnOnly      old  a_x2 (X)                only X's row
    //    Empty        old  (nothing)
    //    ForeignOnly  old  a_y5 (Y)                only another desk's row
    //    AfterCutoff  new  a_x4 (X) + a_y4 (Y)     not purged at all
    //    OfflineShared old OFFLINE  a_ox1 (X) + a_oy1 (Y)
    //    OfflineOwn    old OFFLINE  a_ox2 (X)
    //  desk Y instances (CompanyId = Y)
    //    YOwn         old  a_yj1 (Y)
    //    YShared      old  a_yj2 (Y) + a_xj2 (X)   X's row on Y's instance
    //
    // withForeignRows: false builds the same world without any row of another desk on an instance of its own,
    // the situation that has always worked.
    // ---------------------------------------------------------------------------------------------

    private sealed class World
    {
        public int Molecule, ShiftTypeId, OfflineTypeId;
        public int UserX1, UserX2, UserY1, UserY2;
        public int Shared, OwnOnly, Empty, ForeignOnly, AfterCutoff, OfflineShared, OfflineOwn, YOwn, YShared;
        public int Ax1, Ay1, Ax2, Ay5, Ax4, Ay4, Aox1, Aoy1, Aox2, Ayj1, Ayj2, Axj2;
    }

    private AppDbContext Raw() => new(_options);   // no tenant resolver: no query filters, sees every desk

    private World Seed(bool withForeignRows = true)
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
        var shared = Inst(DeskX, morning, OldDay, "shared");
        var ownOnly = Inst(DeskX, morning, OldDay.AddDays(1), "own only");
        var empty = Inst(DeskX, morning, OldDay.AddDays(2), "empty");
        var foreignOnly = Inst(DeskX, morning, OldDay.AddDays(3), "foreign only");
        var afterCutoff = Inst(DeskX, morning, NewDay, "after cutoff");
        var offlineShared = Inst(DeskX, offline, OldDay, "offline shared");
        var offlineOwn = Inst(DeskX, offline, OldDay.AddDays(1), "offline own");
        var yOwn = Inst(DeskY, morning, OldDay, "y own");
        var yShared = Inst(DeskY, morning, OldDay.AddDays(1), "y shared");
        db.ShiftInstances.AddRange(shared, ownOnly, empty, foreignOnly, afterCutoff, offlineShared, offlineOwn, yOwn, yShared);
        db.SaveChanges();

        ShiftAssignment Asg(int desk, ShiftInstance instance, AppUser user) =>
            new() { CompanyId = desk, ShiftInstanceId = instance.Id, UserId = user.Id };
        var ax1 = Asg(DeskX, shared, ux1);
        var ax2 = Asg(DeskX, ownOnly, ux2);
        var ax4 = Asg(DeskX, afterCutoff, ux1);
        var aox1 = Asg(DeskX, offlineShared, ux1);
        var aox2 = Asg(DeskX, offlineOwn, ux2);
        var ayj1 = Asg(DeskY, yOwn, uy1);
        var ayj2 = Asg(DeskY, yShared, uy1);
        var ay1 = Asg(DeskY, shared, uy1);
        var ay5 = Asg(DeskY, foreignOnly, uy2);
        var ay4 = Asg(DeskY, afterCutoff, uy1);
        var aoy1 = Asg(DeskY, offlineShared, uy1);
        var axj2 = Asg(DeskX, yShared, ux2);
        db.ShiftAssignments.AddRange(ax1, ax2, ax4, aox1, aox2, ayj1, ayj2);
        if (withForeignRows)
        {
            db.ShiftAssignments.AddRange(ay1, ay5, ay4, aoy1, axj2);
        }
        db.SaveChanges();

        return new World
        {
            Molecule = molecule.Id, ShiftTypeId = morning.Id, OfflineTypeId = offline.Id,
            UserX1 = ux1.Id, UserX2 = ux2.Id, UserY1 = uy1.Id, UserY2 = uy2.Id,
            Shared = shared.Id, OwnOnly = ownOnly.Id, Empty = empty.Id, ForeignOnly = foreignOnly.Id, AfterCutoff = afterCutoff.Id,
            OfflineShared = offlineShared.Id, OfflineOwn = offlineOwn.Id, YOwn = yOwn.Id, YShared = yShared.Id,
            Ax1 = ax1.Id, Ay1 = ay1.Id, Ax2 = ax2.Id, Ay5 = ay5.Id, Ax4 = ax4.Id, Ay4 = ay4.Id,
            Aox1 = aox1.Id, Aoy1 = aoy1.Id, Aox2 = aox2.Id, Ayj1 = ayj1.Id, Ayj2 = ayj2.Id, Axj2 = axj2.Id
        };
    }

    // ---------------------------------------------------------------------------------------------
    // Running a purge and reading the result back
    // ---------------------------------------------------------------------------------------------

    private sealed record PurgeRun(PurgeResult Result, int BackupInstances, int BackupAssignments);

    private async Task<PurgeRun> PurgeAsync(int desk, ArchiveDataTypes types, ILogger<PurgeService>? logger = null)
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
            // and refuses to overwrite: each backup is deleted again below, and a collision with another test class
            // running in the same second (the purge then aborts before deleting anything) is retried once.
            using var db = new AppDbContext(_options, _tenant);
            var service = new PurgeService(db, _tenant, _archive.Object, _audit.Object, logger ?? NullLogger<PurgeService>.Instance,
                _configuration, _accessor.Object, _companyCache.Object);
            var result = await service.PurgeDataAsync(request);

            if (!result.Success && attempt == 0 && result.Error?.Contains("pre-purge backup", StringComparison.Ordinal) == true)
            {
                await Task.Delay(1100);
                continue;
            }

            var instances = -1;
            var assignments = -1;
            if (!string.IsNullOrEmpty(result.BackupPath) && File.Exists(result.BackupPath))
            {
                _backups.Add(result.BackupPath);
                instances = ScalarInt(result.BackupPath, "SELECT COUNT(*) FROM ShiftInstances");
                assignments = ScalarInt(result.BackupPath, "SELECT COUNT(*) FROM ShiftAssignments");
                File.Delete(result.BackupPath);
            }
            return new PurgeRun(result, instances, assignments);
        }
    }

    private static int ScalarInt(string path, string sql)
    {
        // PT-29: the pre-purge copy is a zip holding the database; read the database out of it.
        string? scratch = null;
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            scratch = Path.Combine(Path.GetTempPath(), "pts9", Guid.NewGuid().ToString("N") + ".db");
            Directory.CreateDirectory(Path.GetDirectoryName(scratch)!);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
                System.IO.Compression.ZipFileExtensions.ExtractToFile(zip.Entries.Single(), scratch);
            path = scratch;
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString();
            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        finally
        {
            if (scratch != null) File.Delete(scratch);
        }
    }

    private void Exec(string sql)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false, ForeignKeys = true }.ToString();
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private HashSet<int> InstanceIds() { using var db = Raw(); return db.ShiftInstances.AsNoTracking().Select(i => i.Id).ToHashSet(); }

    private HashSet<int> AssignmentIds() { using var db = Raw(); return db.ShiftAssignments.AsNoTracking().Select(a => a.Id).ToHashSet(); }

    private HashSet<int> SwapIds() { using var db = Raw(); return db.SwapRequests.AsNoTracking().Select(s => s.Id).ToHashSet(); }

    private static HashSet<int> Ids(params int[] ids) => ids.ToHashSet();

    /// <summary>The ids of the ShiftInstance and ShiftAssignment records in the re-importable zip the real ArchiveService writes for <paramref name="desk"/>.</summary>
    private async Task<(HashSet<int> Instances, HashSet<int> Assignments)> ArchiveOfAsync(int desk, ArchiveDataTypes types)
    {
        _tenant.Tenant = desk;
        var env = new Mock<IWebHostEnvironment>();
        env.Setup(e => e.ContentRootPath).Returns(_dir);
        using var db = new AppDbContext(_options, _tenant);
        var archive = new ArchiveService(db, _tenant, new Mock<IAuditLogService>().Object, env.Object, new Mock<ILogger<ArchiveService>>().Object,
            new Mock<IHttpContextAccessor>().Object, new ConfigurationBuilder().AddInMemoryCollection().Build(), _companyCache.Object);
        var created = await archive.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = types });
        created.Success.Should().BeTrue("the archive must be created; error was: {0}", created.Error);

        using var zip = ZipFile.OpenRead(created.NdjsonZipPath);
        using var reader = new StreamReader(zip.GetEntry("data.ndjson")!.Open());
        var instances = new HashSet<int>();
        var assignments = new HashSet<int>();
        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
        {
            if (line.Length == 0) continue;
            var record = JsonNode.Parse(line)!.AsObject();
            var id = record["data"]!["id"]!.GetValue<int>();
            switch (record["type"]!.GetValue<string>())
            {
                case "ShiftInstance": instances.Add(id); break;
                case "ShiftAssignment": assignments.Add(id); break;
            }
        }
        return (instances, assignments);
    }

    // ---------------------------------------------------------------------------------------------
    // Control: why the purge has to spare the rows. The database cascade does not look at the desk.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Control_DeletingTheInstanceRow_CascadesToEveryDesksAssignmentsOnIt()
    {
        var w = Seed();

        Exec($"DELETE FROM ShiftInstances WHERE Id = {w.Shared}");   // foreign keys are ON for this connection

        AssignmentIds().Should().NotContain(new[] { w.Ax1, w.Ay1 },
            "ShiftAssignment.ShiftInstanceId is ON DELETE CASCADE, so deleting the instance row removes desk Y's row as well");
    }

    // ---------------------------------------------------------------------------------------------
    // C19-1 reproductions
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task PurgeOfDeskX_KeepsDeskYsAssignment_AndTheInstanceItIsOn()
    {
        var w = Seed();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        AssignmentIds().Should().Contain(w.Ay1, "the desk Y row on desk X's shared instance was never in desk X's archive");
        InstanceIds().Should().Contain(w.Shared, "the instance still carries another desk's assignment");
        AssignmentIds().Should().NotContain(w.Ax1, "desk X's own, archived row on the shared instance is deleted");
    }

    [Fact]
    public async Task PurgeOfDeskX_KeepsAnInstanceThatCarriesOnlyAnotherDesksAssignment()
    {
        var w = Seed();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        InstanceIds().Should().Contain(w.ForeignOnly);
        AssignmentIds().Should().Contain(w.Ay5);
    }

    [Fact]
    public async Task PurgeOfDeskX_RemovesInstancesLeftWithNoAssignmentsAsBefore()
    {
        var w = Seed();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        InstanceIds().Should().NotContain(new[] { w.OwnOnly, w.Empty }, "an instance with only desk X's rows, or none, goes as it always did");
        AssignmentIds().Should().NotContain(w.Ax2);
    }

    [Fact]
    public async Task PurgeOfDeskX_ReportsWhatIsReallyDeleted()
    {
        Seed();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        run.Result.DeletedCounts["ShiftInstances"].Should().Be(2, "OwnOnly and Empty are removed; Shared and ForeignOnly are kept");
        run.Result.DeletedCounts["ShiftAssignments"].Should().Be(2, "desk X's a_x1 and a_x2 are the only assignments deleted");
    }

    [Fact]
    public async Task PurgeOfDeskX_DeletesExactlyTheAssignmentsItsArchiveCarries()
    {
        var w = Seed();
        var archive = await ArchiveOfAsync(DeskX, ArchiveDataTypes.Shifts);
        archive.Assignments.Should().BeEquivalentTo(Ids(w.Ax1, w.Ax2), "the archive reads assignments through the tenant filter: desk X's, on desk X's instances");
        var instancesBefore = InstanceIds();
        var assignmentsBefore = AssignmentIds();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        assignmentsBefore.Except(AssignmentIds()).Should().BeEquivalentTo(archive.Assignments, "the archive is the authority for the delete set");
        instancesBefore.Except(InstanceIds()).Should().BeSubsetOf(archive.Instances, "no instance outside the archive is deleted");
    }

    [Fact]
    public async Task PurgeOfDeskX_LeavesDeskYsSwapRequestOnKeptAssignmentsAlone()
    {
        var w = Seed();
        int swapY;
        using (var db = Raw())
        {
            // Desk Y's own swap request between two of Y's assignments, both on desk X's instances that are kept
            // (ShiftAssignment is the principal of SwapRequest.FromAssignmentId, ON DELETE CASCADE).
            var sy = new SwapRequest { CompanyId = DeskY, FromAssignmentId = w.Ay1, ToAssignmentId = w.Ay5, FromUserId = w.UserY1, ToUserId = w.UserY2, Status = RequestStatus.Pending };
            db.SwapRequests.Add(sy);
            db.SaveChanges();
            swapY = sy.Id;
        }

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        SwapIds().Should().Contain(swapY, "desk Y's swap request hangs on rows that are kept; the cascade must not take it");
    }

    [Fact]
    public async Task PurgeOfDeskY_KeepsDeskXsAssignmentOnDeskYsInstance()
    {
        var w = Seed();

        var run = await PurgeAsync(DeskY, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        AssignmentIds().Should().Contain(w.Axj2, "the desk X row on desk Y's instance is not in desk Y's archive");
        InstanceIds().Should().Contain(w.YShared);
        AssignmentIds().Should().NotContain(w.Ayj2, "desk Y's own row on it is purged");
        InstanceIds().Should().NotContain(w.YOwn);
        AssignmentIds().Should().NotContain(w.Ayj1);
    }

    [Fact]
    public async Task PurgeOfDeskX_TimeOff_KeepsAnOfflineInstanceThatCarriesAnotherDesksAssignment()
    {
        var w = Seed();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.TimeOff);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        AssignmentIds().Should().Contain(w.Aoy1, "desk Y's row on desk X's OFFLINE instance is not desk X's to delete");
        InstanceIds().Should().Contain(w.OfflineShared);
        AssignmentIds().Should().NotContain(w.Aox1, "desk X's OFFLINE rows are auto-cleaned with the TimeOff purge, as before");
        InstanceIds().Should().NotContain(w.OfflineOwn);
        AssignmentIds().Should().NotContain(w.Aox2);
        run.Result.DeletedCounts["OfflineShifts"].Should().Be(1);
        run.Result.KeptCounts.Should().BeEquivalentTo(new Dictionary<string, int> { ["OfflineShifts"] = 1 });
    }

    [Fact]
    public async Task PurgeOfDeskX_ThenOfDeskY_ThenXAgainAfterTheForeignRowIsGone_RemovesTheEmptiedInstance()
    {
        var w = Seed();

        (await PurgeAsync(DeskX, ArchiveDataTypes.Shifts)).Result.Success.Should().BeTrue();
        InstanceIds().Should().Contain(w.Shared);

        // Desk Y's purge only sees desk Y's instances: the shared instance is desk X's, and a_y1 on it is not in desk Y's archive.
        (await PurgeAsync(DeskY, ArchiveDataTypes.Shifts)).Result.Success.Should().BeTrue();
        InstanceIds().Should().Contain(w.Shared);
        AssignmentIds().Should().Contain(w.Ay1);

        // The row goes by the normal route (the calendar); the next purge of desk X then finds an empty instance and removes it as before.
        Exec($"DELETE FROM ShiftAssignments WHERE Id = {w.Ay1}");
        var again = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        again.Result.Success.Should().BeTrue(again.Result.Error);
        InstanceIds().Should().NotContain(w.Shared);
        InstanceIds().Should().Contain(w.ForeignOnly, "a_y5 is still there");
    }

    [Fact]
    public async Task PurgeOfDeskX_ReportsTheKeptInstancesApartFromTheDeletedCounts()
    {
        Seed();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        run.Result.KeptCounts.Should().BeEquivalentTo(new Dictionary<string, int> { ["ShiftInstances"] = 2 }, "Shared and ForeignOnly");
        run.Result.DeletedCounts.Keys.Should().BeEquivalentTo(new[] { "ShiftInstances", "ShiftAssignments" },
            "a kept count inside DeletedCounts would be listed and summed as 'deleted' by the Data Lifecycle page");
        run.Result.DeletedCounts.Values.Sum().Should().Be(4);
    }

    [Fact]
    public async Task PurgeOfDeskX_LogsHowManyInstancesWereKept()
    {
        Seed();
        var logger = new CapturingLogger();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts, logger);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        logger.Messages.Should().Contain(m => m.StartsWith("Kept 2 of 4 ShiftInstances", StringComparison.Ordinal) && m.Contains("not in this desk's archive", StringComparison.Ordinal));
        logger.Messages.Should().Contain(m => m.StartsWith("Marked 2 ShiftInstances and 2 ShiftAssignments of this desk for deletion (kept 2 ShiftInstances)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PurgeOfDeskX_WithASwapRequestOnAKeptInstance_DeletesItWithDeskXsAssignment_AndLeavesDeskYsRowsAlone()
    {
        var w = Seed();
        int swapX;
        using (var db = Raw())
        {
            // Desk X's own swap request on its own assignment a_x1, which sits on the kept shared instance.
            // (A swap request whose assignment goes with a removed instance is a separate matter: see the report.)
            var sx = new SwapRequest { CompanyId = DeskX, FromAssignmentId = w.Ax1, FromUserId = w.UserX1, ToUserId = w.UserX2, Status = RequestStatus.Declined };
            db.SwapRequests.Add(sx);
            db.SaveChanges();
            swapX = sx.Id;
        }

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.All);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        SwapIds().Should().NotContain(swapX, "desk X's swap request is archived and purged, as before");
        AssignmentIds().Should().NotContain(w.Ax1);
        AssignmentIds().Should().Contain(w.Ay1);
        InstanceIds().Should().Contain(w.Shared);
        run.Result.DeletedCounts["SwapRequests"].Should().Be(1);
    }

    // ---------------------------------------------------------------------------------------------
    // Pins: pass before and after the fix
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task PurgeOfDeskWhoseInstancesCarryOnlyItsOwnAssignments_DeletesTheSameRowsAndReportsTheSameCounts()
    {
        var w = Seed(withForeignRows: false);
        var instancesBefore = InstanceIds();
        var assignmentsBefore = AssignmentIds();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.All);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        InstanceIds().Should().BeEquivalentTo(instancesBefore.Except(Ids(w.Shared, w.OwnOnly, w.Empty, w.ForeignOnly, w.OfflineShared, w.OfflineOwn)),
            "every old instance of desk X goes: the non-OFFLINE ones with the Shifts step, the OFFLINE ones with the TimeOff step, as always");
        InstanceIds().Should().Contain(new[] { w.AfterCutoff, w.YOwn, w.YShared });
        AssignmentIds().Should().BeEquivalentTo(assignmentsBefore.Except(Ids(w.Ax1, w.Ax2)).Except(Ids(w.Aox1, w.Aox2)),
            "desk X's old assignments go; nothing of desk Y");
        run.Result.DeletedCounts["ShiftInstances"].Should().Be(4);
        run.Result.DeletedCounts["ShiftAssignments"].Should().Be(2);
        run.Result.DeletedCounts["OfflineShifts"].Should().Be(2);
        run.Result.KeptCounts.Should().BeEmpty("nothing was spared, so nothing is reported as kept");
        run.Result.DeletedCounts.Keys.Should().BeEquivalentTo(new[] { "SwapRequests", "TimeOffRequests", "OfflineShifts", "ShiftInstances", "ShiftAssignments", "Chores", "OnDuty" },
            "the deleted-count keys are the ones the Data Lifecycle page has always listed");
    }

    [Fact]
    public async Task PurgeOfDeskX_Shifts_NeverTouchesOfflineInstances_OrInstancesAfterTheCutoff()
    {
        var w = Seed();

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        InstanceIds().Should().Contain(new[] { w.OfflineShared, w.OfflineOwn, w.AfterCutoff });
        AssignmentIds().Should().Contain(new[] { w.Aox1, w.Aoy1, w.Aox2, w.Ax4, w.Ay4 });
    }

    [Fact]
    public async Task PurgeOfDeskY_LeavesDeskXsSharedInstanceAndEveryOtherDeskXRowAlone()
    {
        var w = Seed();

        var run = await PurgeAsync(DeskY, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        InstanceIds().Should().Contain(new[] { w.Shared, w.OwnOnly, w.Empty, w.ForeignOnly, w.AfterCutoff });
        AssignmentIds().Should().Contain(new[] { w.Ax1, w.Ay1, w.Ax2, w.Ay5, w.Ax4, w.Ay4 });
    }

    [Fact]
    public async Task Purge_TakesTheBackupBeforeDeletingAnything()
    {
        Seed();
        var instancesBefore = InstanceIds().Count;
        var assignmentsBefore = AssignmentIds().Count;

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeTrue(run.Result.Error);
        run.BackupInstances.Should().Be(instancesBefore, "the pre-purge backup (VACUUM INTO) is taken before the transaction deletes");
        run.BackupAssignments.Should().Be(assignmentsBefore);
    }

    [Fact]
    public async Task Purge_WhenADeleteFailsInsideTheTransaction_RollsEverythingBack()
    {
        var w = Seed();
        var instancesBefore = InstanceIds();
        var assignmentsBefore = AssignmentIds();
        // The last instance the purge removes cannot be deleted: whatever ran before it in the same SaveChanges must be undone.
        Exec($"CREATE TRIGGER c19_1_fail BEFORE DELETE ON ShiftInstances WHEN OLD.Id = {w.Empty} BEGIN SELECT RAISE(ABORT, 'c19-1 injected failure'); END;");

        var run = await PurgeAsync(DeskX, ArchiveDataTypes.Shifts);

        run.Result.Success.Should().BeFalse();
        run.Result.Error.Should().Contain("rolled back");
        InstanceIds().Should().BeEquivalentTo(instancesBefore);
        AssignmentIds().Should().BeEquivalentTo(assignmentsBefore);
    }
}
