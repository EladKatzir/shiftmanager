using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// C21 (open-items, owner Ruling R108): an archive could not be imported into a molecule that holds the same
/// shift-type key under two job types (for example AFTERNOON under Alhut and under Tech). The importer built its
/// shift-type lookup with <c>ToDictionaryAsync</c> keyed by key alone, so the whole import died with
/// "An item with the same key has already been added" before the first record (26 of the 37 snapshot desks, desk 1
/// among them), and the archive's ShiftInstance records carried only <c>shiftTypeKey</c>, so even a lookup that did not
/// throw could not tell the two shift types apart.
///
/// The fix is in the archive contract, with the owner's approval: each ShiftInstance record also carries
/// <c>jobTypeKey</c> (the job type's <c>Name</c>, its stable internal key, never a database id), appended after the
/// existing fields. The importer looks the shift type up by (job type, key) when the record carries the field; for an
/// old archive (no field) it uses the key alone when the molecule has it once, and fails that one record with a
/// specific message when the key is ambiguous. It never throws for the whole import and never guesses.
///
/// Same real-SQLite, real-files setup as the UD-06 tests of this class (the helpers are shared: this is a partial of
/// <see cref="ArchiveRoundTripTests"/>). The molecule of the source and of every destination is molecule 1; the
/// destinations list their shift types in another order than the source, so their job type and shift type ids differ
/// from the source's (a mapping by database id would map wrongly).
///
/// C21-01: the export writes <c>jobTypeKey</c> on every ShiftInstance record, last, with the job type's Name (null when the shift type has none); the other fields, types and the CSV are unchanged
/// C21-02: a new archive imports into a molecule with the same key under two job types: every instance and assignment lands on the right shift type
/// C21-03: round trip in one database: export, purge the rows, import: the rows come back on the same shift types
/// C21-04: an old archive (no jobTypeKey) whose keys are unique in the molecule imports, although the molecule holds a duplicated key
/// C21-05: an old archive with an ambiguous key fails those records one by one, with a message; the other records import
/// C21-06: a new archive whose job type does not exist in the target fails those records (no fallback to the key alone), with a message
/// C21-07: a record with a null jobTypeKey means "no job type": it does not map to a shift type that has one
/// C21-08: job type keys are matched without regard to case, like shift type keys
/// C21-09: importing the same new archive twice inserts nothing the second time (the duplicate check is per shift type)
/// C21-10: validation of an archive against a molecule with a duplicated key does not throw
/// C21-11: the lookup is the target molecule's: another molecule's shift types are never used and never make a key ambiguous
/// C21-12: unknown extra fields on a record are ignored
/// C21-13: two shift types with the same key and no job type cannot be told apart either: that record fails alone, with a message
/// </summary>
public partial class ArchiveRoundTripTests
{
    private const string AlhutName = "Alhut";
    private const string TechName = "Tech";

    private sealed record TypeSpec(string? JobType, string Key, int MoleculeId = 1);

    /// <summary>The source's shift types of molecule 1: AFTERNOON exists under two job types. Job type ids: Alhut 1, Tech 2.</summary>
    private static readonly TypeSpec[] SourceTypes =
    {
        new(AlhutName, "MORNING"), new(AlhutName, "AFTERNOON"), new(TechName, "AFTERNOON"), new(TechName, "HANAVA"), new(null, "CUSTOM_SOLO")
    };

    /// <summary>The same shift types in another order, so every id differs from the source's. Job type ids: Tech 1, Alhut 2.</summary>
    private static readonly TypeSpec[] ReversedTypes =
    {
        new(null, "CUSTOM_SOLO"), new(TechName, "HANAVA"), new(TechName, "AFTERNOON"), new(AlhutName, "AFTERNOON"), new(AlhutName, "MORNING")
    };

    /// <summary>What the importer reports for the archive <see cref="SeedDuplicateKeyDeskAsync"/> makes, imported in full.</summary>
    private static readonly Dictionary<string, (int Inserted, int Skipped, int Failed)> FreshDuplicateKeyImport = new()
    {
        ["ShiftInstance"] = (5, 0, 0),
        ["ShiftAssignment"] = (4, 0, 0),
        ["SwapRequest"] = (1, 0, 0),
        ["TimeOffRequest"] = (1, 0, 0),
        ["Chore"] = (1, 0, 0),
        ["OnDuty"] = (1, 0, 0)
    };

    /// <summary>The shift instances of the seeded desk as "date|job type|key|name" (job type "-" = none), sorted.</summary>
    private static readonly string[] SeededInstanceLabels =
    {
        "2026-01-15|Alhut|AFTERNOON|Alhut afternoon",
        "2026-01-15|Alhut|MORNING|Alhut morning",
        "2026-01-15|Tech|AFTERNOON|Tech afternoon",
        "2026-01-16|-|CUSTOM_SOLO|Solo",
        "2026-01-16|Tech|HANAVA|Tech hanava"
    };

