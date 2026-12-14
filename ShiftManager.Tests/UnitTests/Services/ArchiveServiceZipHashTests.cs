using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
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
/// P0-ARC: <see cref="ArchiveService.CreateArchiveAsync"/> must finish writing each zip (dispose the
/// <see cref="ZipArchive"/> and its entry writers) BEFORE it reads the file to compute the SHA-256.
///
/// The original code hashed the re-importable zip while its <c>ZipArchive</c> and the <c>data.ndjson</c>
/// writer were still open. On Windows the file is still open for writing at that point, so
/// <c>File.OpenRead</c> threw "The process cannot access the file ... because it is being used by another
/// process" and every Owner archive creation failed. A zip is only complete once its <c>ZipArchive</c> is
/// disposed (the central directory is written then), so the recorded hash must be taken after that.
///
/// These tests use REAL files in a private temp folder (never a mocked filesystem) and an independent SHA-256
/// of the bytes on disk. Shown: on the original ordering on Windows the five hash / creation tests fail RED, because
/// the read is refused with the sharing violation described above (FX-6, P0-ARC R38: the sixth, the same-name pin
/// ARC06, passed in that RED run - it pins a name, not the hash, and does not read the file). Reasoning, not a shown
/// result: <c>ZipArchive</c> writes its central directory only on dispose, so on a platform that allows the read, a hash taken before disposal would
/// not match the finished file. That case was not run (this application deploys to Windows/IIS).
/// </summary>
public class ArchiveServiceZipHashTests : IDisposable
{
    private const int TestCompanyId = 1;
    private static readonly DateOnly Cutoff = new(2026, 6, 1);
    private static readonly string[] ArchiveKinds = { "csv", "import" };
    private static readonly string[] ExpectedUserLookupRows = { "1,\"Alice \"\"The Ace\"\"\"", "2,\"Bob\"" };

    private readonly string _contentRoot;
    private readonly string _archivesFolder;
    private readonly SqliteConnection _sqliteConnection;
    private readonly AppDbContext _db;
    private readonly ArchiveService _service;

    public ArchiveServiceZipHashTests()
    {
        // Real folder owned by this test instance; removed in Dispose.
        _contentRoot = Path.Combine(Path.GetTempPath(), $"archive-ziphash-test-{Guid.NewGuid():N}");
        _archivesFolder = Path.Combine(_contentRoot, "Archives");
        Directory.CreateDirectory(_contentRoot);

        _sqliteConnection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _sqliteConnection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_sqliteConnection)
            .Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(x => x.GetCurrentTenantId()).Returns(TestCompanyId);

        var companyCache = new Mock<ICompanyCacheService>();
        companyCache.Setup(x => x.GetCompanyAsync(TestCompanyId))
            .ReturnsAsync(new Company { Id = TestCompanyId, Name = "Test Company" });

        var env = new Mock<IWebHostEnvironment>();
        env.Setup(e => e.ContentRootPath).Returns(_contentRoot);

        // A real (empty) configuration: ArchiveService reads Archive:MaxRecordsPerEntity with a default.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

