using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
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
/// UD-03 (open-items C9, owner-approved 2026-12-10): the <c>manifest.json</c> inside the re-importable zip carries
/// the same <c>rowCounts</c> the audit row records.
///
/// <see cref="ArchiveService.CreateArchiveAsync"/> used to assign <c>metadata.RowCounts = data.Counts</c> only AFTER
/// both zips had been written, so every <c>manifest.json</c> said <c>"rowCounts": {}</c> while the audit row
/// (serialized afterwards) held the real counts. The counts are now set before either zip is generated.
///
/// Nothing else in the archive may change: the other manifest fields and their order, the zip entries, the CSV zip
/// README, the file names and the hash over the finished zip are pinned here too. Real SQLite and real files in a
/// private temp folder (no mocked filesystem, no in-memory EF provider), like <see cref="ArchiveServiceZipHashTests"/>.
///
/// UD03-01: manifest rowCounts equal <c>result.Metadata.RowCounts</c> and the audit row's, non-zero for seeded types
/// UD03-02: manifest rowCounts equal the seeded counts and the record counts in <c>data.ndjson</c>
/// UD03-03: only the selected types appear (types = Chores)
/// UD03-04: empty company: every selected type listed with 0, equal to the audit row
/// UD03-05: the stored SHA-256 still matches the zip on disk; every other manifest field is unchanged
/// UD03-06: the CSV zip README is unchanged (it never printed counts)
/// UD03-07: the created archive is validated and imported exactly like its pre-fix shape (empty rowCounts): the same
///          validation result apart from the counts themselves, the same import result, every record imported
/// UD03-08: the import validates and imports the created zip, a copy with an empty rowCounts (archives made before
///          UD-03) and a copy with no rowCounts property, and imports the same records each time
/// UD03-09: the import reads the created zip's own rowCounts unchanged and imports the same records as its pre-fix shape
///
/// Import (open-items C16, fixed by UD-06, owner-approved 2026-12-11): the app re-imports the archives it creates (the
/// manifest is read case-insensitively and every record type carries the owner's e-mail), so UD03-07 to UD03-09 read
/// the zip exactly as <see cref="ArchiveService.CreateArchiveAsync"/> wrote it. Their comparison zips differ from it
/// only in <c>rowCounts</c>. The round trip itself is pinned in <see cref="ArchiveRoundTripTests"/>.
/// </summary>
public class ArchiveManifestRowCountsTests : IDisposable
{
    private const int TestCompanyId = 1;
    private static readonly DateOnly Cutoff = new(2026, 6, 1);

    /// <summary>The rows <see cref="SeedAsync"/> creates, per <c>rowCounts</c> key. Every value differs, so a swapped key shows.</summary>
    private static readonly Dictionary<string, int> SeededCounts = new()
    {
        ["ShiftInstances"] = 2,
        ["ShiftAssignments"] = 3,
        ["SwapRequests"] = 4,
        ["TimeOffRequests"] = 5,
        ["OfflineShifts"] = 1,
        ["Chores"] = 6,
        ["OnDuty"] = 7
    };

    /// <summary>The manifest's property order (declaration order of <see cref="ArchiveMetadata"/>, camelCase).</summary>
    private static readonly string[] ManifestProperties =
    {
        "archiveId", "companyName", "companyId", "cutoffDate", "types", "createdAt", "createdBy", "rowCounts", "schemaVersion"
    };

    private readonly string _contentRoot;
    private readonly SqliteConnection _sqliteConnection;
    private readonly AppDbContext _db;
    private readonly ArchiveService _service;
    private readonly List<IDisposable> _destinations = new();
    private string? _auditDetails;
    private int _auditCalls;

