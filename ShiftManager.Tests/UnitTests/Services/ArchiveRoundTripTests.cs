using System.Data.Common;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// UD-06 (open-items C16, owner decision 2026-12-11, ruling R95): the app re-imports the archives it creates.
///
/// Two defects kept an archive made by <see cref="ArchiveService.CreateArchiveAsync"/> from importing through
/// <see cref="ImportService"/>:
///   1. <c>manifest.json</c> is written camelCase (<c>companyId</c>) and was read case-sensitively, so the company
///      read as 0 / "" and validation failed with "Archive is for '' (ID: 0)".
///   2. The importer needs <c>userEmail</c> on TimeOffRequest, Chore and OnDuty records, but the exporter wrote it
///      only on ShiftAssignment, so those three types failed per record ("Failed") once the manifest was readable.
/// The importer now reads the manifest case-insensitively and the exporter writes <c>userEmail</c> on the three
/// types. Nothing else in the archive changes (keys, key order, serializer options, CSV zip, file names, hash).
///
/// Real SQLite and real files in a private temp folder (no mocked filesystem, no in-memory EF provider), like
/// <see cref="ArchiveServiceZipHashTests"/>. The create side is the real <see cref="ArchiveService"/> over seeded rows
/// of every exported type; the import side is the real <see cref="ImportService"/> over a second database that holds
/// the company, its users (same ids and e-mails) and the shift type the records refer to. No archive in this class is
/// re-keyed or otherwise adapted unless the test is about that adaptation (a manifest in another casing, an archive
/// made before UD-06).
///
/// UD06-01: the created NDJSON zip validates and imports as-is; every record type inserts, exact counts per type
/// UD06-02: the manifest is read in camelCase (as written), PascalCase and UPPERCASE, all fields intact
/// UD06-03: the created records import under a PascalCase manifest (the half UD06-02 does not cover)
/// UD06-04: the TimeOffRequest, Chore and OnDuty records carry the OWNER's e-mail (distinct owners)
/// UD06-05: every record type has exactly the keys, in the order, it had before (plus <c>userEmail</c> on the three)
/// UD06-06: the stored SHA-256 matches the zip on disk; entries, names, manifest text and CSV zip are unchanged
/// UD06-07: an archive made before UD-06 (no <c>userEmail</c> on the three types) keeps today's per-record outcome
/// UD06-08: importing the same archive twice into one desk inserts nothing the second time (exact duplicate outcomes)
/// UD06-09: a user missing from the target is reported and skipped (the three types now take part)
/// UD06-10: the e-mails are loaded with a fixed number of queries (no query per record)
/// UD06-11: a time-off request whose owner no longer exists is written with a null <c>userEmail</c> and fails alone
/// </summary>
public partial class ArchiveRoundTripTests : IDisposable
{
    private const int TestCompanyId = 1;
    private static readonly DateOnly Cutoff = new(2026, 6, 1);

    private const string AliceEmail = "alice@example.test";
    private const string BobEmail = "bob@example.test";
    private const string CarolEmail = "carol@example.test";

    /// <summary>What the importer reports for the archive <see cref="SeedAsync"/> makes: (Inserted, Skipped, Failed) per record type.</summary>
    private static readonly Dictionary<string, (int Inserted, int Skipped, int Failed)> FreshImport = new()
    {
        ["ShiftInstance"] = (2, 0, 0),
        ["ShiftAssignment"] = (3, 0, 0),
        ["SwapRequest"] = (2, 0, 0),
        ["TimeOffRequest"] = (3, 0, 0),
        ["Chore"] = (4, 0, 0),
        ["OnDuty"] = (2, 0, 0)
    };

    /// <summary>The keys of each record's <c>data</c> object, in the order the exporter writes them. <c>userEmail</c> is the UD-06 addition, <c>jobTypeKey</c> (last on ShiftInstance) the C21 one.</summary>
    private static readonly Dictionary<string, string[]> RecordKeys = new()
    {
        ["ShiftInstance"] = new[] { "id", "companyId", "shiftTypeKey", "workDate", "name", "staffingRequired", "updatedAt", "jobTypeKey" },
        ["ShiftAssignment"] = new[] { "id", "companyId", "shiftInstanceId", "userId", "userEmail", "traineeUserId", "traineeEmail", "createdAt" },
        ["SwapRequest"] = new[]
        {
            "id", "companyId", "fromAssignmentId", "toAssignmentId", "fromUserId", "toUserId", "status", "reason", "declineReason", "createdAt", "reviewedAt"
        },
        ["TimeOffRequest"] = new[] { "id", "companyId", "userId", "userEmail", "startDate", "endDate", "type", "reason", "status", "createdAt" },
        ["Chore"] = new[] { "id", "companyId", "userId", "userEmail", "date", "title", "notes", "createdBy", "createdAt", "canceledAt", "canceledBy" },
        ["OnDuty"] = new[] { "id", "userId", "userEmail", "date", "type", "notes", "createdBy", "createdAt", "canceledAt", "canceledBy" }
    };

    private static readonly string[] ManifestProperties =
    {
        "archiveId", "companyName", "companyId", "cutoffDate", "types", "createdAt", "createdBy", "rowCounts", "schemaVersion"
    };