    /// <summary>The assignments of the seeded desk as "user|job type|key" of the shift they sit on, sorted.</summary>
    private static readonly string[] SeededAssignmentLabels =
    {
        "Alice|Alhut|AFTERNOON",
        "Alice|Alhut|MORNING",
        "Bob|Tech|AFTERNOON",
        "Carol|Tech|HANAVA"
    };

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    /// <summary>Captures what the importer logs, so the per-record failure message can be read.</summary>
    private sealed class CapturingImportLogger : ILogger<ImportService>
    {
        public List<string> Warnings { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }

    /// <summary>A desk (company 1 of molecule 1, its users and the given shift types) in a database of its own, with a capturing logger.</summary>
    private sealed class DeskDestination : IDisposable
    {
        private readonly SqliteConnection _connection;
        public AppDbContext Db { get; }
        public ImportService Service { get; }
        public CapturingImportLogger Logger { get; } = new();
        public Dictionary<(string? JobType, string Key, int MoleculeId), int> ShiftTypeIds { get; }

        public DeskDestination(IEnumerable<TypeSpec> types)
        {
            _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
            _connection.Open();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
            Db.Database.EnsureCreated();

            Db.Companies.Add(new Company { Id = TestCompanyId, Name = "Test Company", MoleculeId = 1 });
            SeedUsers(Db);
            ShiftTypeIds = SeedShiftTypes(Db, types);

            Service = NewImportService(Db, Logger);
        }

        public void Dispose()
        {
            Db.Dispose();
            _connection.Dispose();
        }
    }

    private static ImportService NewImportService(AppDbContext db, ILogger<ImportService> logger)
    {
        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(x => x.GetCurrentTenantId()).Returns(TestCompanyId);
        var companyCache = new Mock<ICompanyCacheService>();
        companyCache.Setup(x => x.GetCompanyAsync(TestCompanyId)).ReturnsAsync(new Company { Id = TestCompanyId, Name = "Test Company" });
        return new ImportService(db, tenantResolver.Object, new Mock<IAuditLogService>().Object, logger, new Mock<IHttpContextAccessor>().Object, companyCache.Object);
    }

    private DeskDestination NewDeskDestination(IEnumerable<TypeSpec> types)
    {
        var destination = new DeskDestination(types);
        _destinations.Add(destination);
        return destination;
    }

    private static void SeedUsers(AppDbContext db)
    {
        db.Users.AddRange(
            new AppUser { Id = 1, CompanyId = TestCompanyId, Email = AliceEmail, DisplayName = "Alice" },
            new AppUser { Id = 2, CompanyId = TestCompanyId, Email = BobEmail, DisplayName = "Bob" },
            new AppUser { Id = 3, CompanyId = TestCompanyId, Email = CarolEmail, DisplayName = "Carol" });
    }

    /// <summary>Adds the job types the specs name (ids in order of first appearance) and the shift types (in the given order); returns the shift type ids.</summary>
    private static Dictionary<(string? JobType, string Key, int MoleculeId), int> SeedShiftTypes(AppDbContext db, IEnumerable<TypeSpec> types)
    {
        var specs = types.ToList();
        var jobTypeIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in specs.Select(t => t.JobType).Where(n => n != null).Select(n => n!).Distinct(StringComparer.Ordinal))
        {
            var jobType = new JobType { AreaId = 1, Name = name, DisplayName = name };
            db.JobTypes.Add(jobType);
            db.SaveChanges();
            jobTypeIds[name] = jobType.Id;
        }

        var added = new List<(TypeSpec Spec, ShiftType Entity)>();
        foreach (var spec in specs)
        {
            var entity = new ShiftType
            {
                Scope = ShiftScope.Molecule,
                Key = spec.Key,
                MoleculeId = spec.MoleculeId,
                JobTypeId = spec.JobType == null ? null : jobTypeIds[spec.JobType]
            };
            db.ShiftTypes.Add(entity);
            added.Add((spec, entity));
        }
        db.SaveChanges();
        // Two specs may name the same (job type, key): the first one's id is kept.
        return added.GroupBy(a => (a.Spec.JobType, a.Spec.Key, a.Spec.MoleculeId)).ToDictionary(g => g.Key, g => g.First().Entity.Id);
    }