    public ArchiveManifestRowCountsTests()
    {
        _contentRoot = Path.Combine(Path.GetTempPath(), $"archive-rowcounts-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_contentRoot);

        _sqliteConnection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _sqliteConnection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqliteConnection).Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(x => x.GetCurrentTenantId()).Returns(TestCompanyId);

        var companyCache = new Mock<ICompanyCacheService>();
        companyCache.Setup(x => x.GetCompanyAsync(TestCompanyId))
            .ReturnsAsync(new Company { Id = TestCompanyId, Name = "Test Company" });

        var env = new Mock<IWebHostEnvironment>();
        env.Setup(e => e.ContentRootPath).Returns(_contentRoot);

        // The audit row is what the archive history reads back: capture the details string it is written with.
        var audit = new Mock<IAuditLogService>();
        audit.Setup(a => a.LogUserActionAsync(It.IsAny<int>(), "ArchiveCreated", "DataArchive", null, It.IsAny<string>(), It.IsAny<string?>()))
            .Callback<int, string, string, int?, string, string?>((_, _, _, _, _, details) =>
            {
                _auditCalls++;
                _auditDetails = details;
            })
            .Returns(Task.CompletedTask);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

        _service = new ArchiveService(
            _db,
            tenantResolver.Object,
            audit.Object,
            env.Object,
            new Mock<ILogger<ArchiveService>>().Object,
            new Mock<IHttpContextAccessor>().Object,
            configuration,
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

    // ---------------------------------------------------------------------------------------------
    // Seeding: SeededCounts rows, all dated before Cutoff
    // ---------------------------------------------------------------------------------------------

    private async Task SeedAsync()
    {
        _db.Users.AddRange(
            new AppUser { Id = 1, CompanyId = TestCompanyId, Email = "alice@example.test", DisplayName = "Alice" },
            new AppUser { Id = 2, CompanyId = TestCompanyId, Email = "bob@example.test", DisplayName = "Bob" });

        var morning = new ShiftType { Scope = ShiftScope.Molecule, Key = "MORNING", Name = "MORNING", MoleculeId = 1, JobTypeId = 1 };
        var offline = new ShiftType { Scope = ShiftScope.Molecule, Key = ShiftType.KEY_OFFLINE, Name = "OFFLINE", MoleculeId = 1, JobTypeId = 1 };
        _db.ShiftTypes.AddRange(morning, offline);
        await _db.SaveChangesAsync();

        var first = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = morning.Id, WorkDate = new DateOnly(2026, 1, 15), Name = "Morning 15 Jan", StaffingRequired = 2 };
        var second = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = morning.Id, WorkDate = new DateOnly(2026, 1, 16), Name = "Morning 16 Jan", StaffingRequired = 1 };
        // OFFLINE instances are not exported as records: they are only counted (they are auto-cleaned with time-off).
        var offlineInstance = new ShiftInstance { CompanyId = TestCompanyId, ShiftTypeId = offline.Id, WorkDate = new DateOnly(2026, 1, 20), Name = "Offline 20 Jan", StaffingRequired = 0 };
        _db.ShiftInstances.AddRange(first, second, offlineInstance);
        await _db.SaveChangesAsync();

        var a1 = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = first.Id, UserId = 1, TraineeUserId = 2 };
        var a2 = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = first.Id, UserId = 2 };
        var a3 = new ShiftAssignment { CompanyId = TestCompanyId, ShiftInstanceId = second.Id, UserId = 1 };
        _db.ShiftAssignments.AddRange(a1, a2, a3);
        await _db.SaveChangesAsync();

        // Four swap requests with distinct (from assignment, status) pairs, so the importer keeps every one.
        _db.SwapRequests.AddRange(
            new SwapRequest { CompanyId = TestCompanyId, FromAssignmentId = a1.Id, ToAssignmentId = a2.Id, FromUserId = 1, ToUserId = 2, Status = RequestStatus.Approved, Reason = "Swap 1" },
            new SwapRequest { CompanyId = TestCompanyId, FromAssignmentId = a2.Id, ToAssignmentId = a1.Id, FromUserId = 2, ToUserId = 1, Status = RequestStatus.Approved, Reason = "Swap 2" },
            new SwapRequest { CompanyId = TestCompanyId, FromAssignmentId = a3.Id, ToAssignmentId = a1.Id, FromUserId = 1, ToUserId = 1, Status = RequestStatus.Approved, Reason = "Swap 3" },
            new SwapRequest { CompanyId = TestCompanyId, FromAssignmentId = a1.Id, ToAssignmentId = a3.Id, FromUserId = 1, ToUserId = 1, Status = RequestStatus.Declined, Reason = "Swap 4" });

        for (var i = 0; i < 5; i++)
        {
            _db.TimeOffRequests.Add(new TimeOffRequest
            {
                CompanyId = TestCompanyId,
                UserId = 1,
                StartDate = new DateOnly(2026, 1, 1).AddDays(i * 3),
                EndDate = new DateOnly(2026, 1, 2).AddDays(i * 3),
                Reason = "Time off " + i,
                Status = RequestStatus.Approved
            });
        }

        for (var i = 0; i < 6; i++)
        {
            _db.Chores.Add(new Chore
            {
                CompanyId = TestCompanyId,
                UserId = 1,
                Date = new DateOnly(2026, 2, 1).AddDays(i),
                Title = "Chore " + i,
                Notes = "Notes " + i,
                CreatedBy = 1,
                CreatedAt = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc)
            });
        }

        for (var i = 0; i < 7; i++)
        {
            _db.OnDuties.Add(new OnDuty
            {
                UserId = 1,
                Date = new DateOnly(2026, 3, 1).AddDays(i),
                Type = OnDutyType.Hakam,
                Notes = "On duty " + i,
                CreatedBy = 1
            });
        }

        await _db.SaveChangesAsync();
    }

    private async Task<ArchiveResult> CreateAsync(ArchiveDataTypes types)
    {
        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = types });
        result.Success.Should().BeTrue("archive creation must work; error was: {0}", result.Error);
        _auditCalls.Should().Be(1, "one archive writes one audit row");
        _auditDetails.Should().NotBeNullOrEmpty("the audit row carries the metadata JSON");
        return result;
    }

    // ---------------------------------------------------------------------------------------------
    // Readers, independent of the service under test
    // ---------------------------------------------------------------------------------------------

    private static string ReadEntryText(string zipPath, string entryName)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(entryName);
        entry.Should().NotBeNull($"{entryName} must be in {Path.GetFileName(zipPath)}");
        using var reader = new StreamReader(entry!.Open());
        return reader.ReadToEnd();
    }

    private static string ManifestText(string zipPath) => ReadEntryText(zipPath, "manifest.json");

    private static Dictionary<string, int> RowCountsOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.TryGetProperty("rowCounts", out var rowCounts).Should().BeTrue("the JSON has a rowCounts property");
        rowCounts.ValueKind.Should().Be(JsonValueKind.Object);
        return rowCounts.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
    }

    private static Dictionary<string, int> NdjsonRecordCounts(string zipPath)
    {
        var counts = new Dictionary<string, int>();
        foreach (var line in ReadEntryText(zipPath, "data.ndjson").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var record = JsonDocument.Parse(line);
            var type = record.RootElement.GetProperty("type").GetString()!;
            counts[type] = counts.GetValueOrDefault(type) + 1;
        }
        return counts;
    }

    private static string Sha256OfFileOnDisk(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // ---------------------------------------------------------------------------------------------
    // Tests: the manifest's rowCounts
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// UD03-01: <c>manifest.json</c> holds the same <c>rowCounts</c> as <c>result.Metadata</c> and as the audit row,
    /// and the seeded types are non-zero. (On the original ordering the manifest says <c>{}</c>.)
    /// </summary>
    [Fact]
    public async Task UD03_01_ManifestRowCounts_EqualResultMetadataAndAuditRow_AndAreNonZeroForSeededTypes()
    {
        await SeedAsync();

        var result = await CreateAsync(ArchiveDataTypes.All);

        var manifest = RowCountsOf(ManifestText(result.NdjsonZipPath));
        var audit = RowCountsOf(_auditDetails!);

        manifest.Should().NotBeEmpty("the manifest must carry the row counts, not an empty object");
        result.Metadata.RowCounts.Should().BeEquivalentTo(audit, "result.Metadata and the audit row are one metadata object");
        manifest.Should().BeEquivalentTo(result.Metadata.RowCounts, "the manifest records the counts result.Metadata reports");
        manifest.Should().BeEquivalentTo(audit, "the manifest records the counts the audit row records");
        foreach (var key in SeededCounts.Keys)
        {
            manifest.Should().ContainKey(key);
            manifest[key].Should().BeGreaterThan(0, $"{key} has seeded rows");
        }
    }

    /// <summary>
    /// UD03-02: the manifest counts are the real ones: they equal the seeded counts and, for every type the zip
    /// writes as records, the number of <c>data.ndjson</c> lines of that type.
    /// </summary>
    [Fact]
    public async Task UD03_02_ManifestRowCounts_EqualTheSeededCounts_AndTheRecordsInDataNdjson()
    {
        await SeedAsync();

        var result = await CreateAsync(ArchiveDataTypes.All);

        var manifest = RowCountsOf(ManifestText(result.NdjsonZipPath));
        manifest.Should().BeEquivalentTo(SeededCounts);

        var records = NdjsonRecordCounts(result.NdjsonZipPath);
        records.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["ShiftInstance"] = manifest["ShiftInstances"],
            ["ShiftAssignment"] = manifest["ShiftAssignments"],
            ["SwapRequest"] = manifest["SwapRequests"],
            ["TimeOffRequest"] = manifest["TimeOffRequests"],
            ["Chore"] = manifest["Chores"],
            ["OnDuty"] = manifest["OnDuty"]
        }, "OfflineShifts is counted but its instances are not written as records");
    }

    /// <summary>
    /// UD03-03: only the selected types are counted (the manifest mirrors <c>data.Counts</c>, nothing is zero-filled).
    /// </summary>
    [Fact]
    public async Task UD03_03_OnlySelectedTypes_AppearInTheManifestRowCounts()
    {
        await SeedAsync();

        var result = await CreateAsync(ArchiveDataTypes.Chores);

        RowCountsOf(ManifestText(result.NdjsonZipPath)).Should().BeEquivalentTo(new Dictionary<string, int> { ["Chores"] = 6 });
        RowCountsOf(_auditDetails!).Should().BeEquivalentTo(new Dictionary<string, int> { ["Chores"] = 6 });
    }

    /// <summary>
    /// UD03-04 (sad path: empty company): no rows at all still lists every selected type, each with 0, and the
    /// manifest equals the audit row.
    /// </summary>
    [Fact]
    public async Task UD03_04_EmptyCompany_ManifestListsEverySelectedTypeWithZero()
    {
        var result = await CreateAsync(ArchiveDataTypes.All);

        var expected = SeededCounts.Keys.ToDictionary(k => k, _ => 0);
        RowCountsOf(ManifestText(result.NdjsonZipPath)).Should().BeEquivalentTo(expected);
        RowCountsOf(_auditDetails!).Should().BeEquivalentTo(expected);
        result.Metadata.RowCounts.Should().BeEquivalentTo(expected);
    }

    // ---------------------------------------------------------------------------------------------
    // Tests: nothing else in the archive changes
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// UD03-05: the recorded SHA-256 is the hash of the finished zip on disk (the manifest is written before the hash
    /// is taken), the manifest has exactly the same properties in the same order as before, and every property other
    /// than <c>rowCounts</c> holds the value the audit row records.
    /// </summary>
    [Fact]
    public async Task UD03_05_HashStillMatchesTheZip_AndNoOtherManifestFieldChanged()
    {
        await SeedAsync();

        var result = await CreateAsync(ArchiveDataTypes.All);

        result.Sha256Hash.Should().Be(Sha256OfFileOnDisk(result.NdjsonZipPath));
        result.NdjsonZipSizeBytes.Should().Be(new FileInfo(result.NdjsonZipPath).Length);
        result.CsvZipSizeBytes.Should().Be(new FileInfo(result.CsvZipPath).Length);

        using var manifest = JsonDocument.Parse(ManifestText(result.NdjsonZipPath));
        using var audit = JsonDocument.Parse(_auditDetails!);
        manifest.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(ManifestProperties);
        audit.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(ManifestProperties);
        foreach (var name in ManifestProperties.Where(n => n != "rowCounts"))
        {
            manifest.RootElement.GetProperty(name).GetRawText()
                .Should().Be(audit.RootElement.GetProperty(name).GetRawText(), $"manifest property {name} is what the audit row records");
        }

        manifest.RootElement.GetProperty("companyId").GetInt32().Should().Be(TestCompanyId);
        manifest.RootElement.GetProperty("companyName").GetString().Should().Be("Test Company");
        manifest.RootElement.GetProperty("cutoffDate").GetString().Should().Be("2026-06-01");
        manifest.RootElement.GetProperty("types").GetInt32().Should().Be((int)ArchiveDataTypes.All);
        manifest.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);

        using var zip = ZipFile.OpenRead(result.NdjsonZipPath);
        zip.Entries.Select(e => e.FullName).Should().Equal("manifest.json", "data.ndjson");
    }

    /// <summary>
    /// UD03-06: the CSV zip README stays as it is: it never printed row counts and still does not.
    /// </summary>
    [Fact]
    public async Task UD03_06_CsvReadme_IsUnchanged_AndPrintsNoCounts()
    {
        await SeedAsync();

        var result = await CreateAsync(ArchiveDataTypes.All);

        var expected = new[]
        {
            "ShiftManager Data Archive (CSV Format)",
            "==========================================",
            "",
            "Company: Test Company",
            "Cutoff Date: 2026-06-01",
            $"Created: {result.Metadata.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC",
            "Schema Version: 1",
            "",
            "CSV Files:",
            "- csv/users_lookup.csv (User ID → Display Name mapping)",
            "- csv/shift_instances.csv",
            "- csv/shift_assignments.csv",
            "- csv/swap_requests.csv",
            "- csv/timeoff_requests.csv",
            "- csv/chores.csv",
            "- csv/onduty.csv",
            "",
            "NOTE: Email addresses are not included for privacy. Use users_lookup.csv for user mapping.",
            "This is a HUMAN-READABLE export. For re-importing, use the NDJSON archive."
        };
        // The whole text, with the line terminator normalised (the writer uses the platform's); the file ends with one.
        var actual = ReadEntryText(result.CsvZipPath, "README.txt").Replace("\r\n", "\n");
        actual.Should().Be(string.Join("\n", expected) + "\n");
    }

    // ---------------------------------------------------------------------------------------------
    // Tests: import compatibility
    // ---------------------------------------------------------------------------------------------

    private sealed class Destination : IDisposable
    {
        private readonly SqliteConnection _connection;
        public AppDbContext Db { get; }
        public ImportService Service { get; }

        public Destination()
        {
            _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
            _connection.Open();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
            Db.Database.EnsureCreated();

            // The company the archive was taken from, with the users and the shift type its records refer to.
            Db.Companies.Add(new Company { Id = TestCompanyId, Name = "Test Company", MoleculeId = 1 });
            Db.Users.AddRange(
                new AppUser { Id = 1, CompanyId = TestCompanyId, Email = "alice@example.test", DisplayName = "Alice" },
                new AppUser { Id = 2, CompanyId = TestCompanyId, Email = "bob@example.test", DisplayName = "Bob" });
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

    private Destination NewDestination()
    {
        var destination = new Destination();
        _destinations.Add(destination);
        return destination;
    }

    /// <summary>Copies the zip's two entries into a new zip, replacing only the manifest text.</summary>
    private string RewriteManifest(string sourceZip, string name, Func<string, string> rewrite)
    {
        var manifest = ManifestText(sourceZip);
        var data = ReadEntryText(sourceZip, "data.ndjson");
        var target = Path.Combine(_contentRoot, name + ".zip");
        using (var zip = ZipFile.Open(target, ZipArchiveMode.Create))
        {
            foreach (var (entryName, text) in new[] { ("manifest.json", rewrite(manifest)), ("data.ndjson", data) })
            {
                using var writer = new StreamWriter(zip.CreateEntry(entryName).Open());
                writer.Write(text);
            }
        }
        return target;
    }

    /// <summary>The manifest as archives made before UD-03 have it: the same JSON with an empty <c>rowCounts</c>.</summary>
    private static string PreFixShape(string manifestJson)
    {
        var manifest = JsonNode.Parse(manifestJson)!.AsObject();
        manifest["rowCounts"] = new JsonObject();
        return manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The manifest with no <c>rowCounts</c> property at all (a hand-made archive).</summary>
    private static string WithoutRowCounts(string manifestJson)
    {
        var manifest = JsonNode.Parse(manifestJson)!.AsObject();
        manifest.Remove("rowCounts");
        return manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Validates and imports a zip into a fresh destination company that has the archive's users and shift type, and
    /// checks what must hold for every archive whose manifest is readable: it is valid, the company matches and every
    /// record type of the seeded archive is imported (2 shift instances, 3 assignments, 4 swap requests, 5 time-off
    /// requests, 6 chores, 7 on-duty rows) with nothing skipped or failed. The zip is the created one or a copy that
    /// differs from it only in <c>rowCounts</c>.
    /// </summary>
    private async Task<(ImportValidationResult Validation, ImportResult Import)> ValidateAndImportAsync(string zip, string label)
    {
        var destination = NewDestination();

        var validation = await destination.Service.ValidateArchiveAsync(zip);
        validation.IsValid.Should().BeTrue($"{label}: {string.Join("; ", validation.Errors)}");
        validation.CompanyMatch.Should().BeTrue(label);
        validation.Metadata.Should().NotBeNull(label);
        validation.Metadata!.CompanyId.Should().Be(TestCompanyId, label);

        var import = await destination.Service.ImportArchiveAsync(new ImportRequest { ZipPath = zip });
        import.Success.Should().BeTrue($"{label}: {import.Error}");
        var inserted = new Dictionary<string, int>
        {
            ["ShiftInstance"] = 2,
            ["ShiftAssignment"] = 3,
            ["SwapRequest"] = 4,
            ["TimeOffRequest"] = 5,
            ["Chore"] = 6,
            ["OnDuty"] = 7
        };
        import.Stats.Keys.Should().BeEquivalentTo(inserted.Keys, label);
        foreach (var (type, count) in inserted)
        {
            var stats = import.Stats[type];
            (stats.Total, stats.Inserted, stats.Skipped, stats.Failed).Should().Be((count, count, 0, 0), $"{label}: {type} (Total, Inserted, Skipped, Failed)");
        }
        destination.Db.ShiftInstances.Count().Should().Be(2, label);
        destination.Db.ShiftAssignments.Count().Should().Be(3, label);
        destination.Db.SwapRequests.Count().Should().Be(4, label);
        destination.Db.TimeOffRequests.Count().Should().Be(5, label);
        destination.Db.Chores.Count().Should().Be(6, label);
        destination.Db.OnDuties.Count().Should().Be(7, label);
        return (validation, import);
    }

    /// <summary>
    /// UD03-07: the created archive (manifest exactly as the app writes it, with the real <c>rowCounts</c>) is read by
    /// the import exactly as the same archive with an empty <c>rowCounts</c> (the pre-fix shape, the archives already on
    /// site): both validate, the validation results are equal except for the counts themselves, both import every
    /// record and the two imports report the same per-type outcome. This pins that UD-03 changes nothing about what the
    /// import does. (Until UD-06 neither archive could be read, so this test could only compare two identical
    /// validation failures.)
    /// </summary>
    [Fact]
    public async Task UD03_07_CreatedArchive_IsValidatedAndImportedExactlyLikeItsPreFixShape()
    {
        await SeedAsync();
        var result = await CreateAsync(ArchiveDataTypes.All);
        var preFix = RewriteManifest(result.NdjsonZipPath, "ud03-07-prefix", PreFixShape);
        RowCountsOf(ManifestText(preFix)).Should().BeEmpty("the comparison zip has the pre-fix manifest");

        var fresh = NewDestination();
        var old = NewDestination();
        var validationFresh = await fresh.Service.ValidateArchiveAsync(result.NdjsonZipPath);
        var validationOld = await old.Service.ValidateArchiveAsync(preFix);
        validationFresh.IsValid.Should().BeTrue(string.Join("; ", validationFresh.Errors));
        validationOld.IsValid.Should().BeTrue(string.Join("; ", validationOld.Errors));
        validationFresh.Should().BeEquivalentTo(validationOld, o => o.Excluding(v => v.Metadata!.RowCounts), "the validation differs only in the counts the manifest records");
        validationFresh.Metadata!.RowCounts.Should().BeEquivalentTo(SeededCounts);
        validationOld.Metadata!.RowCounts.Should().BeEmpty();

        var importFresh = await fresh.Service.ImportArchiveAsync(new ImportRequest { ZipPath = result.NdjsonZipPath });
        var importOld = await old.Service.ImportArchiveAsync(new ImportRequest { ZipPath = preFix });
        importFresh.Success.Should().BeTrue(importFresh.Error);
        importOld.Success.Should().BeTrue(importOld.Error);
        importFresh.Error.Should().Be(importOld.Error);
        importFresh.Stats.Should().BeEquivalentTo(importOld.Stats);
        importFresh.Stats.Values.Sum(stats => stats.Inserted).Should().Be(2 + 3 + 4 + 5 + 6 + 7, "every record of the created archive is imported");
        fresh.Db.ShiftInstances.Count().Should().Be(old.Db.ShiftInstances.Count());
        fresh.Db.ShiftAssignments.Count().Should().Be(old.Db.ShiftAssignments.Count());
        fresh.Db.SwapRequests.Count().Should().Be(old.Db.SwapRequests.Count());
        fresh.Db.TimeOffRequests.Count().Should().Be(old.Db.TimeOffRequests.Count());
        fresh.Db.Chores.Count().Should().Be(old.Db.Chores.Count());
        fresh.Db.OnDuties.Count().Should().Be(old.Db.OnDuties.Count());
    }

    /// <summary>
    /// UD03-08 (backward compatibility): the import validates and imports the created zip (real counts), a copy with an
    /// empty <c>rowCounts</c> object (the pre-fix shape, the owner's existing archives) and a copy with no
    /// <c>rowCounts</c> property at all. The counts are read into <c>Metadata.RowCounts</c> as written, and the records
    /// imported are the same in every case: nothing in the import depends on them.
    /// </summary>
    [Fact]
    public async Task UD03_08_ImportReadsCreatedEmptyAndAbsentRowCounts_AndImportsTheSameRecords()
    {
        await SeedAsync();
        var result = await CreateAsync(ArchiveDataTypes.All);
        var shapes = new[]
        {
            (Shape: "created", Zip: result.NdjsonZipPath, Expected: SeededCounts),
            (Shape: "empty", Zip: RewriteManifest(result.NdjsonZipPath, "ud03-08-empty", PreFixShape), Expected: new Dictionary<string, int>()),
            (Shape: "absent", Zip: RewriteManifest(result.NdjsonZipPath, "ud03-08-absent", WithoutRowCounts), Expected: new Dictionary<string, int>())
        };

        ImportResult? baseline = null;
        foreach (var (shape, zip, expected) in shapes)
        {
            var (validation, import) = await ValidateAndImportAsync(zip, shape);

            validation.Metadata!.RowCounts.Should().BeEquivalentTo(expected, $"the importer reads rowCounts as written ({shape})");
            if (baseline == null)
            {
                baseline = import;
            }
            else
            {
                import.Stats.Should().BeEquivalentTo(baseline.Stats, $"{shape}: the rowCounts shape must not change what is imported");
            }
        }
    }

    /// <summary>
    /// UD03-09: the created zip, read as created, hands its own <c>rowCounts</c> to the importer unchanged and imports
    /// the same records as its pre-fix shape (empty <c>rowCounts</c>).
    /// </summary>
    [Fact]
    public async Task UD03_09_CreatedArchive_ReadsItsOwnRowCounts_AndImportsLikeItsPreFixShape()
    {
        await SeedAsync();
        var result = await CreateAsync(ArchiveDataTypes.All);
        var preFix = RewriteManifest(result.NdjsonZipPath, "ud03-09-prefix", PreFixShape);

        var (validation, import) = await ValidateAndImportAsync(result.NdjsonZipPath, "created");
        var (_, importPreFix) = await ValidateAndImportAsync(preFix, "pre-fix");

        validation.Metadata!.RowCounts.Should().BeEquivalentTo(SeededCounts, "the created manifest's counts reach the importer unchanged");
        import.Stats.Should().BeEquivalentTo(importPreFix.Stats);
    }
}
