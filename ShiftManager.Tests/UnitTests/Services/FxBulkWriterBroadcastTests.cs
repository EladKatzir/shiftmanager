using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 round 2: the writers that change many rows at once (the vacation-to-HOME materialiser, the HOME rotation generation,
/// the program generation, the purge) announce ONE coalesced event per affected calendar group after the bulk commit - never
/// one per row - and never to <c>Clients.All</c> (the dead <c>ShiftsUpdated</c> event it replaces had no listener).
/// </summary>
public sealed class FxBulkWriterBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts10Shifts15Shifts16 = { "shifts-1-0", "shifts-1-5", "shifts-1-6" };
    private static readonly string[] GroupsShifts15 = { "shifts-1-5" };
    private static readonly string[] GroupsShifts10Shifts15Shifts16Chores1Overview1 = { "shifts-1-0", "shifts-1-5", "shifts-1-6", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts10Shifts15Chores1Overview1 = { "shifts-1-0", "shifts-1-5", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts10Chores1Overview1 = { "shifts-1-0", "chores-1", "overview-1" };

    private static readonly DateOnly Future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    // ---- HOME materialiser (vacation / after -> HOME rows) -----------------------------------------------------

    private HomeMaterialiserService Materialiser()
        => new(_kit.Db, NullLogger<HomeMaterialiserService>.Instance, new HomeTypeService(_kit.Db, NullLogger<HomeTypeService>.Instance), _kit.Shifts);

    private async Task<int> AddApprovedAfterAsync()
    {
        var request = new TimeOffRequest
        {
            CompanyId = W.DeskA, UserId = W.UserA, StartDate = Future, EndDate = Future, Type = TimeOffType.After, Status = RequestStatus.Approved
        };
        _kit.Db.TimeOffRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return request.Id;
    }

    [Fact]
    public async Task Materialiser_AnnouncesThePersonsRow_OncePerGroup_AfterItsOwnCommit()
    {
        var id = await AddApprovedAfterAsync();

        await Materialiser().SyncMaterialisedHomeRowsAsync(id);

        _kit.Hub.Assignment.Should().NotBeEmpty("the HOME rows (two instances) changed the person's row");
        _kit.Hub.Assignment.Select(a => a.Group).Should().OnlyHaveUniqueItems("one coalesced event per group, not one per HOME row");
        _kit.Hub.Assignment.Select(a => a.Group).Should().Contain("shifts-1-0");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction && a.Event.UserId == W.UserA);
    }

    [Fact]
    public async Task Materialiser_InsideACallersTransaction_DoesNotAnnounce_TheCallerDoes()
    {
        var id = await AddApprovedAfterAsync();

        await using (var outer = await _kit.Db.Database.BeginTransactionAsync())
        {
            await Materialiser().SyncMaterialisedHomeRowsAsync(id);
            _kit.Hub.Attempts.Should().Be(0, "the caller's transaction is still open");
            await outer.CommitAsync();
        }
    }

    [Fact]
    public async Task Materialiser_ARequestThatChangesNothing_AnnouncesNothing()
    {
        var request = new TimeOffRequest
        {
            CompanyId = W.DeskA, UserId = W.UserA, StartDate = Future, EndDate = Future, Type = TimeOffType.After, Status = RequestStatus.Pending
        };
        _kit.Db.TimeOffRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        await Materialiser().SyncMaterialisedHomeRowsAsync(request.Id);   // pending: no HOME rows desired, none exist

        _kit.Hub.Attempts.Should().Be(0);
    }

    // ---- program generation (Owner > Programs, master programs) --------------------------------------------------------

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer.Object;
    }

    private ShiftProgramService Programs()
        => new(_kit.Db, NullLogger<ShiftProgramService>.Instance, Mock.Of<ITenantResolver>(), Localizer(), _kit.Shifts);

    private async Task<int> ProgramAsync(int shiftTypeId, string name, params DayOfWeek[] days)
    {
        var created = await Programs().CreateProgramAsync(W.DeskA, shiftTypeId, name, days.ToList(), 1, null, W.Admin);
        created.Success.Should().BeTrue();
        _kit.Hub.Total.Should().Be(0, "creating a program writes no instances");
        return created.Value!.Id;
    }

    private static readonly DayOfWeek[] EveryDay = Enum.GetValues<DayOfWeek>();

    [Fact]
    public async Task ProgramGeneration_OfATypedShift_IsOneEvent_NotOnePerGeneratedInstance()
    {
        var type = await _kit.AddShiftTypeAsync(1, 5);
        var program = await ProgramAsync(type, "Daily", EveryDay);

        var result = await Programs().ApplyProgramToDateRangeAsync(program, Future, Future.AddDays(13));

        result.Value.Should().Be(14, "fourteen instances were created");
        _kit.Hub.Assignment.Select(a => a.Group).Should().Equal("shifts-1-5");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task ProgramGeneration_OfASharedShift_IsOneEventPerCalendarGroup()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);
        var type = await _kit.AddShiftTypeAsync(1, null, "MORNING");
        var program = await ProgramAsync(type, "Daily", EveryDay);

        await Programs().ApplyProgramToDateRangeAsync(program, Future, Future.AddDays(6));

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts10Shifts15Shifts16);
    }

    [Fact]
    public async Task ProgramGeneration_ThatCreatesNothing_AnnouncesNothing()
    {
        var type = await _kit.AddShiftTypeAsync(1, 5);
        var program = await ProgramAsync(type, "Daily", EveryDay);
        await Programs().ApplyProgramToDateRangeAsync(program, Future, Future.AddDays(2));
        _kit.Hub.Assignment.Clear();

        var again = await Programs().ApplyProgramToDateRangeAsync(program, Future, Future.AddDays(2));

        again.Value.Should().Be(0, "every day already has its instance");
        _kit.Hub.Total.Should().Be(0);
    }

    [Fact]
    public async Task MasterProgramGeneration_OfTwoProgramsOfOneShiftType_IsOneEventForTheWholeRun()
    {
        var type = await _kit.AddShiftTypeAsync(1, 5);
        var first = await ProgramAsync(type, "Early week", DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday);
        var second = await ProgramAsync(type, "Late week", DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday);
        var master = new MasterProgramService(_kit.Db, NullLogger<MasterProgramService>.Instance, Mock.Of<ITenantResolver>(), Programs(),
            Mock.Of<ICompanyLocalizationService>(), Localizer(), _kit.Shifts);
        var created = await master.CreateMasterProgramAsync(W.DeskA, "All week", null, new List<int> { first, second }, W.Admin);
        created.Success.Should().BeTrue();

        var result = await master.GenerateFromMasterProgramAsync(created.Value!.Id, Future, Future.AddDays(13));

        result.Success.Should().BeTrue();
        result.Value!.Values.Sum(v => v.Count).Should().BeGreaterThan(0);
        _kit.Hub.Assignment.Select(a => a.Group).Should().Equal(GroupsShifts15, "two programs of one shift type are ONE refresh of its calendar");
    }

    // ---- company-wide bulk writes: import, purge ------------------------------------------------------------------------

    [Fact]
    public async Task CompanyCalendars_AreTheShiftsCalendarsOfTheMolecule_ItsChoresCalendar_AndTheDesksOverview_OnceEach()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);

        await _kit.Shifts.NotifyCompanyCalendarsAsync(W.DeskA, ShiftChange.Updated);

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts10Shifts15Shifts16Chores1Overview1);
        _kit.Hub.Total.Should().Be(5);
    }

    [Fact]
    public async Task CompanyCalendars_OfADeskWithoutAMolecule_AreNothing()
    {
        await _kit.Shifts.NotifyCompanyCalendarsAsync(9999, ShiftChange.Updated);

        _kit.Hub.Total.Should().Be(0);
    }

    private ImportService Importer()
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
        var cache = new Mock<ICompanyCacheService>();
        cache.Setup(c => c.GetCompanyAsync(W.DeskA)).ReturnsAsync(new Company { Id = W.DeskA, Name = "DeskA" });
        return new ImportService(_kit.Db, tenant.Object, Mock.Of<IAuditLogService>(), NullLogger<ImportService>.Instance,
            Mock.Of<IHttpContextAccessor>(), cache.Object, _kit.Shifts);
    }

    private static string Zip(string directory, string manifest, params string[] lines)
    {
        var path = Path.Combine(directory, $"import_{Guid.NewGuid():N}.zip");
        using (var stream = new FileStream(path, FileMode.Create))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open()))
                writer.Write(manifest);
            using (var writer = new StreamWriter(archive.CreateEntry("data.ndjson").Open()))
                writer.Write(string.Join("\n", lines));
        }
        return path;
    }

    [Fact]
    public async Task Import_OfManyRecords_IsOneEventPerCalendarGroup_AfterTheCommit()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.AddShiftTypeAsync(1, null, "MORNING");
        var directory = Directory.CreateTempSubdirectory("fx2-import-").FullName;
        try
        {
            var manifest = JsonSerializer.Serialize(new { CompanyId = W.DeskA, CompanyName = "DeskA", ExportedAt = DateTime.UtcNow.ToString("o"), Version = "1.0" });
            var lines = Enumerable.Range(1, 5).Select(i => JsonSerializer.Serialize(new
            {
                type = "ShiftInstance",
                data = new { id = i, workDate = Future.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), shiftTypeKey = "MORNING", jobTypeKey = (string?)null, name = "M", staffingRequired = 1 }
            })).ToArray();

            var result = await Importer().ImportArchiveAsync(new ImportRequest { ZipPath = Zip(directory, manifest, lines) });

            result.Error.Should().BeNull();
            result.Success.Should().BeTrue();
            result.Stats["ShiftInstance"].Inserted.Should().Be(5);
            _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts10Shifts15Chores1Overview1,
                "five imported instances are ONE refresh per group of the desk's calendars");
            _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Import_ThatInsertsNothing_AnnouncesNothing()
    {
        await _kit.AddShiftTypeAsync(1, null, "MORNING");
        var directory = Directory.CreateTempSubdirectory("fx2-import-").FullName;
        try
        {
            var manifest = JsonSerializer.Serialize(new { CompanyId = W.DeskA, CompanyName = "DeskA", ExportedAt = DateTime.UtcNow.ToString("o"), Version = "1.0" });

            var result = await Importer().ImportArchiveAsync(new ImportRequest { ZipPath = Zip(directory, manifest) });

            result.Success.Should().BeTrue();
            _kit.Hub.Total.Should().Be(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class PurgeWorld : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("fx2-purge-").FullName;
        public RecordingCalendarHub Hub { get; } = new();
        public AppDbContext Db { get; }
        public PurgeService Service { get; }
        public string DbPath => Path.Combine(Directory, "app.db");

        public PurgeWorld()
        {
            var connection = new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false, ForeignKeys = false }.ToString();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            Db.Database.EnsureCreated();
            Db.Companies.Add(new Company { Id = W.DeskA, Name = "TestCo", DisplayName = "Test Co", MoleculeId = 1 });
            Db.ShiftTypes.Add(new ShiftType { Id = 1, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = null, Key = "MORNING", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0) });
            Db.ShiftInstances.Add(new ShiftInstance { CompanyId = W.DeskA, ShiftTypeId = 1, WorkDate = new DateOnly(2024, 6, 1), Name = "Old", StaffingRequired = 1 });
            Db.SaveChanges();

            var tenant = new Mock<ITenantResolver>();
            tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
            var archive = new Mock<IArchiveService>();
            archive.Setup(a => a.ValidateFreshArchiveAsync(It.IsAny<DateOnly>(), It.IsAny<ArchiveDataTypes>())).ReturnsAsync(true);
            var cache = new Mock<ICompanyCacheService>();
            cache.Setup(c => c.GetCompanyAsync(W.DeskA)).ReturnsAsync(new Company { Id = W.DeskA, Name = "TestCo" });
            var accessor = new Mock<IHttpContextAccessor>();
            accessor.Setup(a => a.HttpContext).Returns(new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "100") }, "fx2"))
            });
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Data Source=" + DbPath }).Build();
            Service = new PurgeService(Db, tenant.Object, archive.Object, Mock.Of<IAuditLogService>(), NullLogger<PurgeService>.Instance,
                configuration, accessor.Object, cache.Object, new ShiftBroadcaster(Hub, new ChoresPageHarness.FixedSwitch(true), Db, NullLogger<ShiftBroadcaster>.Instance));
        }

        public void Dispose()
        {
            Db.Dispose();
            SqliteConnection.ClearAllPools();
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }

    private static async Task<PurgeResult> PurgeAsync(PurgeWorld world, ArchiveDataTypes types)
    {
        // The pre-purge backup lands in <current directory>\Backups: the one file this creates is removed again afterwards.
        var backups = Path.Combine(System.IO.Directory.GetCurrentDirectory(), "Backups");
        var existedBefore = System.IO.Directory.Exists(backups);
        PurgeResult? result = null;
        try
        {
            result = await world.Service.PurgeDataAsync(new PurgeRequest
            {
                CutoffDate = new DateOnly(2025, 1, 1), Types = types, ArchiveConfirmed = true, TypedConfirmation = "DELETE TESTCO BEFORE 2025-01-01"
            });
            return result;
        }
        finally
        {
            if (!string.IsNullOrEmpty(result?.BackupPath) && File.Exists(result.BackupPath))
                File.Delete(result.BackupPath);
            if (!existedBefore && System.IO.Directory.Exists(backups) && !System.IO.Directory.EnumerateFileSystemEntries(backups).Any())
                System.IO.Directory.Delete(backups);
        }
    }

    [Fact]
    public async Task Purge_ThatDeletedRows_IsOneEventPerCalendarGroup_AfterTheCommit()
    {
        using var world = new PurgeWorld();

        var result = await PurgeAsync(world, ArchiveDataTypes.Shifts);

        result.Error.Should().BeNull();
        result.Success.Should().BeTrue();
        result.DeletedCounts["ShiftInstances"].Should().Be(1);
        world.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts10Chores1Overview1);
    }

    [Fact]
    public async Task Purge_ThatDeletedNothing_AnnouncesNothing()
    {
        using var world = new PurgeWorld();

        var result = await PurgeAsync(world, ArchiveDataTypes.Chores);

        result.Success.Should().BeTrue();
        world.Hub.Total.Should().Be(0);
    }
}