        _service = new ArchiveService(
            _db,
            tenantResolver.Object,
            new Mock<IAuditLogService>().Object,
            env.Object,
            new Mock<ILogger<ArchiveService>>().Object,
            new Mock<IHttpContextAccessor>().Object,
            configuration,
            companyCache.Object);
    }

    public void Dispose()
    {
        _db.Dispose();
        _sqliteConnection.Dispose();
        if (Directory.Exists(_contentRoot))
        {
            Directory.Delete(_contentRoot, recursive: true);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Seeding
    // ---------------------------------------------------------------------------------------------

    /// <summary>One row of every archived entity type, all dated before <see cref="Cutoff"/>.</summary>
    private async Task SeedOneOfEverythingAsync()
    {
        _db.Users.AddRange(
            new AppUser { Id = 1, CompanyId = TestCompanyId, Email = "alice@example.test", DisplayName = "Alice \"The Ace\"" },
            new AppUser { Id = 2, CompanyId = TestCompanyId, Email = "bob@example.test", DisplayName = "Bob" });

        var shiftType = new ShiftType
        {
            Scope = ShiftScope.Molecule,
            Key = "MORNING",
            Name = "MORNING",
            MoleculeId = 1,
            JobTypeId = 1
        };
        _db.ShiftTypes.Add(shiftType);
        await _db.SaveChangesAsync();

        var instance = new ShiftInstance
        {
            CompanyId = TestCompanyId,
            ShiftTypeId = shiftType.Id,
            WorkDate = new DateOnly(2026, 1, 15),
            Name = "Morning 15 Jan",
            StaffingRequired = 2
        };
        _db.ShiftInstances.Add(instance);
        await _db.SaveChangesAsync();

        var fromAssignment = new ShiftAssignment
        {
            CompanyId = TestCompanyId,
            ShiftInstanceId = instance.Id,
            UserId = 1,
            TraineeUserId = 2
        };
        var toAssignment = new ShiftAssignment
        {
            CompanyId = TestCompanyId,
            ShiftInstanceId = instance.Id,
            UserId = 2
        };
        _db.ShiftAssignments.AddRange(fromAssignment, toAssignment);
        await _db.SaveChangesAsync();

        _db.SwapRequests.Add(new SwapRequest
        {
            CompanyId = TestCompanyId,
            FromAssignmentId = fromAssignment.Id,
            ToAssignmentId = toAssignment.Id,
            FromUserId = 1,
            ToUserId = 2,
            Status = RequestStatus.Approved,
            Reason = "Dentist, \"urgent\""
        });
        _db.TimeOffRequests.Add(new TimeOffRequest
        {
            CompanyId = TestCompanyId,
            UserId = 1,
            StartDate = new DateOnly(2026, 1, 1),
            EndDate = new DateOnly(2026, 1, 5),
            Status = RequestStatus.Approved
        });
        _db.Chores.Add(new Chore
        {
            CompanyId = TestCompanyId,
            UserId = 1,
            Date = new DateOnly(2026, 2, 2),
            Title = "Clean kitchen",
            Notes = "Floor + counters",
            CreatedBy = 1,
            CreatedAt = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc)
        });
        _db.OnDuties.Add(new OnDuty
        {
            UserId = 1,
            Date = new DateOnly(2026, 3, 3),
            Type = OnDutyType.Hakam,
            Notes = "Covering",
            CreatedBy = 1
        });
        await _db.SaveChangesAsync();
    }

    // ---------------------------------------------------------------------------------------------
    // Assertions helpers (independent of the service under test)
    // ---------------------------------------------------------------------------------------------

    private static string Sha256OfFileOnDisk(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static List<string> EntryNames(string zipPath)
    {
        // ZipFile.OpenRead reads the central directory: it throws InvalidDataException for an unfinished zip.
        using var zip = ZipFile.OpenRead(zipPath);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    private static List<string> ReadLines(string zipPath, string entryName)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(entryName);
        entry.Should().NotBeNull($"{entryName} must be in {Path.GetFileName(zipPath)}");
        using var reader = new StreamReader(entry!.Open());
        var lines = new List<string>();
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            lines.Add(line);
        }
        return lines;
    }

    private static string? RecordType(string ndjsonLine)
    {
        using var record = JsonDocument.Parse(ndjsonLine);
        return record.RootElement.GetProperty("type").GetString();
    }

    private static void AssertHashAndSizesDescribeTheFinishedFiles(ArchiveResult result)
    {
        result.Sha256Hash.Should().Be(Sha256OfFileOnDisk(result.NdjsonZipPath),
            "the recorded SHA-256 must be the hash of the final re-importable zip on disk");
        result.NdjsonZipSizeBytes.Should().Be(new FileInfo(result.NdjsonZipPath).Length);
        result.CsvZipSizeBytes.Should().Be(new FileInfo(result.CsvZipPath).Length);
    }

    // ---------------------------------------------------------------------------------------------
    // Tests
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// ARC-01: archive creation succeeds with data of every type, and the recorded hash equals the SHA-256 of the
    /// finished re-importable zip.
    /// </summary>
    [Fact]
    public async Task ARC01_CreateArchive_Succeeds_AndRecordedHashEqualsHashOfFileOnDisk()
    {
        await SeedOneOfEverythingAsync();

        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.All });

        result.Success.Should().BeTrue("archive creation must work on Windows; error was: {0}", result.Error);
        result.Error.Should().BeNull();
        File.Exists(result.NdjsonZipPath).Should().BeTrue();
        File.Exists(result.CsvZipPath).Should().BeTrue();
        Path.GetDirectoryName(result.NdjsonZipPath).Should().Be(_archivesFolder);
        result.Sha256Hash.Should().MatchRegex("^[0-9a-f]{64}$", "the hash is 64 lowercase hex characters");
        AssertHashAndSizesDescribeTheFinishedFiles(result);

        // File-name contract (format unchanged; since phase A2 the stamp is the UTC creation time, see ARC-10 in
        // ArchiveDownloadTests): archive_{csv|import}_{company}_{yyyyMMdd_HHmmss}.zip, one shared
        // timestamp, and nothing else (no temporary or partial file) is left in the folder.
        var importName = Regex.Match(result.NdjsonZipFileName, $@"^archive_import_{TestCompanyId}_(\d{{8}}_\d{{6}})\.zip$");
        importName.Success.Should().BeTrue($"unexpected re-importable file name {result.NdjsonZipFileName}");
        result.CsvZipFileName.Should().Be($"archive_csv_{TestCompanyId}_{importName.Groups[1].Value}.zip");
        Directory.GetFiles(_archivesFolder).Select(Path.GetFileName)
            .Should().BeEquivalentTo(new[] { result.CsvZipFileName, result.NdjsonZipFileName });
    }

    /// <summary>
    /// ARC-02: the re-importable zip is a complete, readable zip with the manifest and one NDJSON line per
    /// archived row (the last line is complete JSON), and the format/contents contract is unchanged.
    /// </summary>
    [Fact]
    public async Task ARC02_NdjsonZip_IsComplete_WithManifestAndEveryRecord()
    {
        await SeedOneOfEverythingAsync();

        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.All });
        result.Success.Should().BeTrue("archive creation must work on Windows; error was: {0}", result.Error);

        EntryNames(result.NdjsonZipPath).Should().Equal("manifest.json", "data.ndjson");

        var lines = ReadLines(result.NdjsonZipPath, "data.ndjson");
        var types = lines.Select(RecordType).ToList();
        types.Should().Equal("ShiftInstance", "ShiftAssignment", "ShiftAssignment", "SwapRequest", "TimeOffRequest", "Chore", "OnDuty");

        // The last line must be a whole record (an unfinished entry would be cut off or missing).
        using var lastRecord = JsonDocument.Parse(lines[^1]);
        lastRecord.RootElement.GetProperty("data").GetProperty("notes").GetString().Should().Be("Covering");

        using var zip = ZipFile.OpenRead(result.NdjsonZipPath);
        using var manifestReader = new StreamReader(zip.GetEntry("manifest.json")!.Open());
        using var manifest = JsonDocument.Parse(manifestReader.ReadToEnd());
        manifest.RootElement.GetProperty("companyId").GetInt32().Should().Be(TestCompanyId);
        manifest.RootElement.GetProperty("companyName").GetString().Should().Be("Test Company");
        manifest.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
    }

    /// <summary>
    /// ARC-03: the CSV zip is complete too: every CSV file is present and the last row of each is whole.
    /// </summary>
    [Fact]
    public async Task ARC03_CsvZip_IsComplete_WithEveryCsvFile()
    {
        await SeedOneOfEverythingAsync();

        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.All });
        result.Success.Should().BeTrue("archive creation must work on Windows; error was: {0}", result.Error);

        EntryNames(result.CsvZipPath).Should().Equal(
            "csv/users_lookup.csv",
            "README.txt",
            "csv/shift_instances.csv",
            "csv/shift_assignments.csv",
            "csv/swap_requests.csv",
            "csv/timeoff_requests.csv",
            "csv/chores.csv",
            "csv/onduty.csv");

        var userLines = ReadLines(result.CsvZipPath, "csv/users_lookup.csv");
        userLines[0].Should().Be("UserId,DisplayName");
        userLines.Skip(1).Should().BeEquivalentTo(ExpectedUserLookupRows);
        ReadLines(result.CsvZipPath, "csv/shift_instances.csv").Should().HaveCount(2);   // header + 1
        ReadLines(result.CsvZipPath, "csv/shift_assignments.csv").Should().HaveCount(3); // header + 2
        ReadLines(result.CsvZipPath, "csv/swap_requests.csv").Should().HaveCount(2);
        ReadLines(result.CsvZipPath, "csv/timeoff_requests.csv").Should().HaveCount(2);
        ReadLines(result.CsvZipPath, "csv/chores.csv").Should().HaveCount(2);
        var onDutyLines = ReadLines(result.CsvZipPath, "csv/onduty.csv");
        onDutyLines.Should().HaveCount(2);
        onDutyLines[1].Should().Contain("\"Covering\"");
        ReadLines(result.CsvZipPath, "README.txt").Should().Contain("ShiftManager Data Archive (CSV Format)");
    }

    /// <summary>
    /// ARC-04 (sad path: empty company): no rows at all still yields two valid zips and a matching hash.
    /// </summary>
    [Fact]
    public async Task ARC04_EmptyCompany_StillProducesCompleteZips_AndMatchingHash()
    {
        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.All });

        result.Success.Should().BeTrue("archive creation must work on Windows; error was: {0}", result.Error);
        AssertHashAndSizesDescribeTheFinishedFiles(result);

        EntryNames(result.NdjsonZipPath).Should().Equal("manifest.json", "data.ndjson");
        ReadLines(result.NdjsonZipPath, "data.ndjson").Should().BeEmpty();
        EntryNames(result.CsvZipPath).Should().Equal("csv/users_lookup.csv", "README.txt");
    }

    /// <summary>
    /// ARC-05 (sad path: large archive): a multi-megabyte archive (many buffers, incompressible text) is whole
    /// and the recorded hash equals the hash of the finished file.
    /// </summary>
    [Fact]
    public async Task ARC05_LargeArchive_IsComplete_AndHashMatchesFileOnDisk()
    {
        const int rows = 10000;
        // Chores are read with Include(User), so the owning user must exist or the rows drop out of the archive.
        _db.Users.Add(new AppUser { Id = 1, CompanyId = TestCompanyId, Email = "alice@example.test", DisplayName = "Alice" });
        var chores = new List<Chore>(rows);
        for (var i = 0; i < rows; i++)
        {
            chores.Add(new Chore
            {
                CompanyId = TestCompanyId,
                UserId = 1,
                Date = new DateOnly(2026, 2, 2),
                Title = "Chore " + i,
                // Random GUID text does not compress, so the archive is genuinely large.
                Notes = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                CreatedBy = 1,
                CreatedAt = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc)
            });
        }
        _db.Chores.AddRange(chores);
        await _db.SaveChangesAsync();

        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.Chores });

        result.Success.Should().BeTrue("archive creation must work on Windows; error was: {0}", result.Error);
        result.NdjsonZipSizeBytes.Should().BeGreaterThan(200_000, "the archive should span many write buffers");
        AssertHashAndSizesDescribeTheFinishedFiles(result);
        ReadLines(result.NdjsonZipPath, "data.ndjson").Should().HaveCount(rows);
        ReadLines(result.CsvZipPath, "csv/chores.csv").Should().HaveCount(rows + 1);
    }

    /// <summary>
    /// ARC-06 (sad path: same-second file name): file names are <c>archive_{csv|import}_{company}_{yyyyMMdd_HHmmss}.zip</c>
    /// (ArchiveService.CreateArchiveAsync formats the stamp once from the stored UTC creation time, phase A2) and
    /// <c>ZipFile.Open(..., Create)</c> refuses a file that already exists ("... already exists"), so a second
    /// archive in the same second is never written over the first: the request fails with an error result and the
    /// first archive's bytes are untouched. This is today's behaviour and the fix keeps it. The clock is not
    /// injectable, so the colliding names are pre-created, in UTC like the real names, for every second the call can fall in.
    /// </summary>
    [Fact]
    public async Task ARC06_ExistingFileWithTheSameName_IsNeverOverwritten()
    {
        Directory.CreateDirectory(_archivesFolder);
        var start = DateTime.UtcNow;
        var placeholders = new List<(string path, byte[] bytes)>();
        var csvDecoyNames = new List<string>();
        for (var s = 0; s <= 5; s++)
        {
            var ts = start.AddSeconds(s).ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var kind in ArchiveKinds)
            {
                var path = Path.Combine(_archivesFolder, $"archive_{kind}_{TestCompanyId}_{ts}.zip");
                var bytes = new byte[] { 1, 2, 3, (byte)s };
                File.WriteAllBytes(path, bytes);
                placeholders.Add((path, bytes));
                if (kind == "csv")
                {
                    csvDecoyNames.Add(Path.GetFileName(path));
                }
            }
        }

        var result = await _service.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.All });

        result.Success.Should().BeFalse("a same-named archive already exists and must not be overwritten");
        result.Error.Should().NotBeNullOrEmpty();
        // The CSV zip is created first (GenerateCsvZipAsync runs before GenerateNdjsonZipAsync), so the refusal must
        // be the "already exists" failure for one of the CSV decoys. The .NET IOException text carries the full
        // path, so the file name is a stable part of it whatever the OS language; this rules out a failure for an
        // unrelated reason that never touched the decoys.
        result.Error.Should().ContainAny(csvDecoyNames, "the failure must name the existing CSV zip that was refused");
        foreach (var (path, bytes) in placeholders)
        {
            File.ReadAllBytes(path).Should().Equal(bytes, $"{Path.GetFileName(path)} must be untouched");
        }
        Directory.GetFiles(_archivesFolder).Should().HaveCount(placeholders.Count, "no partial or extra file is left behind");
    }
}
