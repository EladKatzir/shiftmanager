using System.Globalization;
using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Audit;

/// <summary>
/// PT-26 / B3: the CALLERS of the bulk scope. B2 built the scope (<see cref="AuditBulkScopeTests"/>) and the interceptor that counts inside it; this
/// pins who opens it. A draft commit (Shifts, Chores and On-Call) is ONE summary row and no <c>Auto:</c> row; the generators, the HOME
/// materialiser, the import and the purge are suppress-only (their own hand-written rows stay). Every suppress-only site is proved against a CONTROL:
/// the same operation on a fresh world with NO scope writes <c>Auto:</c> rows, so a pass cannot be the harness capturing nothing.
/// Real SQLite, the real interceptor and the real <see cref="AuditLogService"/> (the summary is a real row), the real services.
/// </summary>
public sealed class AuditBulkScopeCallerTests
{
    private const int Desk = 1;
    private const int Actor = AuditCaptureWorld.Actor;
    private const int Subject = AuditCaptureWorld.Subject;

    private static readonly DateOnly Monday = new(2027, 1, 4);
    private static readonly DateOnly Week = new(2027, 2, 1);

    // ----- the rig: the capture world plus the real audit service and the real scope --------------------------------------------------

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(AuditCaptureWorld world)
        {
            W = world;
            Tenant = new Mock<ITenantResolver>();
            Tenant.Setup(t => t.GetCurrentTenantId()).Returns(() => world.TenantId);
            Audit = new AuditLogService(world.Ctx, Tenant.Object, world.Http, NullLogger<AuditLogService>.Instance);
            Scope = new AuditBulkScope(Audit, NullLogger<AuditBulkScope>.Instance, world.Switch);
        }

        public AuditCaptureWorld W { get; }
        public Mock<ITenantResolver> Tenant { get; }
        public IAuditLogService Audit { get; }
        public AuditBulkScope Scope { get; }
        public AppDbContext Db => W.Ctx;

        public static async Task<Rig> CreateAsync() => new(await AuditCaptureWorld.CreateAsync());

        public async Task<List<AuditLog>> Rows(string action) => (await W.AuditRows()).Where(a => a.Action == action).ToList();

        public async Task<int> Count<T>(Func<AppDbContext, IQueryable<T>> set) where T : class
        {
            await using var plain = W.PlainContext();
            return await set(plain).CountAsync();
        }