    private readonly string _contentRoot;
    private readonly string _archivesFolder;
    private readonly SqliteConnection _sqliteConnection;
    private readonly AppDbContext _db;
    private readonly ArchiveService _service;
    private readonly QueryCounter _queries = new();
    private readonly List<IDisposable> _destinations = new();

    public ArchiveRoundTripTests()
    {
        _contentRoot = Path.Combine(Path.GetTempPath(), $"archive-roundtrip-test-{Guid.NewGuid():N}");
        _archivesFolder = Path.Combine(_contentRoot, "Archives");
        Directory.CreateDirectory(_contentRoot);

        _sqliteConnection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _sqliteConnection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqliteConnection).AddInterceptors(_queries).Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(x => x.GetCurrentTenantId()).Returns(TestCompanyId);

        var companyCache = new Mock<ICompanyCacheService>();
        companyCache.Setup(x => x.GetCompanyAsync(TestCompanyId))
            .ReturnsAsync(new Company { Id = TestCompanyId, Name = "Test Company" });

        var env = new Mock<IWebHostEnvironment>();
        env.Setup(e => e.ContentRootPath).Returns(_contentRoot);

        _service = new ArchiveService(
            _db,
            tenantResolver.Object,
            new Mock<IAuditLogService>().Object,
            env.Object,
            new Mock<ILogger<ArchiveService>>().Object,
            new Mock<IHttpContextAccessor>().Object,
            new ConfigurationBuilder().AddInMemoryCollection().Build(),
            companyCache.Object);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        foreach (var destination in _destinations)
        {
            destination.Dispose();
        }
        _db.Dispose();
        _sqliteConnection.Dispose();
        if (Directory.Exists(_contentRoot))
        {
            Directory.Delete(_contentRoot, recursive: true);
        }
    }

    /// <summary>Counts the SELECTs the source context runs, so a query per record shows.</summary>
    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public void Reset() => Count = 0;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count++;
            return base.ReaderExecuting(command, eventData, result);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Seeding: one archive with every exported type, several owners, all dated before Cutoff
    //   users      Alice (1), Bob (2), Carol (3)
    //   ShiftInstance 2, ShiftAssignment 3, SwapRequest 2, TimeOffRequest 3, Chore 4, OnDuty 2
    // ---------------------------------------------------------------------------------------------

    private async Task SeedAsync()
    {
        _db.Users.AddRange(
            new AppUser { Id = 1, CompanyId = TestCompanyId, Email = AliceEmail, DisplayName = "Alice" },
            new AppUser { Id = 2, CompanyId = TestCompanyId, Email = BobEmail, DisplayName = "Bob" },
            new AppUser { Id = 3, CompanyId = TestCompanyId, Email = CarolEmail, DisplayName = "Carol" });

        var morning = new ShiftType { Scope = ShiftScope.Molecule, Key = "MORNING", Name = "MORNING", MoleculeId = 1, JobTypeId = 1 };
        _db.ShiftTypes.Add(morning);
        await _db.SaveChangesAsync();

        var first = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = morning.Id, WorkDate = new DateOnly(2026, 1, 15), Name = "Morning 15 Jan", StaffingRequired = 2 };
        var second = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = morning.Id, WorkDate = new DateOnly(2026, 1, 16), Name = "Morning 16 Jan", StaffingRequired = 1 };
        _db.ShiftInstances.AddRange(first, second);
        await _db.SaveChangesAsync();

        var a1 = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = first.Id, UserId = 1, TraineeUserId = 2 };
        var a2 = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = first.Id, UserId = 2 };
        var a3 = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = second.Id, UserId = 3 };
        _db.ShiftAssignments.AddRange(a1, a2, a3);
        await _db.SaveChangesAsync();

        _db.SwapRequests.AddRange(
            new SwapRequest
            {
                CompanyId = TestCompanyId, FromAssignmentId = a1.Id, ToAssignmentId = a2.Id, FromUserId = 1, ToUserId = 2,
                Status = RequestStatus.Approved, Reason = "Swap 1", ReviewedAt = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Utc)
            },
            new SwapRequest
            {
                CompanyId = TestCompanyId, FromAssignmentId = a3.Id, ToAssignmentId = a1.Id, FromUserId = 3, ToUserId = 1,
                Status = RequestStatus.Declined, Reason = "Swap 2", DeclineReason = "No cover"
            });

        // Three time-off requests of two owners (Bob twice), distinct date ranges.
        _db.TimeOffRequests.AddRange(
            new TimeOffRequest { CompanyId = TestCompanyId, UserId = 2, StartDate = new DateOnly(2026, 1, 5), EndDate = new DateOnly(2026, 1, 6), Reason = "Bob flu", Status = RequestStatus.Approved },
            new TimeOffRequest { CompanyId = TestCompanyId, UserId = 3, StartDate = new DateOnly(2026, 2, 10), EndDate = new DateOnly(2026, 2, 12), Reason = "Carol trip", Status = RequestStatus.Pending },
            new TimeOffRequest { CompanyId = TestCompanyId, UserId = 2, StartDate = new DateOnly(2026, 3, 2), EndDate = new DateOnly(2026, 3, 2), Reason = "Bob dentist", Status = RequestStatus.Declined });

        // Four chores of three owners (Alice twice); one is cancelled.
        var created = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc);
        _db.Chores.AddRange(
            new Chore { CompanyId = TestCompanyId, UserId = 1, Date = new DateOnly(2026, 2, 1), Title = "Clean kitchen", Notes = "Use the blue cloth", CreatedBy = 1, CreatedAt = created },
            new Chore { CompanyId = TestCompanyId, UserId = 1, Date = new DateOnly(2026, 2, 2), Title = "Clean hall", CreatedBy = 1, CreatedAt = created },
            new Chore { CompanyId = TestCompanyId, UserId = 3, Date = new DateOnly(2026, 2, 3), Title = "Inventory", CreatedBy = 1, CreatedAt = created, CanceledAt = created.AddDays(1) },
            new Chore { CompanyId = TestCompanyId, UserId = 2, Date = new DateOnly(2026, 2, 4), Title = "Trash", CreatedBy = 1, CreatedAt = created });

        // Two on-duty rows of two owners, one of each type.
        _db.OnDuties.AddRange(
            new OnDuty { UserId = 2, Date = new DateOnly(2026, 3, 1), Type = OnDutyType.Hakam, Notes = "Bob duty", CreatedBy = 1 },
            new OnDuty { UserId = 1, Date = new DateOnly(2026, 3, 2), Type = OnDutyType.Lead, CreatedBy = 1 });

        await _db.SaveChangesAsync();
    }

    private async Task<ArchiveResult> CreateAsync()
    {
        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.All });
        result.Success.Should().BeTrue("archive creation must work; error was: {0}", result.Error);
        return result;
    }

    // ---------------------------------------------------------------------------------------------
    // The import side: a second database that holds the desk, its users and the shift type
    // ---------------------------------------------------------------------------------------------

    private sealed class Destination : IDisposable
    {
        private readonly SqliteConnection _connection;
        public AppDbContext Db { get; }
        public ImportService Service { get; }

        public Destination(bool withCarol = true)
        {
            _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
            _connection.Open();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
            Db.Database.EnsureCreated();

            // The company the archive was taken from (it belongs to molecule 1), the users its records refer to
            // (same ids and e-mails as at the source) and the shift type.
            Db.Companies.Add(new Company { Id = TestCompanyId, Name = "Test Company", MoleculeId = 1 });
            Db.Users.AddRange(
                new AppUser { Id = 1, CompanyId = TestCompanyId, Email = AliceEmail, DisplayName = "Alice" },
                new AppUser { Id = 2, CompanyId = TestCompanyId, Email = BobEmail, DisplayName = "Bob" });
            if (withCarol)
            {
                Db.Users.Add(new AppUser { Id = 3, CompanyId = TestCompanyId, Email = CarolEmail, DisplayName = "Carol" });
            }
            Db.ShiftTypes.Add(new ShiftType { Scope = ShiftScope.Molecule, Key = "MORNING", Name = "MORNING", MoleculeId = 1, JobTypeId = 1 });
            Db.SaveChanges();

            var tenantResolver = new Mock<ITenantResolver>();
            tenantResolver.Setup(x => x.GetCurrentTenantId()).Returns(TestCompanyId);
            var companyCache = new Mock<ICompanyCacheService>();
            companyCache.Setup(x => x.GetCompanyAsync(TestCompanyId))
                .ReturnsAsync(new Company { Id = TestCompanyId, Name = "Test Company" });

            Service = new ImportService(
                Db,
                tenantResolver.Object,
                new Mock<IAuditLogService>().Object,
                new Mock<ILogger<ImportService>>().Object,
                new Mock<IHttpContextAccessor>().Object,
                companyCache.Object);
        }

        public void Dispose()
        {
            Db.Dispose();
            _connection.Dispose();
        }
    }

    private Destination NewDestination(bool withCarol = true)
    {
        var destination = new Destination(withCarol);
        _destinations.Add(destination);
        return destination;
    }

    // ---------------------------------------------------------------------------------------------
    // Readers and zip rewriting, independent of the services under test
    // ---------------------------------------------------------------------------------------------

    private static string ReadEntryText(string zipPath, string entryName)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(entryName);
        entry.Should().NotBeNull($"{entryName} must be in {Path.GetFileName(zipPath)}");
        using var reader = new StreamReader(entry!.Open());
        return reader.ReadToEnd();
    }

    private static List<(string Type, JsonObject Data)> Records(string ndjson)
    {
        return ndjson.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonNode.Parse(line)!.AsObject())
            .Select(record => (record["type"]!.GetValue<string>(), record["data"]!.AsObject()))
            .ToList();
    }

    private static List<(string Type, JsonObject Data)> RecordsOf(string zipPath) => Records(ReadEntryText(zipPath, "data.ndjson"));

    private static string Sha256OfFileOnDisk(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>Copies the zip's two entries into a new zip, replacing the manifest and/or the data text.</summary>
    private string RewriteZip(string sourceZip, string name, Func<string, string>? manifest = null, Func<string, string>? data = null)
    {
        var manifestText = ReadEntryText(sourceZip, "manifest.json");
        var dataText = ReadEntryText(sourceZip, "data.ndjson");
        var target = Path.Combine(_contentRoot, name + ".zip");
        using (var zip = ZipFile.Open(target, ZipArchiveMode.Create))
        {
            foreach (var (entryName, text) in new[]
                     {
                         ("manifest.json", manifest == null ? manifestText : manifest(manifestText)),
                         ("data.ndjson", data == null ? dataText : data(dataText))
                     })
            {
                using var writer = new StreamWriter(zip.CreateEntry(entryName).Open());
                writer.Write(text);
            }
        }
        return target;
    }

    /// <summary>The manifest with its top-level property names in another casing (the values are untouched).</summary>
    private static string ManifestInCasing(string manifestJson, string casing)
    {
        var source = JsonNode.Parse(manifestJson)!.AsObject();
        var target = new JsonObject();
        foreach (var property in source)
        {
            var name = casing switch
            {
                "PascalCase" => char.ToUpperInvariant(property.Key[0]) + property.Key[1..],
                "UPPERCASE" => property.Key.ToUpperInvariant(),
                _ => throw new ArgumentOutOfRangeException(nameof(casing), casing, null)
            };
            target[name] = property.Value?.DeepClone();
        }
        return target.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The records as an archive made before UD-06 has them: no <c>userEmail</c> on TimeOffRequest, Chore and OnDuty.</summary>
    private static string WithoutUserEmailOnTheThreeTypes(string ndjson)
    {
        var lines = ndjson.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var record = JsonNode.Parse(line)!.AsObject();
            if (record["type"]!.GetValue<string>() is "TimeOffRequest" or "Chore" or "OnDuty")
            {
                record["data"]!.AsObject().Remove("userEmail");
            }
            return record.ToJsonString();
        });
        return string.Join("\n", lines) + "\n";
    }

    private static void AssertValid(ImportValidationResult validation, string label)
    {
        validation.IsValid.Should().BeTrue($"{label}: {string.Join("; ", validation.Errors)}");
        validation.Errors.Should().BeEmpty(label);
        validation.CompanyMatch.Should().BeTrue(label);
        validation.MissingUsers.Should().BeEmpty(label);
        validation.MissingShiftTypeKeys.Should().BeEmpty(label);
        validation.Warnings.Should().BeEmpty(label);
    }

    /// <summary>The per-type outcome the importer reports, exactly: no other type, and Total = Inserted + Skipped + Failed.</summary>
    private static void AssertOutcomes(ImportResult import, Dictionary<string, (int Inserted, int Skipped, int Failed)> expected, string label)
    {
        import.Success.Should().BeTrue($"{label}: {import.Error}");
        import.Stats.Keys.Should().BeEquivalentTo(expected.Keys, $"{label}: the record types reported");
        foreach (var (type, outcome) in expected)
        {
            var stats = import.Stats[type];
            (stats.Total, stats.Inserted, stats.Skipped, stats.Failed)
                .Should().Be((outcome.Inserted + outcome.Skipped + outcome.Failed, outcome.Inserted, outcome.Skipped, outcome.Failed),
                    $"{label}: {type} (Total, Inserted, Skipped, Failed)");
        }
    }

    private static async Task AssertEveryRecordIsInTheTargetAsync(AppDbContext db, string label)
    {
        (await db.ShiftInstances.AsNoTracking().OrderBy(s => s.WorkDate).Select(s => new { s.WorkDate, s.Name, s.StaffingRequired }).ToListAsync())
            .Should().BeEquivalentTo(new[]
            {
                new { WorkDate = new DateOnly(2026, 1, 15), Name = "Morning 15 Jan", StaffingRequired = 2 },
                new { WorkDate = new DateOnly(2026, 1, 16), Name = "Morning 16 Jan", StaffingRequired = 1 }
            }, o => o.WithStrictOrdering(), $"{label}: shift instances");

        (await db.ShiftAssignments.AsNoTracking().CountAsync()).Should().Be(3, $"{label}: shift assignments");
        (await db.SwapRequests.AsNoTracking().OrderBy(s => s.Reason).Select(s => new { s.Reason, s.Status, s.DeclineReason }).ToListAsync())
            .Should().BeEquivalentTo(new[]
            {
                new { Reason = (string?)"Swap 1", Status = RequestStatus.Approved, DeclineReason = (string?)null },
                new { Reason = (string?)"Swap 2", Status = RequestStatus.Declined, DeclineReason = (string?)"No cover" }
            }, o => o.WithStrictOrdering(), $"{label}: swap requests");

        // Each record lands on its OWNER (resolved by e-mail), with the dates, reason and status it had.
        (await db.TimeOffRequests.AsNoTracking().OrderBy(t => t.StartDate).Select(t => new { t.UserId, t.StartDate, t.EndDate, t.Reason, t.Status, t.CompanyId }).ToListAsync())
            .Should().BeEquivalentTo(new[]
            {
                new { UserId = 2, StartDate = new DateOnly(2026, 1, 5), EndDate = new DateOnly(2026, 1, 6), Reason = (string?)"Bob flu", Status = RequestStatus.Approved, CompanyId = TestCompanyId },
                new { UserId = 3, StartDate = new DateOnly(2026, 2, 10), EndDate = new DateOnly(2026, 2, 12), Reason = (string?)"Carol trip", Status = RequestStatus.Pending, CompanyId = TestCompanyId },
                new { UserId = 2, StartDate = new DateOnly(2026, 3, 2), EndDate = new DateOnly(2026, 3, 2), Reason = (string?)"Bob dentist", Status = RequestStatus.Declined, CompanyId = TestCompanyId }
            }, o => o.WithStrictOrdering(), $"{label}: time-off requests");

        (await db.Chores.AsNoTracking().OrderBy(c => c.Date).Select(c => new { c.UserId, c.Date, c.Title, Cancelled = c.CanceledAt != null, c.CompanyId, c.MoleculeId }).ToListAsync())
            .Should().BeEquivalentTo(new[]
            {
                new { UserId = 1, Date = new DateOnly(2026, 2, 1), Title = "Clean kitchen", Cancelled = false, CompanyId = TestCompanyId, MoleculeId = (int?)1 },
                new { UserId = 1, Date = new DateOnly(2026, 2, 2), Title = "Clean hall", Cancelled = false, CompanyId = TestCompanyId, MoleculeId = (int?)1 },
                new { UserId = 3, Date = new DateOnly(2026, 2, 3), Title = "Inventory", Cancelled = true, CompanyId = TestCompanyId, MoleculeId = (int?)1 },
                new { UserId = 2, Date = new DateOnly(2026, 2, 4), Title = "Trash", Cancelled = false, CompanyId = TestCompanyId, MoleculeId = (int?)1 }
            }, o => o.WithStrictOrdering(), $"{label}: chores");

        (await db.OnDuties.AsNoTracking().OrderBy(d => d.Date).Select(d => new { d.UserId, d.Date, d.Type, d.Notes }).ToListAsync())
            .Should().BeEquivalentTo(new[]
            {
                new { UserId = 2, Date = new DateOnly(2026, 3, 1), Type = OnDutyType.Hakam, Notes = (string?)"Bob duty" },
                new { UserId = 1, Date = new DateOnly(2026, 3, 2), Type = OnDutyType.Lead, Notes = (string?)null }
            }, o => o.WithStrictOrdering(), $"{label}: on-duty rows");
    }

    // ---------------------------------------------------------------------------------------------
    // Tests
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// UD06-01 (req 4): the NDJSON zip <c>CreateArchiveAsync</c> wrote validates and imports AS CREATED (no re-keying,
    /// no editing) into a target where the referenced users exist. Every record type inserts, with exact counts, and
    /// each record lands on the right owner with its values.
    /// </summary>
    [Fact]
    public async Task UD06_01_CreatedArchive_ValidatesAndImportsEveryRecordType_AsCreated()
    {
        await SeedAsync();
        var result = await CreateAsync();
        var target = NewDestination();

        var validation = await target.Service.ValidateArchiveAsync(result.NdjsonZipPath);

        AssertValid(validation, "created archive");
        validation.Metadata.Should().NotBeNull();
        validation.Metadata!.CompanyId.Should().Be(TestCompanyId, "the camelCase manifest the app writes is read");
        validation.Metadata.CompanyName.Should().Be("Test Company");
        validation.ArchiveCompanyName.Should().Be("Test Company");

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = result.NdjsonZipPath });

        AssertOutcomes(import, FreshImport, "created archive");
        await AssertEveryRecordIsInTheTargetAsync(target.Db, "created archive");
    }

    /// <summary>
    /// UD06-02 (req 1): <c>manifest.json</c> is read case-insensitively. The camelCase manifest the app writes (and
    /// the archives already on site have), a PascalCase one and an UPPERCASE one all validate, and every field is
    /// read as written.
    /// </summary>
    [Theory]
    [InlineData("camelCase")]
    [InlineData("PascalCase")]
    [InlineData("UPPERCASE")]
    public async Task UD06_02_Manifest_IsReadCaseInsensitively(string casing)
    {
        await SeedAsync();
        var result = await CreateAsync();
        var zip = casing == "camelCase"
            ? result.NdjsonZipPath
            : RewriteZip(result.NdjsonZipPath, "ud06-02-" + casing, manifest: m => ManifestInCasing(m, casing));
        if (casing == "camelCase")
        {
            ReadEntryText(zip, "manifest.json").Should().Contain("\"companyId\"", "the manifest the app writes is camelCase");
        }

        var validation = await NewDestination().Service.ValidateArchiveAsync(zip);

        validation.IsValid.Should().BeTrue($"{casing}: {string.Join("; ", validation.Errors)}");
        validation.CompanyMatch.Should().BeTrue(casing);
        validation.Metadata.Should().NotBeNull(casing);
        var metadata = validation.Metadata!;
        metadata.CompanyId.Should().Be(TestCompanyId, casing);
        metadata.CompanyName.Should().Be("Test Company", casing);
        metadata.CutoffDate.Should().Be(Cutoff, casing);
        metadata.Types.Should().Be(ArchiveDataTypes.All, casing);
        metadata.CreatedBy.Should().Be(result.Metadata.CreatedBy, casing);
        metadata.CreatedAt.Should().Be(result.Metadata.CreatedAt, casing);
        metadata.SchemaVersion.Should().Be(1, casing);
        metadata.RowCounts.Should().BeEquivalentTo(result.Metadata.RowCounts, $"{casing}: the counts the manifest records (dictionary keys keep their case)");
    }

    /// <summary>
    /// UD06-03 (req 2): the other half. The created records import under a PascalCase manifest (a casing the
    /// importer read before UD-06 too), so what this test isolates is <c>userEmail</c>: on the three types it was
    /// missing, and every TimeOffRequest, Chore and OnDuty record failed.
    /// </summary>
    [Fact]
    public async Task UD06_03_CreatedRecords_ImportEveryType_UnderAPascalCaseManifest()
    {
        await SeedAsync();
        var result = await CreateAsync();
        var zip = RewriteZip(result.NdjsonZipPath, "ud06-03", manifest: m => ManifestInCasing(m, "PascalCase"));
        var target = NewDestination();

        AssertValid(await target.Service.ValidateArchiveAsync(zip), "PascalCase manifest");
        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip });

        AssertOutcomes(import, FreshImport, "PascalCase manifest");
        await AssertEveryRecordIsInTheTargetAsync(target.Db, "PascalCase manifest");
    }

    /// <summary>
    /// UD06-04 (req 2): the TimeOffRequest, Chore and OnDuty records carry the e-mail of the user who owns them (the
    /// related user's <c>Email</c>, as ShiftAssignment does), for several different owners; ShiftAssignment keeps its
    /// own.
    /// </summary>
    [Fact]
    public async Task UD06_04_TimeOffChoreAndOnDutyRecords_CarryTheOwnersEmail()
    {
        await SeedAsync();
        var result = await CreateAsync();
        var records = RecordsOf(result.NdjsonZipPath);

        string[] Emails(string type) => records.Where(r => r.Type == type).Select(r => r.Data["userEmail"]?.GetValue<string>() ?? "<missing>").ToArray();
        string[] Owners(string type) => records.Where(r => r.Type == type).Select(r => r.Data["userId"]!.GetValue<int>() switch { 1 => AliceEmail, 2 => BobEmail, 3 => CarolEmail, var id => $"<user {id}>" }).ToArray();

        // Time-off is exported in start-date order, chores and on-duty in date order.
        Emails("TimeOffRequest").Should().Equal(BobEmail, CarolEmail, BobEmail);
        Emails("Chore").Should().Equal(AliceEmail, AliceEmail, CarolEmail, BobEmail);
        Emails("OnDuty").Should().Equal(BobEmail, AliceEmail);
        foreach (var type in new[] { "TimeOffRequest", "Chore", "OnDuty", "ShiftAssignment" })
        {
            Emails(type).Should().Equal(Owners(type), $"{type}: userEmail is the e-mail of userId");
        }
        records.Where(r => r.Type == "ShiftAssignment").Select(r => r.Data["traineeEmail"]?.GetValue<string>()).Should().Contain(BobEmail, "ShiftAssignment keeps its trainee e-mail");
    }

    /// <summary>
    /// UD06-05 (req 2, nothing else changes): each record type has exactly the keys, in the order, the exporter wrote
    /// before (camelCase, same serializer options); the only difference is <c>userEmail</c> right after <c>userId</c>
    /// on TimeOffRequest, Chore and OnDuty, where ShiftAssignment has it.
    /// </summary>
    [Fact]
    public async Task UD06_05_EveryRecordType_HasExactlyItsKeysInOrder_PlusUserEmailOnTheThree()
    {
        await SeedAsync();
        var result = await CreateAsync();
        var records = RecordsOf(result.NdjsonZipPath);

        records.Select(r => r.Type).Distinct().Should().Equal("ShiftInstance", "ShiftAssignment", "SwapRequest", "TimeOffRequest", "Chore", "OnDuty");
        foreach (var (type, keys) in RecordKeys)
        {
            var ofType = records.Where(r => r.Type == type).ToList();
            ofType.Should().NotBeEmpty(type);
            foreach (var (_, data) in ofType)
            {
                data.Select(p => p.Key).Should().Equal(keys, $"{type}: the keys of a record, in order");
            }
        }
    }

    /// <summary>
    /// UD06-06 (req 2): the stored SHA-256 is the hash of the finished zip on disk; the zips keep their names (UTC
    /// creation time), the NDJSON zip its two entries, the manifest its camelCase indented text and property order; the
    /// CSV zip keeps its entries and holds no e-mail (it never did: E-06).
    /// </summary>
    [Fact]
    public async Task UD06_06_HashStillMatchesTheZip_AndNamesManifestAndCsvZipAreUnchanged()
    {
        await SeedAsync();
        var result = await CreateAsync();

        result.Sha256Hash.Should().Be(Sha256OfFileOnDisk(result.NdjsonZipPath));
        result.NdjsonZipSizeBytes.Should().Be(new FileInfo(result.NdjsonZipPath).Length);
        result.CsvZipSizeBytes.Should().Be(new FileInfo(result.CsvZipPath).Length);

        var stamp = result.Metadata.CreatedAt.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        result.NdjsonZipFileName.Should().Be($"archive_import_{TestCompanyId}_{stamp}.zip");
        result.CsvZipFileName.Should().Be($"archive_csv_{TestCompanyId}_{stamp}.zip");
        Path.GetDirectoryName(result.NdjsonZipPath).Should().Be(_archivesFolder);

        using (var zip = ZipFile.OpenRead(result.NdjsonZipPath))
        {
            zip.Entries.Select(e => e.FullName).Should().Equal("manifest.json", "data.ndjson");
        }

        var manifest = ReadEntryText(result.NdjsonZipPath, "manifest.json").Replace("\r\n", "\n");
        manifest.Should().StartWith("{\n  \"archiveId\": 0,\n  \"companyName\": \"Test Company\",\n  \"companyId\": 1,", "the manifest is still camelCase and indented");
        JsonNode.Parse(manifest)!.AsObject().Select(p => p.Key).Should().Equal(ManifestProperties);

        using var csv = ZipFile.OpenRead(result.CsvZipPath);
        csv.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).Should().Equal(
            "README.txt", "csv/chores.csv", "csv/onduty.csv", "csv/shift_assignments.csv", "csv/shift_instances.csv",
            "csv/swap_requests.csv", "csv/timeoff_requests.csv", "csv/users_lookup.csv");
        foreach (var entry in csv.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = reader.ReadToEnd();
            text.Should().NotContain("@", $"{entry.FullName}: the CSV zip holds no e-mail address");
        }
    }

    /// <summary>
    /// UD06-07 (req 3): an archive made before UD-06 has no <c>userEmail</c> on TimeOffRequest, Chore and OnDuty. It
    /// still validates, imports what it can, and every one of those records is reported Failed, exactly as before
    /// (the missing property throws inside the record's own try/catch, which counts it Failed and goes on): not
    /// dropped, not Skipped (also with SkipMissingUsers), and the other types import. The PascalCase manifest case
    /// is the one the importer read before UD-06 too, so it pins that the outcome is unchanged; the camelCase case is
    /// the archives already on site.
    /// </summary>
    [Theory]
    [InlineData("PascalCase", false)]
    [InlineData("PascalCase", true)]
    [InlineData("camelCase", false)]
    [InlineData("camelCase", true)]
    public async Task UD06_07_ArchiveWithoutUserEmail_KeepsTodaysPerRecordOutcome(string casing, bool skipMissingUsers)
    {
        await SeedAsync();
        var result = await CreateAsync();
        var zip = RewriteZip(result.NdjsonZipPath, $"ud06-07-{casing}",
            manifest: casing == "camelCase" ? null : m => ManifestInCasing(m, casing),
            data: WithoutUserEmailOnTheThreeTypes);
        RecordsOf(zip).Where(r => r.Type is "TimeOffRequest" or "Chore" or "OnDuty").Should().OnlyContain(r => !r.Data.ContainsKey("userEmail"));
        var target = NewDestination();
        var label = $"{casing}, SkipMissingUsers={skipMissingUsers}";

        AssertValid(await target.Service.ValidateArchiveAsync(zip), label);
        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip, SkipMissingUsers = skipMissingUsers });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (2, 0, 0),
            ["ShiftAssignment"] = (3, 0, 0),
            ["SwapRequest"] = (2, 0, 0),
            ["TimeOffRequest"] = (0, 0, 3),
            ["Chore"] = (0, 0, 4),
            ["OnDuty"] = (0, 0, 2)
        }, label);
        target.Db.TimeOffRequests.Count().Should().Be(0, label);
        target.Db.Chores.Count().Should().Be(0, label);
        target.Db.OnDuties.Count().Should().Be(0, label);
        target.Db.ShiftAssignments.Count().Should().Be(3, label);
    }

    /// <summary>
    /// UD06-08 (req 4): importing the archive a second time into the SAME desk creates nothing twice. The outcome is
    /// what the importer defines for a duplicate: a ShiftInstance, TimeOffRequest, Chore or OnDuty that already exists
    /// is Skipped (SkipDuplicates), and because a skipped ShiftInstance is not mapped to a new id, the ShiftAssignments
    /// and SwapRequests that refer to it are Failed. This pins today's importer behaviour for duplicates; it is not a
    /// requirement. The counts in the database stay what the first import made them.
    /// </summary>
    [Fact]
    public async Task UD06_08_ImportingTheSameArchiveTwice_InsertsNothingTheSecondTime()
    {
        await SeedAsync();
        var result = await CreateAsync();
        var target = NewDestination();
        AssertOutcomes(await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = result.NdjsonZipPath }), FreshImport, "first import");

        var second = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = result.NdjsonZipPath });

        AssertOutcomes(second, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (0, 2, 0),
            ["ShiftAssignment"] = (0, 0, 3),
            ["SwapRequest"] = (0, 0, 2),
            ["TimeOffRequest"] = (0, 3, 0),
            ["Chore"] = (0, 4, 0),
            ["OnDuty"] = (0, 2, 0)
        }, "second import");
        await AssertEveryRecordIsInTheTargetAsync(target.Db, "after the second import");
    }

    /// <summary>
    /// UD06-09 (req 2/3): with <c>userEmail</c> on the three types, a user who is missing from the target is detected
    /// by the validation and the import follows <c>SkipMissingUsers</c> for those types too: without it the import is
    /// refused, with it the missing user's records are Skipped and everyone else's import.
    /// </summary>
    [Fact]
    public async Task UD06_09_AUserMissingFromTheTarget_IsReported_AndHerRecordsAreSkipped()
    {
        await SeedAsync();
        var result = await CreateAsync();
        var target = NewDestination(withCarol: false);

        var validation = await target.Service.ValidateArchiveAsync(result.NdjsonZipPath);

        validation.IsValid.Should().BeTrue(string.Join("; ", validation.Errors));
        validation.MissingUsers.Should().Equal(CarolEmail);
        validation.Warnings.Should().ContainSingle().Which.Should().Contain(CarolEmail);

        var refused = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = result.NdjsonZipPath });
        refused.Success.Should().BeFalse();
        refused.Error.Should().Contain("1 user(s) are missing");
        target.Db.ShiftInstances.Count().Should().Be(0, "a refused import writes nothing");

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = result.NdjsonZipPath, SkipMissingUsers = true });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (2, 0, 0),
            ["ShiftAssignment"] = (2, 1, 0),   // Carol's assignment is skipped
            ["SwapRequest"] = (1, 0, 1),       // Carol's swap refers to her skipped assignment
            ["TimeOffRequest"] = (2, 1, 0),    // Carol's time-off is skipped
            ["Chore"] = (3, 1, 0),             // Carol's chore is skipped
            ["OnDuty"] = (2, 0, 0)
        }, "SkipMissingUsers");
        target.Db.TimeOffRequests.Select(t => t.UserId).ToList().Should().OnlyContain(id => id != 3);
        target.Db.Chores.Select(c => c.UserId).ToList().Should().OnlyContain(id => id != 3);
    }

    /// <summary>
    /// UD06-10 (req 2, no N+1): the e-mails are loaded with a fixed number of queries. The number of SELECTs
    /// <c>CreateArchiveAsync</c> runs does not change when the archive holds ten times as many time-off, chore and
    /// on-duty rows.
    /// </summary>
    [Fact]
    public async Task UD06_10_TheEmailsAreLoadedWithAFixedNumberOfQueries()
    {
        await SeedAsync();
        _queries.Reset();
        var small = await CreateAsync();
        var smallQueries = _queries.Count;
        smallQueries.Should().BeGreaterThan(0, "the counter sees the archive's queries");
        RecordsOf(small.NdjsonZipPath).Count(r => r.Type is "TimeOffRequest" or "Chore" or "OnDuty").Should().Be(9);

        // The same files may be written again once the first archive is gone.
        File.Delete(small.NdjsonZipPath);
        File.Delete(small.CsvZipPath);
        for (var i = 0; i < 30; i++)
        {
            _db.TimeOffRequests.Add(new TimeOffRequest { CompanyId = TestCompanyId, UserId = 1 + i % 3, StartDate = new DateOnly(2026, 4, 1).AddDays(i), EndDate = new DateOnly(2026, 4, 1).AddDays(i), Reason = "More " + i, Status = RequestStatus.Approved });
            _db.Chores.Add(new Chore { CompanyId = TestCompanyId, UserId = 1 + i % 3, Date = new DateOnly(2026, 4, 1).AddDays(i), Title = "More " + i, CreatedBy = 1, CreatedAt = new DateTime(2026, 4, 1, 8, 0, 0, DateTimeKind.Utc) });
            _db.OnDuties.Add(new OnDuty { UserId = 1 + i % 3, Date = new DateOnly(2026, 4, 1).AddDays(i), Type = OnDutyType.Hakam, CreatedBy = 1 });
        }
        await _db.SaveChangesAsync();

        _queries.Reset();
        var large = await CreateAsync();

        RecordsOf(large.NdjsonZipPath).Count(r => r.Type is "TimeOffRequest" or "Chore" or "OnDuty").Should().Be(99);
        _queries.Count.Should().Be(smallQueries, "no query is run per record");
        RecordsOf(large.NdjsonZipPath).Count(r => r.Type is "TimeOffRequest" or "Chore" or "OnDuty" && r.Data["userEmail"] == null)
            .Should().Be(0, "every record of the larger archive has its owner's e-mail");
    }

    /// <summary>
    /// UD06-11: a time-off request whose owner is not a user any more is still written, with <c>userEmail</c> present
    /// and null (the way ShiftAssignment writes a user that cannot be resolved; it was exported before UD-06 and is not
    /// dropped now), and fails on its own at import (Failed) without touching the other records. (Chore and OnDuty
    /// records are read with an inner join to their user, so one without a user was never exported; that is not
    /// changed.)
    /// </summary>
    [Fact]
    public async Task UD06_11_ATimeOffRequestWhoseOwnerNoLongerExists_IsWrittenWithANullEmail_AndFailsAlone()
    {
        await SeedAsync();
        _db.TimeOffRequests.Add(new TimeOffRequest { CompanyId = TestCompanyId, UserId = 99, StartDate = new DateOnly(2026, 4, 1), EndDate = new DateOnly(2026, 4, 2), Reason = "Gone", Status = RequestStatus.Approved });
        await _db.SaveChangesAsync();
        var result = await CreateAsync();

        var orphans = RecordsOf(result.NdjsonZipPath).Where(r => r.Data["userId"]?.GetValue<int>() == 99).ToList();
        orphans.Select(r => r.Type).Should().Equal("TimeOffRequest");
        orphans.Single().Data.ContainsKey("userEmail").Should().BeTrue("the key is there");
        orphans.Single().Data["userEmail"].Should().BeNull("with a null value");

        var target = NewDestination();
        AssertValid(await target.Service.ValidateArchiveAsync(result.NdjsonZipPath), "orphan owner");
        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = result.NdjsonZipPath });

        AssertOutcomes(import, new Dictionary<string, (int Inserted, int Skipped, int Failed)>
        {
            ["ShiftInstance"] = (2, 0, 0),
            ["ShiftAssignment"] = (3, 0, 0),
            ["SwapRequest"] = (2, 0, 0),
            ["TimeOffRequest"] = (3, 0, 1),
            ["Chore"] = (4, 0, 0),
            ["OnDuty"] = (2, 0, 0)
        }, "orphan owner");
    }
}