    /// <summary>
    /// The source desk: company 1 of molecule 1, three users, <see cref="SourceTypes"/> and records of every type, all dated
    /// before the cutoff. AFTERNOON sits on one day under both Alhut and Tech, and Alice's and Bob's assignments to them are swapped.
    /// </summary>
    private async Task SeedDuplicateKeyDeskAsync()
    {
        _db.Companies.Add(new Company { Id = TestCompanyId, Name = "Test Company", MoleculeId = 1 });
        SeedUsers(_db);
        var ids = SeedShiftTypes(_db, SourceTypes);

        var morning = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = ids[(AlhutName, "MORNING", 1)], WorkDate = new DateOnly(2026, 1, 15), Name = "Alhut morning", StaffingRequired = 1 };
        var alhutAfternoon = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = ids[(AlhutName, "AFTERNOON", 1)], WorkDate = new DateOnly(2026, 1, 15), Name = "Alhut afternoon", StaffingRequired = 2 };
        var techAfternoon = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = ids[(TechName, "AFTERNOON", 1)], WorkDate = new DateOnly(2026, 1, 15), Name = "Tech afternoon", StaffingRequired = 3 };
        var hanava = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = ids[(TechName, "HANAVA", 1)], WorkDate = new DateOnly(2026, 1, 16), Name = "Tech hanava", StaffingRequired = 1 };
        var solo = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = ids[(null, "CUSTOM_SOLO", 1)], WorkDate = new DateOnly(2026, 1, 16), Name = "Solo", StaffingRequired = 1 };
        _db.ShiftInstances.AddRange(morning, alhutAfternoon, techAfternoon, hanava, solo);
        await _db.SaveChangesAsync();

        var onAlhutAfternoon = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = alhutAfternoon.Id, UserId = 1 };
        var onTechAfternoon = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = techAfternoon.Id, UserId = 2 };
        var onHanava = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = hanava.Id, UserId = 3 };
        var onMorning = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = morning.Id, UserId = 1 };
        _db.ShiftAssignments.AddRange(onAlhutAfternoon, onTechAfternoon, onHanava, onMorning);
        await _db.SaveChangesAsync();

        _db.SwapRequests.Add(new SwapRequest
        {
            CompanyId = TestCompanyId, FromAssignmentId = onAlhutAfternoon.Id, ToAssignmentId = onTechAfternoon.Id, FromUserId = 1, ToUserId = 2,
            Status = RequestStatus.Approved, Reason = "Swap afternoons", ReviewedAt = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc)
        });
        _db.TimeOffRequests.Add(new TimeOffRequest { CompanyId = TestCompanyId, UserId = 2, StartDate = new DateOnly(2026, 1, 5), EndDate = new DateOnly(2026, 1, 6), Reason = "Bob flu", Status = RequestStatus.Approved });
        _db.Chores.Add(new Chore { CompanyId = TestCompanyId, UserId = 1, Date = new DateOnly(2026, 2, 1), Title = "Clean kitchen", CreatedBy = 1, CreatedAt = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc) });
        _db.OnDuties.Add(new OnDuty { UserId = 3, Date = new DateOnly(2026, 3, 1), Type = OnDutyType.Hakam, Notes = "Carol duty", CreatedBy = 1 });
        await _db.SaveChangesAsync();
    }

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The shift instances as "date|job type|key|name", sorted: what is in the database, read through the shift type each one points at.</summary>
    private static async Task<List<string>> InstanceLabelsAsync(AppDbContext db)
    {
        var rows = await db.ShiftInstances.AsNoTracking().Include(i => i.ShiftType).ThenInclude(s => s.JobType).ToListAsync();
        return rows.Select(i => Day(i.WorkDate) + "|" + (i.ShiftType.JobType?.Name ?? "-") + "|" + i.ShiftType.Key + "|" + i.Name)
            .OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    /// <summary>"user|job type|key" of the shift each assignment sits on, sorted.</summary>
    private static async Task<List<string>> AssignmentLabelsAsync(AppDbContext db)
    {
        var rows = await db.ShiftAssignments.AsNoTracking().Include(a => a.User)
            .Include(a => a.ShiftInstance).ThenInclude(i => i.ShiftType).ThenInclude(s => s.JobType).ToListAsync();
        return rows.Select(a => a.User!.DisplayName + "|" + (a.ShiftInstance.ShiftType.JobType?.Name ?? "-") + "|" + a.ShiftInstance.ShiftType.Key)
            .OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    /// <summary>The records as an archive made before C21 has them: no <c>jobTypeKey</c> on ShiftInstance.</summary>
    private static string WithoutJobTypeKey(string ndjson) => EditRecords(ndjson, (_, _) => true, (type, data) =>
    {
        if (type == "ShiftInstance")
        {
            data.Remove("jobTypeKey");
        }
    });

    /// <summary>Rewrites the records: keeps those <paramref name="keep"/> accepts and lets <paramref name="edit"/> change each one kept.</summary>
    private static string EditRecords(string ndjson, Func<string, JsonObject, bool> keep, Action<string, JsonObject>? edit = null)
    {
        var lines = new List<string>();
        foreach (var (type, data) in Records(ndjson))
        {
            if (!keep(type, data))
            {
                continue;
            }
            edit?.Invoke(type, data);
            lines.Add(new JsonObject { ["type"] = type, ["data"] = data.DeepClone() }.ToJsonString());
        }
        return string.Join("\n", lines) + "\n";
    }

    private static bool IsInstanceNamed(JsonObject data, string name) => data["name"]?.GetValue<string>() == name;

    /// <summary>The ids of the ShiftInstance records of a created archive, by instance name (what the later records refer to).</summary>
    private static Dictionary<string, int> InstanceIds(string ndjson)
        => Records(ndjson).Where(r => r.Type == "ShiftInstance").ToDictionary(r => r.Data["name"]!.GetValue<string>(), r => r.Data["id"]!.GetValue<int>(), StringComparer.Ordinal);

    /// <summary>
    /// The created archive without the instances <paramref name="drop"/> accepts, the assignments that sit on them and every swap request
    /// (the seeded swap uses the two afternoon assignments): what is left refers only to instances that are still there.
    /// </summary>
    private static string WithoutInstances(string ndjson, Func<JsonObject, bool> drop)
    {
        var dropped = Records(ndjson).Where(r => r.Type == "ShiftInstance" && drop(r.Data)).Select(r => r.Data["id"]!.GetValue<int>()).ToHashSet();
        return EditRecords(ndjson, (type, data) => type switch
        {
            "ShiftInstance" => !dropped.Contains(data["id"]!.GetValue<int>()),
            "ShiftAssignment" => !dropped.Contains(data["shiftInstanceId"]!.GetValue<int>()),
            "SwapRequest" => false,
            _ => true
        });
    }

    private static bool IsAfternoon(JsonObject instance) => instance["shiftTypeKey"]!.GetValue<string>() == "AFTERNOON";

    private async Task<string> CreateDuplicateKeyArchiveAsync()
    {
        await SeedDuplicateKeyDeskAsync();
        return (await CreateAsync()).NdjsonZipPath;
    }

    // ---------------------------------------------------------------------------------------------
    // Tests
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// C21-01 (req 1): every ShiftInstance record carries <c>jobTypeKey</c>, appended after the existing fields, with the Name of the
    /// job type of the instance's shift type (null for a shift type without a job type). The existing fields keep their names and
    /// order, the other record types and the CSV zip are unchanged, and the value is a name, never an id.
    /// </summary>
    [Fact]
    public async Task C21_01_TheExport_WritesJobTypeKey_LastOnEveryShiftInstance_AndNothingElseChanges()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var records = RecordsOf(zip);

        var instances = records.Where(r => r.Type == "ShiftInstance").ToList();
        instances.Should().HaveCount(5);
        foreach (var (_, data) in instances)
        {
            data.Select(p => p.Key).Should().Equal(RecordKeys["ShiftInstance"], "the existing keys keep their order and the new one comes last");
            data.Select(p => p.Key).Last().Should().Be("jobTypeKey");
        }

        // "shiftTypeKey|jobTypeKey" per instance name; "<null>" is a JSON null.
        var byName = instances.ToDictionary(r => r.Data["name"]!.GetValue<string>(),
            r => r.Data["shiftTypeKey"]!.GetValue<string>() + "|" + (r.Data["jobTypeKey"]?.GetValue<string>() ?? "<null>"), StringComparer.Ordinal);
        byName["Alhut morning"].Should().Be("MORNING|Alhut");
        byName["Alhut afternoon"].Should().Be("AFTERNOON|Alhut");
        byName["Tech afternoon"].Should().Be("AFTERNOON|Tech");
        byName["Tech hanava"].Should().Be("HANAVA|Tech");
        byName["Solo"].Should().Be("CUSTOM_SOLO|<null>", "a shift type without a job type is written with a null jobTypeKey (the key is present)");

        foreach (var (type, keys) in RecordKeys.Where(k => k.Key != "ShiftInstance"))
        {
            var ofType = records.Where(r => r.Type == type).ToList();
            ofType.Should().NotBeEmpty(type);
            foreach (var (_, data) in ofType)
            {
                data.Select(p => p.Key).Should().Equal(keys, $"{type}: unchanged");
            }
        }

        using var csv = ZipFile.OpenRead(Directory.GetFiles(_archivesFolder, "archive_csv_*.zip").Single());
        using var reader = new StreamReader(csv.GetEntry("csv/shift_instances.csv")!.Open());
        reader.ReadLine().Should().Be("Id,CompanyId,ShiftTypeKey,WorkDate,Name,StaffingRequired,UpdatedAt", "the human-readable CSV is not part of the contract change");
    }

    /// <summary>
    /// C21-02 (req 2, 3; the bug): a new archive imports into a molecule that holds AFTERNOON under both Alhut and Tech. Nothing throws,
    /// every record imports, and every instance and assignment lands on the shift type of its own job type (the destination's ids and
    /// job type ids differ from the source's).
    /// </summary>
    [Fact]
    public async Task C21_02_ANewArchive_ImportsIntoAMoleculeWithTheSameKeyUnderTwoJobTypes_OntoTheRightShiftTypes()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var target = NewDeskDestination(ReversedTypes);

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip });

        AssertOutcomes(import, FreshDuplicateKeyImport, "new archive");
        import.Error.Should().BeNull();
        (await InstanceLabelsAsync(target.Db)).Should().Equal(SeededInstanceLabels);
        (await AssignmentLabelsAsync(target.Db)).Should().Equal(SeededAssignmentLabels);

        // The two afternoon instances sit on the destination's two different AFTERNOON shift types.
        var afternoonTypes = await target.Db.ShiftInstances.AsNoTracking().Where(i => i.Name.EndsWith("afternoon")).OrderBy(i => i.Name).Select(i => i.ShiftTypeId).ToListAsync();
        afternoonTypes.Should().Equal(target.ShiftTypeIds[(AlhutName, "AFTERNOON", 1)], target.ShiftTypeIds[(TechName, "AFTERNOON", 1)]);

        // The swap points at the two imported assignments, not at whatever carries the same key.
        var assignmentLabelById = (await target.Db.ShiftAssignments.AsNoTracking().Include(a => a.User)
                .Include(a => a.ShiftInstance).ThenInclude(i => i.ShiftType).ThenInclude(s => s.JobType).ToListAsync())
            .ToDictionary(a => a.Id, a => a.User!.DisplayName + "|" + (a.ShiftInstance.ShiftType.JobType?.Name ?? "-") + "|" + a.ShiftInstance.ShiftType.Key);
        var swap = await target.Db.SwapRequests.AsNoTracking().SingleAsync();
        assignmentLabelById[swap.FromAssignmentId].Should().Be("Alice|Alhut|AFTERNOON");
        assignmentLabelById[swap.ToAssignmentId!.Value].Should().Be("Bob|Tech|AFTERNOON");
    }

    /// <summary>
    /// C21-03 (req: round trip): export a desk with a duplicated key, purge its rows, import the archive into the same database: the
    /// instances and assignments come back on the very shift types (same ids) they had, and the other record types come back too.
    /// </summary>
    [Fact]
    public async Task C21_03_RoundTrip_ExportPurgeImport_RestoresTheRowsOnTheSameShiftTypes()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var typeByInstanceName = (await _db.ShiftInstances.AsNoTracking().ToListAsync()).ToDictionary(i => i.Name, i => i.ShiftTypeId, StringComparer.Ordinal);
        (await InstanceLabelsAsync(_db)).Should().Equal(SeededInstanceLabels, "the seeded desk is what the archive was taken from");

        await _db.SwapRequests.ExecuteDeleteAsync();
        await _db.ShiftAssignments.ExecuteDeleteAsync();
        await _db.ShiftInstances.ExecuteDeleteAsync();
        await _db.TimeOffRequests.ExecuteDeleteAsync();
        await _db.Chores.ExecuteDeleteAsync();
        await _db.OnDuties.ExecuteDeleteAsync();
        _db.ChangeTracker.Clear();
        (await _db.ShiftInstances.CountAsync()).Should().Be(0, "the purge removed the rows");

        var import = await NewImportService(_db, new CapturingImportLogger()).ImportArchiveAsync(new ImportRequest { ZipPath = zip });

        AssertOutcomes(import, FreshDuplicateKeyImport, "round trip");
        (await InstanceLabelsAsync(_db)).Should().Equal(SeededInstanceLabels);
        (await AssignmentLabelsAsync(_db)).Should().Equal(SeededAssignmentLabels);
        var after = (await _db.ShiftInstances.AsNoTracking().ToListAsync()).ToDictionary(i => i.Name, i => i.ShiftTypeId, StringComparer.Ordinal);
        after.Should().BeEquivalentTo(typeByInstanceName, "each instance is back on the same shift type (the same row, not just the same key)");
        (await _db.TimeOffRequests.CountAsync()).Should().Be(1);
        (await _db.Chores.CountAsync()).Should().Be(1);
        (await _db.OnDuties.CountAsync()).Should().Be(1);
    }

    /// <summary>
    /// C21-04 (req 2, old archives): an archive made before C21 (no <c>jobTypeKey</c>) whose keys are all unique in the target molecule
    /// imports, mapped by key alone, although the molecule holds another key (AFTERNOON) under two job types: the lookup no longer
    /// throws on it and the unreferenced duplicate does not matter.
    /// </summary>
    [Fact]
    public async Task C21_04_AnOldArchive_WithKeysThatAreUniqueInTheMolecule_ImportsByKeyAlone()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var oldZip = RewriteZip(zip, "c21-04", data: d => WithoutJobTypeKey(WithoutInstances(d, IsAfternoon)));
        var records = RecordsOf(oldZip);
        records.Where(r => r.Type == "ShiftInstance").Should().HaveCount(3).And.OnlyContain(r => !r.Data.ContainsKey("jobTypeKey"), "this is an old-format archive");
        var target = NewDeskDestination(ReversedTypes);

        AssertValid(await target.Service.ValidateArchiveAsync(oldZip), "old archive");
        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = oldZip });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (3, 0, 0),
            ["ShiftAssignment"] = (2, 0, 0),
            ["TimeOffRequest"] = (1, 0, 0),
            ["Chore"] = (1, 0, 0),
            ["OnDuty"] = (1, 0, 0)
        }, "old archive, unique keys");
        import.Error.Should().BeNull();
        (await InstanceLabelsAsync(target.Db)).Should().Equal(
            "2026-01-15|Alhut|MORNING|Alhut morning", "2026-01-16|-|CUSTOM_SOLO|Solo", "2026-01-16|Tech|HANAVA|Tech hanava");
        target.Logger.Warnings.Should().BeEmpty("nothing failed");
    }

    /// <summary>
    /// C21-05 (req 2, 3): an old archive that names a key the molecule holds under two job types (AFTERNOON) cannot say which shift
    /// type it means. Those two records fail ONE BY ONE with a message that names the key and the job types that hold it (never a
    /// guess, never an exception for the whole import); the assignments and the swap that depend on them fail with them; every
    /// other record imports.
    /// </summary>
    [Fact]
    public async Task C21_05_AnOldArchive_WithAnAmbiguousKey_FailsThoseRecordsOneByOne_AndImportsTheRest()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var ids = InstanceIds(RecordsToText(zip));
        var oldZip = RewriteZip(zip, "c21-05", data: WithoutJobTypeKey);
        var target = NewDeskDestination(ReversedTypes);

        AssertValid(await target.Service.ValidateArchiveAsync(oldZip), "old archive");
        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = oldZip });

        import.Success.Should().BeTrue("the import as a whole does not fail: " + import.Error);
        import.Error.Should().BeNull();
        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (3, 0, 2),
            ["ShiftAssignment"] = (2, 0, 2),     // the two on the afternoon instances are not mapped
            ["SwapRequest"] = (0, 0, 1),         // it starts at an assignment that was not mapped
            ["TimeOffRequest"] = (1, 0, 0),
            ["Chore"] = (1, 0, 0),
            ["OnDuty"] = (1, 0, 0)
        }, "old archive, ambiguous key");
        (await InstanceLabelsAsync(target.Db)).Should().Equal(
            "2026-01-15|Alhut|MORNING|Alhut morning", "2026-01-16|-|CUSTOM_SOLO|Solo", "2026-01-16|Tech|HANAVA|Tech hanava");

        target.Logger.Warnings.Should().HaveCount(2, "one message per failed record");
        foreach (var name in new[] { "Alhut afternoon", "Tech afternoon" })
        {
            var message = target.Logger.Warnings.Should().ContainSingle(w => w.Contains("ShiftInstance " + ids[name].ToString(CultureInfo.InvariantCulture) + " ", StringComparison.Ordinal)).Subject;
            message.Should().Contain("2026-01-15").And.Contain("'AFTERNOON'").And.Contain("without a job type")
                .And.Contain("more than one shift type").And.Contain(AlhutName).And.Contain(TechName);
        }
    }

    /// <summary>
    /// C21-06 (req 2): a new archive whose record names a job type the target molecule does not have for that key fails that record
    /// with a message that names the key and the job type. It is NOT mapped to the shift type that has the same key under another
    /// job type; the other records import (the swap too: it only loses its target assignment).
    /// </summary>
    [Fact]
    public async Task C21_06_ANewArchive_WithAJobTypeTheTargetDoesNotHaveForThatKey_FailsThatRecord_WithoutFallingBackToTheKey()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var edited = RewriteZip(zip, "c21-06", data: d => EditRecords(d, (_, _) => true, (type, data) =>
        {
            if (type == "ShiftInstance" && IsInstanceNamed(data, "Tech afternoon"))
            {
                data["jobTypeKey"] = "Ghost";
            }
        }));
        var target = NewDeskDestination(ReversedTypes);

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = edited });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (4, 0, 1),
            ["ShiftAssignment"] = (3, 0, 1),
            ["SwapRequest"] = (1, 0, 0),
            ["TimeOffRequest"] = (1, 0, 0),
            ["Chore"] = (1, 0, 0),
            ["OnDuty"] = (1, 0, 0)
        }, "unknown job type");
        (await InstanceLabelsAsync(target.Db)).Should().Equal(SeededInstanceLabels.Where(l => !l.Contains("Tech afternoon", StringComparison.Ordinal)));
        var message = target.Logger.Warnings.Should().ContainSingle().Subject;
        message.Should().Contain("ShiftInstance").And.Contain("'AFTERNOON'").And.Contain("'Ghost'");
    }

    /// <summary>
    /// C21-07 (req 2): a record whose <c>jobTypeKey</c> is null means "no job type". It does not map to a shift type that has a job
    /// type (MORNING exists only under Alhut), and a record that names a job type does not map to a shift type that has none
    /// (CUSTOM_SOLO). Both fail alone with a message; the rest imports.
    /// </summary>
    [Fact]
    public async Task C21_07_ANullJobTypeKey_MeansNoJobType_AndANamedJobTypeIsNotAShiftTypeWithoutOne()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var edited = RewriteZip(zip, "c21-07", data: d => EditRecords(d, (_, _) => true, (type, data) =>
        {
            if (type != "ShiftInstance")
            {
                return;
            }
            if (IsInstanceNamed(data, "Alhut morning"))
            {
                data["jobTypeKey"] = null;
            }
            else if (IsInstanceNamed(data, "Solo"))
            {
                data["jobTypeKey"] = AlhutName;
            }
        }));
        var target = NewDeskDestination(ReversedTypes);

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = edited });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (3, 0, 2),
            ["ShiftAssignment"] = (3, 0, 1),     // Alice's morning assignment is not mapped
            ["SwapRequest"] = (1, 0, 0),
            ["TimeOffRequest"] = (1, 0, 0),
            ["Chore"] = (1, 0, 0),
            ["OnDuty"] = (1, 0, 0)
        }, "null and named job types");
        (await InstanceLabelsAsync(target.Db)).Should().Equal(
            "2026-01-15|Alhut|AFTERNOON|Alhut afternoon", "2026-01-15|Tech|AFTERNOON|Tech afternoon", "2026-01-16|Tech|HANAVA|Tech hanava");
        target.Logger.Warnings.Should().HaveCount(2);
        target.Logger.Warnings.Should().ContainSingle(w => w.Contains("'MORNING'", StringComparison.Ordinal)).Which.Should().Contain("no job type");
        target.Logger.Warnings.Should().ContainSingle(w => w.Contains("'CUSTOM_SOLO'", StringComparison.Ordinal)).Which.Should().Contain("'Alhut'");
    }

    /// <summary>C21-08 (req 2): job type keys are matched without regard to case, as the importer's shift-type lookup always compared keys.</summary>
    [Fact]
    public async Task C21_08_JobTypeKeys_AreMatchedWithoutRegardToCase()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var lowered = RewriteZip(zip, "c21-08", data: d => EditRecords(d, (_, _) => true, (type, data) =>
        {
            if (type == "ShiftInstance" && data["jobTypeKey"] is JsonValue jobType)
            {
                data["jobTypeKey"] = jobType.GetValue<string>().ToUpperInvariant();
            }
        }));
        var target = NewDeskDestination(ReversedTypes);

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = lowered });

        AssertOutcomes(import, FreshDuplicateKeyImport, "other casing");
        (await InstanceLabelsAsync(target.Db)).Should().Equal(SeededInstanceLabels);
    }

    /// <summary>
    /// C21-09 (req 2): importing the same new archive a second time inserts nothing. The duplicate check is per shift type, so the
    /// first import inserts BOTH afternoon instances of the same day (they are not duplicates of each other) and the second skips
    /// all five instances (and fails the records that depend on them, as UD06-08 pins for any archive).
    /// </summary>
    [Fact]
    public async Task C21_09_ImportingTheSameNewArchiveTwice_InsertsNothingTheSecondTime()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var target = NewDeskDestination(ReversedTypes);
        AssertOutcomes(await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip }), FreshDuplicateKeyImport, "first import");

        var second = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip });

        AssertOutcomes(second, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (0, 5, 0),
            ["ShiftAssignment"] = (0, 0, 4),
            ["SwapRequest"] = (0, 0, 1),
            ["TimeOffRequest"] = (0, 1, 0),
            ["Chore"] = (0, 1, 0),
            ["OnDuty"] = (0, 1, 0)
        }, "second import");
        (await InstanceLabelsAsync(target.Db)).Should().Equal(SeededInstanceLabels);
        (await AssignmentLabelsAsync(target.Db)).Should().Equal(SeededAssignmentLabels);
    }

    /// <summary>C21-10: validating an archive against a molecule with a duplicated key does not throw and passes (a new and an old archive).</summary>
    [Fact]
    public async Task C21_10_Validation_AgainstAMoleculeWithADuplicatedKey_DoesNotThrow()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var oldZip = RewriteZip(zip, "c21-10", data: WithoutJobTypeKey);
        var target = NewDeskDestination(ReversedTypes);

        AssertValid(await target.Service.ValidateArchiveAsync(zip), "new archive");
        AssertValid(await target.Service.ValidateArchiveAsync(oldZip), "old archive");
    }

    /// <summary>
    /// C21-11 (tenant isolation): the lookup is the target molecule's. (a) A shift type another molecule holds never satisfies a key
    /// the target molecule lacks: the validation refuses and nothing is written. (b) Another molecule's duplicate of a key does not make
    /// that key ambiguous in the target: an old archive's AFTERNOON maps to the target's only one, and not to the other molecule's.
    /// </summary>
    [Fact]
    public async Task C21_11_TheLookup_IsTheTargetMoleculesOnly()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();

        var lacking = NewDeskDestination(new TypeSpec[]
        {
            new(AlhutName, "MORNING"),
            new(AlhutName, "AFTERNOON", 2), new(TechName, "AFTERNOON", 2), new(TechName, "HANAVA", 2), new(null, "CUSTOM_SOLO", 2)
        });
        var validation = await lacking.Service.ValidateArchiveAsync(zip);
        validation.IsValid.Should().BeFalse();
        validation.MissingShiftTypeKeys.Should().BeEquivalentTo("AFTERNOON", "HANAVA", "CUSTOM_SOLO");
        var refused = await lacking.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip });
        refused.Success.Should().BeFalse();
        (await lacking.Db.ShiftInstances.CountAsync()).Should().Be(0, "nothing is imported onto another molecule's shift types");

        var oldZip = RewriteZip(zip, "c21-11", data: d => WithoutJobTypeKey(WithoutInstances(d, i => i["name"]!.GetValue<string>() == "Tech afternoon")));
        var own = NewDeskDestination(new TypeSpec[]
        {
            new(AlhutName, "MORNING"), new(AlhutName, "AFTERNOON"), new(TechName, "HANAVA"), new(null, "CUSTOM_SOLO"),
            new(TechName, "AFTERNOON", 2), new(AlhutName, "AFTERNOON", 2)
        });
        var import = await own.Service.ImportArchiveAsync(new ImportRequest { ZipPath = oldZip });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (4, 0, 0),
            ["ShiftAssignment"] = (3, 0, 0),
            ["TimeOffRequest"] = (1, 0, 0),
            ["Chore"] = (1, 0, 0),
            ["OnDuty"] = (1, 0, 0)
        }, "other molecule's duplicate");
        var afternoonTypeId = await own.Db.ShiftInstances.AsNoTracking().Where(i => i.Name == "Alhut afternoon").Select(i => i.ShiftTypeId).SingleAsync();
        afternoonTypeId.Should().Be(own.ShiftTypeIds[(AlhutName, "AFTERNOON", 1)]);
        (await own.Db.ShiftTypes.AsNoTracking().Where(s => s.Id == afternoonTypeId).Select(s => s.MoleculeId).SingleAsync()).Should().Be(1);
    }

    /// <summary>C21-12: a record with fields the importer does not know (a later format adds them) imports as before: unknown fields are ignored.</summary>
    [Fact]
    public async Task C21_12_UnknownExtraFieldsOnARecord_AreIgnored()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var extended = RewriteZip(zip, "c21-12", data: d => EditRecords(d, (_, _) => true, (type, data) =>
        {
            data["futureField"] = new JsonObject { ["nested"] = 1 };
            if (type == "ShiftInstance")
            {
                data["jobTypeKeyV2"] = "x";
            }
        }));
        var target = NewDeskDestination(ReversedTypes);

        AssertValid(await target.Service.ValidateArchiveAsync(extended), "extended archive");
        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = extended });

        AssertOutcomes(import, FreshDuplicateKeyImport, "extended archive");
        (await InstanceLabelsAsync(target.Db)).Should().Equal(SeededInstanceLabels);
    }

    /// <summary>
    /// C21-13 (never guess): two shift types with the same key and NO job type (the database allows it: a unique index does not
    /// compare NULLs) cannot be told apart either. A record that says "no job type" for that key fails alone, with a message.
    /// </summary>
    [Fact]
    public async Task C21_13_TwoShiftTypesWithTheSameKeyAndNoJobType_FailThatRecordAlone()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var target = NewDeskDestination(new TypeSpec[]
        {
            new(null, "CUSTOM_SOLO"), new(null, "CUSTOM_SOLO"),
            new(AlhutName, "MORNING"), new(AlhutName, "AFTERNOON"), new(TechName, "AFTERNOON"), new(TechName, "HANAVA")
        });

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (4, 0, 1),
            ["ShiftAssignment"] = (4, 0, 0),
            ["SwapRequest"] = (1, 0, 0),
            ["TimeOffRequest"] = (1, 0, 0),
            ["Chore"] = (1, 0, 0),
            ["OnDuty"] = (1, 0, 0)
        }, "two shift types without a job type");
        (await InstanceLabelsAsync(target.Db)).Should().Equal(SeededInstanceLabels.Where(l => !l.Contains("CUSTOM_SOLO", StringComparison.Ordinal)));
        target.Logger.Warnings.Should().ContainSingle().Which.Should().Contain("more than one shift type 'CUSTOM_SOLO' under no job type");
    }

    private static string RecordsToText(string zipPath) => ReadEntryText(zipPath, "data.ndjson");
}