        public ValueTask DisposeAsync() => W.DisposeAsync();
    }

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer.Object;
    }

    /// <summary>
    /// The shape of every suppress-only proof: the CONTROL world runs the operation with no scope and must write automatic rows; the SCOPED world
    /// runs the same operation with the real scope and must write none, with the same business outcome.
    /// </summary>
    private static async Task AssertSuppressedAsync(Func<Rig, Task> seed, Func<Rig, IAuditBulkScope?, Task> run, Func<Rig, Task<int>> effect)
    {
        await using var control = await Rig.CreateAsync();
        await seed(control);
        await run(control, null);
        var controlEffect = await effect(control);
        controlEffect.Should().BeGreaterThan(0, "the operation must do real work in the control world");
        (await control.W.AutoRows()).Should().NotBeEmpty("control: without a scope the same operation IS captured, row by row");

        await using var scoped = await Rig.CreateAsync();
        await seed(scoped);
        await run(scoped, scoped.Scope);
        (await effect(scoped)).Should().Be(controlEffect, "the scope changes the audit, never the business data");
        (await scoped.W.AutoRows()).Should().BeEmpty("a suppress-only scope drops the automatic rows of the operation");
    }

    // ----- program generation -----------------------------------------------------------------------------------------------------------

    private static async Task SeedProgramAsync(Rig r)
    {
        await using var db = r.W.PlainContext();
        var program = new ShiftProgram
        {
            Id = 1, CompanyId = Desk, ShiftTypeId = AuditCaptureWorld.ShiftTypeId, Name = "Nights", DefaultStaffingRequired = 2,
            CreatedBy = Actor, UpdatedBy = Actor,
        };
        foreach (var day in Enum.GetValues<DayOfWeek>())
            program.ProgramDays.Add(new ProgramDay { DayOfWeek = day });
        db.ShiftPrograms.Add(program);
        await db.SaveChangesAsync();
    }

    private static ShiftProgramService Programs(Rig r, IAuditBulkScope? scope)
        => new(r.Db, NullLogger<ShiftProgramService>.Instance, r.Tenant.Object, Localizer(), null, scope);

    [Fact]
    public Task ShiftProgramGenerate_IsSuppressOnly() => AssertSuppressedAsync(
        SeedProgramAsync,
        async (r, scope) =>
        {
            var result = await Programs(r, scope).GenerateInstancesAsync(1, Monday, Monday.AddDays(4));
            result.Success.Should().BeTrue();
            result.Value.Should().HaveCount(5);
        },
        r => r.Count(db => db.ShiftInstances));

    [Fact]
    public Task ShiftProgramApplyToDateRange_IsSuppressOnly_TooItDelegatesToGenerate() => AssertSuppressedAsync(
        SeedProgramAsync,
        async (r, scope) =>
        {
            var result = await Programs(r, scope).ApplyProgramToDateRangeAsync(1, Monday, Monday.AddDays(4));
            result.Success.Should().BeTrue();
            result.Value.Should().Be(5);
        },
        r => r.Count(db => db.ShiftInstances));

    [Fact]
    public Task MasterProgramGenerate_IsSuppressOnly() => AssertSuppressedAsync(
        async r =>
        {
            await SeedProgramAsync(r);
            await using var db = r.W.PlainContext();
            db.MasterPrograms.Add(new MasterProgram { Id = 1, CompanyId = Desk, Name = "Master", CreatedBy = Actor, UpdatedBy = Actor });
            db.Set<MasterProgramItem>().Add(new MasterProgramItem { MasterProgramId = 1, ProgramId = 1, SortOrder = 0 });
            await db.SaveChangesAsync();
        },
        async (r, scope) =>
        {
            // The inner program service gets NO scope: only the master's own scope may suppress here.
            var master = new MasterProgramService(r.Db, NullLogger<MasterProgramService>.Instance, r.Tenant.Object, Programs(r, null),
                Mock.Of<ICompanyLocalizationService>(), Localizer(), null, scope);
            var start = DateOnly.FromDateTime(DateTime.Today).AddDays(14);
            var result = await master.GenerateFromMasterProgramAsync(1, start, start.AddDays(2));
            result.Success.Should().BeTrue();
            result.Value!.Values.Sum(list => list.Count).Should().Be(3);
        },
        r => r.Count(db => db.ShiftInstances));

    // ----- HOME: the rotation generator and the vacation materialiser ------------------------------------------------------------------------

    private static void AddHomeType(AppDbContext db)
        => db.HomeTypes.Add(new HomeType
        {
            Id = 1, CompanyId = Desk, MoleculeId = 1, Name = "Rotation A", CreatedBy = Actor,
            PatternJson = "[\"" + Monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\",\"" + Monday.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\"]",
        });

    private static void AddHomeShiftTypes(AppDbContext db)
    {
        foreach (var (key, start, end) in new[] { (ShiftType.KEY_HOME, new TimeOnly(0, 0), new TimeOnly(23, 59)), (ShiftType.KEY_HOME_PM, new TimeOnly(16, 0), new TimeOnly(23, 59)), (ShiftType.KEY_HOME_AM, new TimeOnly(0, 0), new TimeOnly(13, 0)) })
            db.ShiftTypes.Add(new ShiftType { Key = key, MoleculeId = 1, Scope = ShiftScope.Molecule, Start = start, End = end, RowColor = "#F8E7B1", NameEn = key, NameHe = key });
    }

    [Fact]
    public Task HomeTypeGenerate_IsSuppressOnly_AndTheScopeLivesInsideTheMethod() => AssertSuppressedAsync(
        async r =>
        {
            // The three HOME shift types already exist: nothing the generator does BEFORE its scope is a leak here.
            await using var db = r.W.PlainContext();
            AddHomeType(db);
            AddHomeShiftTypes(db);
            await db.SaveChangesAsync();
        },
        async (r, scope) =>
        {
            // Called with NO page and NO caller scope: the scope must be opened by the method itself.
            var service = new HomeTypeService(r.Db, NullLogger<HomeTypeService>.Instance, null, scope);
            var result = await service.GenerateHomeShiftsAsync(1, Monday, Monday.AddDays(6), new List<int> { Subject }, Actor);
            result.Created.Should().Be(2);
        },
        r => r.Count(db => db.ShiftAssignments.Where(a => a.Id != AuditCaptureWorld.AssignmentId)));

    [Fact]
    public Task HomeTypeSync_IsSuppressOnly_AndTheScopeLivesInsideTheSyncMethod() => AssertSuppressedAsync(
        async r =>
        {
            // The combined merge (hometype + B3): the one sync path behind SyncUserHome / SyncHomeTypeUsers / Delete / Assign / Unassign.
            await using var db = r.W.PlainContext();
            AddHomeType(db);
            AddHomeShiftTypes(db);
            var person = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == Subject);
            person.HomeTypeId = 1;
            await db.SaveChangesAsync();
            // A generated HOME row the rule no longer produces (Monday + 3 is not in the pattern): the sync REMOVES it, a tracked delete that the
            // generator's own scope never covers: only the sync's scope can keep that row's automatic row out. Without it this test passes vacuously.
            var homeTypeId = (await db.ShiftTypes.IgnoreQueryFilters().FirstAsync(s => s.Key == ShiftType.KEY_HOME)).Id;
            var stale = new ShiftInstance { CompanyId = Desk, ShiftTypeId = homeTypeId, WorkDate = Monday.AddDays(3), Name = "HOME", StaffingRequired = 1 };
            db.ShiftInstances.Add(stale);
            await db.SaveChangesAsync();
            db.ShiftAssignments.Add(new ShiftAssignment { CompanyId = Desk, ShiftInstanceId = stale.Id, UserId = Subject, GeneratedByHomeTypeId = 1 });
            await db.SaveChangesAsync();
        },
        async (r, scope) =>
        {
            // Called with NO page and NO caller scope: the sync must open the scope itself.
            var service = new HomeTypeService(r.Db, NullLogger<HomeTypeService>.Instance, null, scope);
            var result = await service.SyncUserHomeAsync(Subject, Actor, Monday);
            result.Created.Should().BeGreaterThan(0);
        },
        r => r.Count(db => db.ShiftAssignments.Where(a => a.Id != AuditCaptureWorld.AssignmentId)));

    private static Task SeedApprovedAfterAsync(Rig r) => SeedRequestAsync(r, RequestStatus.Approved);

    private static async Task SeedRequestAsync(Rig r, RequestStatus status)
    {
        await using var db = r.W.PlainContext();
        db.TimeOffRequests.Add(new TimeOffRequest
        {
            Id = 1, CompanyId = Desk, UserId = Subject, StartDate = Monday, EndDate = Monday, Type = TimeOffType.After, Status = status,
        });
        await db.SaveChangesAsync();
    }

    private static HomeMaterialiserService Materialiser(Rig r, IAuditBulkScope? scope)
        => new(r.Db, NullLogger<HomeMaterialiserService>.Instance, new HomeTypeService(r.Db, NullLogger<HomeTypeService>.Instance), null, scope);

    [Fact]
    public Task HomeMaterialiserSync_IsSuppressOnly() => AssertSuppressedAsync(
        SeedApprovedAfterAsync,
        (r, scope) => Materialiser(r, scope).SyncMaterialisedHomeRowsAsync(1),
        r => r.Count(db => db.ShiftAssignments.Where(a => a.SourceTimeOffRequestId == 1)));

    // B3 review fix 2 and 4: a suppress-only scope never hides what the CALLER left unsaved, and the generator's shift types keep their row.

    private static async Task TrackAnUnsavedChangeAsync(Rig r)
    {
        var type = await r.Db.ShiftTypes.SingleAsync(t => t.Id == AuditCaptureWorld.ShiftTypeId);
        type.RowColor = "#999999";   // tracked, NOT saved: the caller's own pending work
    }

    [Fact]
    public async Task HomeMaterialiserSync_WithAnUnsavedChangeOfTheCaller_IsNotSuppressed_AndTheCallersChangeKeepsItsRow()
    {
        await using var r = await Rig.CreateAsync();
        await SeedApprovedAfterAsync(r);
        await TrackAnUnsavedChangeAsync(r);
        var logger = new RecordingLogger<HomeMaterialiserService>();
        var service = new HomeMaterialiserService(r.Db, logger, new HomeTypeService(r.Db, NullLogger<HomeTypeService>.Instance), null, r.Scope);

        await service.SyncMaterialisedHomeRowsAsync(1);

        (await r.W.AutoRows()).Select(a => a.Action).Should().Contain("Auto:ShiftType:Modified", "the materialiser's save also saved the caller's pending change: it must be audited");
        (await r.Count(db => db.ShiftAssignments.Where(a => a.SourceTimeOffRequestId == 1))).Should().BeGreaterThan(0, "the materialiser still did its work");
        logger.Messages(LogLevel.Warning).Should().ContainSingle().Which.Should().Contain("ShiftType").And.Contain("not suppressed");
    }

    [Fact]
    public async Task HomeMaterialiserSync_WhenTheOnlyPendingThingIsAnAuditRow_StaysSuppressOnly()
    {
        await using var r = await Rig.CreateAsync();
        await SeedApprovedAfterAsync(r);
        r.Db.AuditLogs.Add(new AuditLog
        {
            CompanyId = Desk, UserId = Actor, UserEmail = "x", UserDisplayName = "x", Action = "TimeOffApproved", EntityType = "TimeOffRequest", EntityId = 1,
            Description = "the approval's own row, waiting for the next save", Timestamp = DateTime.UtcNow, IpAddress = "ip", UserAgent = "ua",
        });
        var logger = new RecordingLogger<HomeMaterialiserService>();
        var service = new HomeMaterialiserService(r.Db, logger, new HomeTypeService(r.Db, NullLogger<HomeTypeService>.Instance), null, r.Scope);

        await service.SyncMaterialisedHomeRowsAsync(1);

        (await r.W.AutoRows()).Should().BeEmpty("a pending audit row is not somebody's un-audited change");
        logger.Messages(LogLevel.Warning).Should().BeEmpty();
    }

    [Fact]
    public async Task HomeTypeGenerate_WithAnUnsavedChangeOfTheCaller_IsNotSuppressed_AndTheCallersChangeKeepsItsRow()
    {
        await using var r = await Rig.CreateAsync();
        await using (var db = r.W.PlainContext())
        {
            AddHomeType(db);
            AddHomeShiftTypes(db);
            await db.SaveChangesAsync();
        }
        await TrackAnUnsavedChangeAsync(r);
        var logger = new RecordingLogger<HomeTypeService>();
        var service = new HomeTypeService(r.Db, logger, null, r.Scope);

        var result = await service.GenerateHomeShiftsAsync(1, Monday, Monday.AddDays(6), new List<int> { Subject }, Actor);

        result.Created.Should().Be(2);
        (await r.W.AutoRows()).Select(a => a.Action).Should().Contain("Auto:ShiftType:Modified");
        logger.Messages(LogLevel.Warning).Should().ContainSingle().Which.Should().Contain("ShiftType").And.Contain("not suppressed");
    }

    [Fact]
    public async Task HomeTypeGenerate_TheHomeShiftTypesItCreates_KeepTheirAutomaticRow_WhileTheDerivedRowsStaySuppressed()
    {
        await using var r = await Rig.CreateAsync();
        await using (var db = r.W.PlainContext())
        {
            AddHomeType(db);   // no HOME shift types: the generator creates the three
            await db.SaveChangesAsync();
        }
        var service = new HomeTypeService(r.Db, NullLogger<HomeTypeService>.Instance, null, r.Scope);

        var result = await service.GenerateHomeShiftsAsync(1, Monday, Monday.AddDays(6), new List<int> { Subject }, Actor);

        result.Created.Should().Be(2);
        (await r.W.AutoRows()).Select(a => a.Action).Should().BeEquivalentTo(
            new List<string> { "Auto:ShiftType:Added", "Auto:ShiftType:Added", "Auto:ShiftType:Added" },
            "creating a shift type is a real change that keeps its row; the instances and assignments it derives are dropped");
    }

    // ----- import --------------------------------------------------------------------------------------------------------------------------

    private static string BuildChoreArchive(string folder, int chores)
    {
        var path = Path.Combine(folder, $"archive_{Guid.NewGuid():N}.zip");
        using var stream = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        void Entry(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }

        Entry("manifest.json",
            "{\"archiveId\":1,\"companyName\":\"Desk One\",\"companyId\":1,\"cutoffDate\":\"2026-06-01\",\"types\":0,\"createdAt\":\"2026-12-01T00:00:00Z\",\"createdBy\":7,\"rowCounts\":{},\"schemaVersion\":1}");
        var lines = new StringBuilder();
        for (var i = 1; i <= chores; i++)
            lines.Append("{\"type\":\"Chore\",\"data\":{\"id\":").Append(i)
                .Append(",\"companyId\":1,\"userId\":8,\"userEmail\":\"subject@test\",\"date\":\"2027-01-05\",\"title\":\"Imported chore ").Append(i)
                .Append("\",\"notes\":null,\"createdBy\":8,\"createdAt\":\"2026-12-01T00:00:00Z\",\"canceledAt\":null,\"canceledBy\":null}}\n");
        Entry("data.ndjson", lines.ToString());
        return path;
    }

    private static ImportService Importer(Rig r, IAuditBulkScope? scope)
    {
        var companies = new Mock<ICompanyCacheService>();
        companies.Setup(c => c.GetCompanyAsync(Desk)).ReturnsAsync(new Company { Id = Desk, Name = "Desk One", MoleculeId = 1 });
        return new ImportService(r.Db, r.Tenant.Object, r.Audit, NullLogger<ImportService>.Instance, r.W.Http, companies.Object, null, scope);
    }

    private static async Task ImportAsync(Rig r, IAuditBulkScope? scope, int chores, string folder)
    {
        var result = await Importer(r, scope).ImportArchiveAsync(new ImportRequest { ZipPath = BuildChoreArchive(folder, chores) });
        result.Success.Should().BeTrue(result.Error);
        result.Stats["Chore"].Inserted.Should().Be(chores);
    }

    [Fact]
    public async Task Import_IsSuppressOnly_AndKeepsItsOwnDataImportedRow()
    {
        var folder = Directory.CreateTempSubdirectory("b3-import-").FullName;
        try
        {
            await AssertSuppressedAsync(
                _ => Task.CompletedTask,
                (r, scope) => ImportAsync(r, scope, 3, folder),
                r => r.Count(db => db.Chores));

            await using var scoped = await Rig.CreateAsync();
            await ImportAsync(scoped, scoped.Scope, 3, folder);
            (await scoped.Rows("DataImported")).Should().ContainSingle("the hand-written row stays");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task AnImportOf300Rows_WritesNoAutoRow_AndTheOneHandWrittenRow()
    {
        var folder = Directory.CreateTempSubdirectory("b3-import300-").FullName;
        try
        {
            await using var control = await Rig.CreateAsync();
            await ImportAsync(control, null, 300, folder);
            (await control.W.AutoRows()).Should().HaveCount(300, "control: each imported chore is its own save, so 300 automatic rows without a scope");

            await using var scoped = await Rig.CreateAsync();
            await ImportAsync(scoped, scoped.Scope, 300, folder);
            (await scoped.W.AutoRows()).Should().BeEmpty();
            (await scoped.Rows("DataImported")).Should().ContainSingle();
            (await scoped.Count(db => db.Chores)).Should().Be(300);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ----- purge (a file database: the pre-purge backup is a VACUUM INTO of the live file) ---------------------------------------------------------

    private static async Task<(List<AuditLog> Auto, List<AuditLog> Purged, bool Success, int Instances)> PurgeAsync(bool withScope)
    {
        var folder = Directory.CreateTempSubdirectory("b3-purge-").FullName;
        try
        {
            var dbPath = Path.Combine(folder, "app.db");
            var connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false, ForeignKeys = true }.ToString();
            var plainOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
            await using (var schema = new AppDbContext(plainOptions))
            {
                await schema.Database.EnsureCreatedAsync();
                AuditCaptureWorld.Seed(schema);
            }

            var http = new FlowHttpContextAccessor();
            var request = AuditCaptureKit.SignedIn(Actor);
            http.HttpContext = request;
            var capture = new AuditChangeCaptureInterceptor(http, new AuditCaptureSwitch(), NullLogger<AuditChangeCaptureInterceptor>.Instance);
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var db = AuditCaptureWorld.BuildContext(connection, capture);

            var tenant = new Mock<ITenantResolver>();
            tenant.Setup(t => t.GetCurrentTenantId()).Returns(Desk);
            var audit = new AuditLogService(db, tenant.Object, http, NullLogger<AuditLogService>.Instance);
            IAuditBulkScope? scope = withScope ? new AuditBulkScope(audit, NullLogger<AuditBulkScope>.Instance) : null;

            var archive = new Mock<IArchiveService>();
            archive.Setup(a => a.ValidateFreshArchiveAsync(It.IsAny<DateOnly>(), It.IsAny<ArchiveDataTypes>())).ReturnsAsync(true);
            var companies = new Mock<ICompanyCacheService>();
            companies.Setup(c => c.GetCompanyAsync(Desk)).ReturnsAsync(new Company { Id = Desk, Name = "Desk One", DisplayName = "Desk One", MoleculeId = 1 });
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Data Source=" + dbPath,
                ["Backup:Directory"] = Path.Combine(folder, "Backups"),
            }).Build();
            var purge = new PurgeService(db, tenant.Object, archive.Object, audit, NullLogger<PurgeService>.Instance, configuration, http, companies.Object, null, scope);

            var result = await purge.PurgeDataAsync(new PurgeRequest
            {
                CutoffDate = new DateOnly(2027, 1, 1),
                Types = ArchiveDataTypes.Shifts,
                ArchiveConfirmed = true,
                TypedConfirmation = "DELETE DESK ONE BEFORE 2027-01-01",
            });

            await using var reader = new AppDbContext(plainOptions);
            var rows = await reader.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
            var instances = await reader.ShiftInstances.CountAsync();
            return (rows.Where(a => a.Action.StartsWith("Auto:", StringComparison.Ordinal)).ToList(),
                rows.Where(a => a.Action == "DataPurged").ToList(), result.Success, instances);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { /* a backup handle may linger on a slow disk; the OS temp folder cleans up */ }
        }
    }

    [Fact]
    public async Task Purge_IsSuppressOnly_AndKeepsItsOwnDataPurgedRow()
    {
        var control = await PurgeAsync(withScope: false);
        control.Success.Should().BeTrue();
        control.Instances.Should().Be(0, "the purge deleted the old instance");
        control.Auto.Should().NotBeEmpty("control: without a scope the purge IS captured");

        var scoped = await PurgeAsync(withScope: true);
        scoped.Success.Should().BeTrue();
        scoped.Instances.Should().Be(0);
        scoped.Auto.Should().BeEmpty();
        scoped.Purged.Should().ContainSingle("the hand-written row stays");
    }

    // ----- the draft commit: ONE summary row ---------------------------------------------------------------------------------------------------

    private sealed class StagedSurface : IDraftReconciler
    {
        private readonly Func<Task> _apply;

        public StagedSurface(DraftSurface surface, Func<Task> apply)
        {
            Surface = surface;
            _apply = apply;
        }

        public DraftSurface Surface { get; }
        public Task<string> CaptureBaselineAsync(DraftScope scope, CellKey cell) => Task.FromResult("a");

        public Task<IReadOnlyList<DraftCellState>> LoadTouchedCellsAsync(int draftSessionId)
            => Task.FromResult<IReadOnlyList<DraftCellState>>(new[] { new DraftCellState(new CellKey(1, new DateOnly(2026, 12, 15)), "a", "b") });

        public Task<string> ReadLiveAsync(DraftScope scope, CellKey cell) => Task.FromResult("a");
        public Task<bool> AuthorizeCellAsync(int actingUserId, DraftScope scope, CellKey cell) => Task.FromResult(true);

        public async Task<IReadOnlyList<DraftValidationIssue>> ReconcileCellAsync(int actingUserId, DraftScope scope, DraftCellState staged)
        {
            await _apply();
            return Array.Empty<DraftValidationIssue>();
        }

        public IEnumerable<string> NotifyGroupsFor(DraftScope scope, CellKey cell) => Array.Empty<string>();
        public Task BroadcastAsync(IEnumerable<string> groups) => Task.CompletedTask;
    }

    private static DraftScope ScopeOf(DraftSurface surface) => surface == DraftSurface.OnCall
        ? new DraftScope(surface, null, null, 1, Week, Week.AddDays(6))
        : new DraftScope(surface, 1, null, null, Week, Week.AddDays(6));

    private static async Task<(DraftLifecycle Lifecycle, DraftSession Session)> EnterAsync(Rig r, DraftSurface surface, Func<Task> apply)
    {
        var lifecycle = new DraftLifecycle(r.Db, new IDraftReconciler[] { new StagedSurface(surface, apply) }, bulkScope: r.Scope);
        var session = await lifecycle.EnterAsync(Actor, ScopeOf(surface));
        return (lifecycle, session);
    }

    /// <summary>3 empty slots added and the seeded assignment deleted in ONE save: the golden commit.</summary>
    private static Func<Task> ThreeAddedOneDeleted(Rig r) => async () =>
    {
        r.Db.ShiftAssignments.AddRange(Enumerable.Range(0, 3).Select(_ => new ShiftAssignment { CompanyId = Desk, ShiftInstanceId = AuditCaptureWorld.InstanceId }));
        r.Db.ShiftAssignments.Remove(await r.Db.ShiftAssignments.SingleAsync(a => a.Id == AuditCaptureWorld.AssignmentId));
        await r.Db.SaveChangesAsync();
    };

    [Fact]
    public async Task ADraftCommit_OfThreeAddedAndOneRemoved_IsExactlyOneDraftCommittedRow_AndNoAutoRow()
    {
        await using var r = await Rig.CreateAsync();
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, ThreeAddedOneDeleted(r));

        var result = await lifecycle.CommitAsync(session.Id, Actor);

        result.Committed.Should().BeTrue();
        var rows = await r.W.AuditRows();
        var row = rows.Should().ContainSingle("a commit leaves one summary row and nothing else").Subject;
        row.Action.Should().Be("DraftCommitted");
        row.EntityType.Should().Be("DraftSession");
        row.EntityId.Should().Be(session.Id);
        row.Description.Should().Be($"Committed draft {session.Id} (Shifts): 4 changes");
        row.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{\"Added\":3,\"Deleted\":1}}}");
        row.CompanyId.Should().Be(Desk);
        row.UserId.Should().Be(Actor);
        (await r.Count(db => db.ShiftAssignments)).Should().Be(3, "the three were added and the seeded one removed");
    }

    [Fact]
    public async Task ARolledBackCommit_WritesNoSummary_NoAutoRow_AndTheNextSaveIsCapturedAgain()
    {
        await using var r = await Rig.CreateAsync();
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, async () =>
        {
            await ThreeAddedOneDeleted(r)();
            throw new InvalidOperationException("the reconciler failed after it saved");
        });

        var act = () => lifecycle.CommitAsync(session.Id, Actor);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await r.W.AuditRows()).Should().BeEmpty("a rolled-back commit leaves no summary, and its saves were never rows");
        (await r.Count(db => db.ShiftAssignments)).Should().Be(1, "the transaction rolled back");

        var type = await r.Db.ShiftTypes.SingleAsync(t => t.Id == AuditCaptureWorld.ShiftTypeId);
        type.RowColor = "#999999";
        await r.Db.SaveChangesAsync();
        (await r.W.AutoRows()).Should().ContainSingle("the scope closed with the failed commit: the next save is audited");
    }

    [Fact]
    public async Task ARefusedCommit_OfASessionThatIsNotActive_WritesNothing_NotASecondSummary()
    {
        await using var r = await Rig.CreateAsync();
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, ThreeAddedOneDeleted(r));
        await lifecycle.CommitAsync(session.Id, Actor);

        var again = await lifecycle.CommitAsync(session.Id, Actor);

        again.Committed.Should().BeFalse();
        (await r.Rows("DraftCommitted")).Should().ContainSingle();
        (await r.W.AutoRows()).Should().BeEmpty();
    }

    // B3 review fix 1: the summary never claims a count it does not have.

    [Fact]
    public async Task ACommitMadeWhileTheCaptureIsOff_IsOneSummaryWithoutACount_AndWithoutDetails()
    {
        await using var r = await Rig.CreateAsync();
        r.W.Switch.Update(flagOn: false, hardOff: false);
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, ThreeAddedOneDeleted(r));

        var result = await lifecycle.CommitAsync(session.Id, Actor);

        result.Committed.Should().BeTrue();
        var row = (await r.W.AuditRows()).Should().ContainSingle("the commit is still summarised, and nothing else is written while the capture is off").Subject;
        row.Action.Should().Be("DraftCommitted");
        row.Description.Should().Be($"Committed draft {session.Id} (Shifts)", "the old '0 changes' was a false claim: nothing was counted");
        row.Details.Should().BeNull();
        (await r.Count(db => db.ShiftAssignments)).Should().Be(3, "the commit itself is unchanged");
    }

    [Fact]
    public async Task ACommitThatChangedNothingTheCaptureTracks_SaysNoCount_AndHasTheEmptyBulkDetails()
    {
        // A draft session's annotations and its own status are not in the capture catalog: a commit that applied only those counts nothing.
        await using var r = await Rig.CreateAsync();
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, () => Task.CompletedTask);

        var result = await lifecycle.CommitAsync(session.Id, Actor);

        result.Committed.Should().BeTrue();
        var row = (await r.W.AuditRows()).Should().ContainSingle().Subject;
        row.Description.Should().Be($"Committed draft {session.Id} (Shifts)");
        row.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{}}");
        (await r.W.AutoRows()).Should().BeEmpty();
    }

    [Fact]
    public async Task ACommitOfOneChange_SaysOneChange_NotOneChanges()
    {
        await using var r = await Rig.CreateAsync();
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, async () =>
        {
            r.Db.ShiftAssignments.Add(new ShiftAssignment { CompanyId = Desk, ShiftInstanceId = AuditCaptureWorld.InstanceId });
            await r.Db.SaveChangesAsync();
        });

        await lifecycle.CommitAsync(session.Id, Actor);

        (await r.W.AuditRows()).Should().ContainSingle().Which.Description.Should().Be($"Committed draft {session.Id} (Shifts): 1 change");
    }

    [Fact]
    public async Task AChoresCommit_IsOneSummaryRow_AndNoAutoRow()
    {
        await using var r = await Rig.CreateAsync();
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Chores, async () =>
        {
            r.Db.Chores.AddRange(Enumerable.Range(1, 2).Select(i => new Chore
            {
                CompanyId = Desk, MoleculeId = 1, UserId = Subject, Date = Week.AddDays(i), Title = "Chore " + i, CreatedBy = Actor,
            }));
            await r.Db.SaveChangesAsync();
        });

        await lifecycle.CommitAsync(session.Id, Actor);

        var row = (await r.W.AuditRows()).Should().ContainSingle().Subject;
        row.Action.Should().Be("DraftCommitted");
        row.Description.Should().Be($"Committed draft {session.Id} (Chores): 2 changes");
        row.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"Chore\":{\"Added\":2}}}");
    }

    [Fact]
    public async Task AnOnCallCommit_IsOneSummaryRow_AndNoAutoRow()
    {
        await using var r = await Rig.CreateAsync();
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.OnCall, async () =>
        {
            r.Db.OnDuties.AddRange(
                new OnDuty { UserId = Subject, Date = Week.AddDays(1), Type = OnDutyType.Hakam, CreatedBy = Actor },
                new OnDuty { UserId = Subject, Date = Week.AddDays(1), Type = OnDutyType.Lead, CreatedBy = Actor });
            await r.Db.SaveChangesAsync();
        });

        await lifecycle.CommitAsync(session.Id, Actor);

        var row = (await r.W.AuditRows()).Should().ContainSingle().Subject;
        row.Action.Should().Be("DraftCommitted");
        row.Description.Should().Be($"Committed draft {session.Id} (OnCall): 2 changes");
        row.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"OnDuty\":{\"Added\":2}}}");
    }

    [Fact]
    public async Task ACommitThatSavesTwice_WritesOneSummary_WithTheCountsSummed()
    {
        await using var r = await Rig.CreateAsync();
        await using (var seed = r.W.PlainContext())
        {
            seed.ShiftAssignments.Add(new ShiftAssignment { Id = 201, CompanyId = Desk, ShiftInstanceId = AuditCaptureWorld.InstanceId });
            await seed.SaveChangesAsync();
        }
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, async () =>
        {
            r.Db.ShiftAssignments.AddRange(Enumerable.Range(0, 2).Select(_ => new ShiftAssignment { CompanyId = Desk, ShiftInstanceId = AuditCaptureWorld.InstanceId }));
            await r.Db.SaveChangesAsync();                                                       // save 1: Added x2

            (await r.Db.ShiftAssignments.SingleAsync(a => a.Id == AuditCaptureWorld.AssignmentId)).Note = "swap ok";
            r.Db.ShiftAssignments.Remove(await r.Db.ShiftAssignments.SingleAsync(a => a.Id == 201));
            await r.Db.SaveChangesAsync();                                                       // save 2: Modified x1 + Deleted x1
        });

        await lifecycle.CommitAsync(session.Id, Actor);

        var row = (await r.W.AuditRows()).Should().ContainSingle().Subject;
        row.Description.Should().Be($"Committed draft {session.Id} (Shifts): 4 changes");
        row.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{\"Added\":2,\"Deleted\":1,\"Modified\":1}}}");
    }

    [Fact]
    public async Task ASuppressOnlyScopeInsideACommit_TakesItsOwnSaves_AndTheOuterSummaryCountsOnlyTheRest()
    {
        await using var r = await Rig.CreateAsync();
        await SeedApprovedAfterAsync(r);
        var (lifecycle, session) = await EnterAsync(r, DraftSurface.Shifts, async () =>
        {
            r.Db.ShiftAssignments.AddRange(Enumerable.Range(0, 2).Select(_ => new ShiftAssignment { CompanyId = Desk, ShiftInstanceId = AuditCaptureWorld.InstanceId }));
            await r.Db.SaveChangesAsync();                                                        // the commit's own save
            await Materialiser(r, r.Scope).SyncMaterialisedHomeRowsAsync(1);                      // an approval's HOME rows, in a nested suppress-only scope
        });

        await lifecycle.CommitAsync(session.Id, Actor);

        (await r.Count(db => db.ShiftAssignments.Where(a => a.SourceTimeOffRequestId == 1))).Should().BeGreaterThan(0, "the nested operation really ran");
        var row = (await r.W.AuditRows()).Should().ContainSingle().Subject;
        row.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{\"Added\":2}}}", "the innermost open scope takes the nested saves");
        row.Description.Should().Be($"Committed draft {session.Id} (Shifts): 2 changes");
    }

    // ----- the ambient frame: restored, never leaking --------------------------------------------------------------------------------------------

    [Fact]
    public async Task AfterTheScopeIsDisposed_TheNextSaveOnTheSameRequestIsCapturedAgain()
    {
        await using var r = await Rig.CreateAsync();
        await using (var bulk = r.Scope.Begin(null, "X", null, "x"))
        {
            var type = await r.Db.ShiftTypes.SingleAsync(t => t.Id == AuditCaptureWorld.ShiftTypeId);
            type.RowColor = "#999999";
            await r.Db.SaveChangesAsync();
        }
        (await r.W.AutoRows()).Should().BeEmpty("inside the scope the save was only counted");

        var area = await r.Db.Areas.SingleAsync(a => a.Id == 1);
        area.DisplayName = "Renamed";
        await r.Db.SaveChangesAsync();

        (await r.W.AutoRows()).Should().ContainSingle().Which.Action.Should().Be("Auto:area:Modified");
    }

    [Fact]
    public async Task AfterAnExceptionInsideTheScope_TheNextSaveIsCaptured()
    {
        await using var r = await Rig.CreateAsync();
        var act = async () =>
        {
            await using var bulk = r.Scope.Begin(null, "X", null, "x");
            (await r.Db.ShiftTypes.SingleAsync(t => t.Id == AuditCaptureWorld.ShiftTypeId)).RowColor = "#999999";
            await r.Db.SaveChangesAsync();
            throw new InvalidOperationException("boom");
        };
        await act.Should().ThrowAsync<InvalidOperationException>();

        (await r.Db.Areas.SingleAsync(a => a.Id == 1)).DisplayName = "Renamed";
        await r.Db.SaveChangesAsync();

        (await r.W.AutoRows()).Should().ContainSingle().Which.Action.Should().Be("Auto:area:Modified");
    }

    [Fact]
    public async Task TwoParallelFlows_OnlyTheOneInsideAScopeIsSuppressed_TheOtherIsCaptured()
    {
        await using var r = await Rig.CreateAsync();
        await using var other = AuditCaptureWorld.BuildContext((SqliteConnection)r.W.Fx.Db.Database.GetDbConnection(), r.W.Capture);
        var insideScope = new TaskCompletionSource();
        var outsideDone = new TaskCompletionSource();

        var scoped = Task.Run(async () =>
        {
            await using var bulk = r.Scope.Begin(null, "X", null, "x");
            insideScope.SetResult();
            await outsideDone.Task;                       // the other flow saves while this flow's scope is open
            (await r.Db.ShiftTypes.SingleAsync(t => t.Id == AuditCaptureWorld.ShiftTypeId)).RowColor = "#999999";
            await r.Db.SaveChangesAsync();
        });
        var unscoped = Task.Run(async () =>
        {
            await insideScope.Task;
            (await other.Areas.SingleAsync(a => a.Id == 1)).DisplayName = "Renamed";
            await other.SaveChangesAsync();
            outsideDone.SetResult();
        });
        await Task.WhenAll(scoped, unscoped);

        var auto = await r.W.AutoRows();
        auto.Should().ContainSingle("the flow outside any scope is audited; the scoped flow is only counted");
        auto[0].Action.Should().Be("Auto:area:Modified");
    }

    // ----- wiring ---------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ArchiveService_SavesNothing_SoItNeedsNoScope()
    {
        var source = CssTestHelpers.ReadRepoFile("Services", "ArchiveService.cs");

        source.Should().NotContain("SaveChanges", "an archive only READS the desk's data; if this ever saves catalog entities it needs a suppress-only scope");
        source.Should().NotContain("ExecuteUpdate").And.NotContain("ExecuteDelete");
    }

    [Collection(RazorPartialRenderer.CollectionName)]
    public sealed class WiringTests
    {
        private readonly RazorPartialRenderer _host;

        public WiringTests(RazorPartialRenderer host) => _host = host;

        [Fact]
        public void TheContainer_HandsTheBulkScopeToEveryCaller()
        {
            using var scope = _host.Services.CreateScope();
            var sp = scope.ServiceProvider;
            var callers = new object[]
            {
                sp.GetRequiredService<IDraftLifecycle>(), sp.GetRequiredService<IShiftProgramService>(), sp.GetRequiredService<IMasterProgramService>(),
                sp.GetRequiredService<IHomeTypeService>(), sp.GetRequiredService<IHomeMaterialiserService>(), sp.GetRequiredService<IImportService>(),
                sp.GetRequiredService<IPurgeService>(),
            };

            foreach (var caller in callers)
            {
                var field = caller.GetType().GetField("_bulkScope", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                field.Should().NotBeNull($"{caller.GetType().Name} has a _bulkScope field");
                field!.GetValue(caller).Should().BeOfType<AuditBulkScope>($"{caller.GetType().Name} must receive the registered scope, not the optional default");
            }
        }
    }
}
