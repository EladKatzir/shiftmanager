using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Owner;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-ARC phase A2: the Owner archive downloads must find the zips that <see cref="ArchiveService.CreateArchiveAsync"/>
/// just wrote.
///
/// The defect: the zip names were formatted from <c>DateTime.Now</c> (server local time), while the creation time that
/// is stored in the <c>ArchiveCreated</c> audit row, and that <c>DataLifecycleModel.OnGetDownloadCsvAsync</c> /
/// <c>OnGetDownloadNdjsonAsync</c> read back to rebuild the file name, is <c>DateTime.UtcNow</c>. On any server whose
/// local zone is not UTC (production: Israel) the rebuilt name never matched a file and both downloads answered
/// 404 "Archive file not found.". The name is now formatted from the stored UTC creation time, so there is one
/// timestamp for one archive.
///
/// These tests run the real chain on real files in a private temp folder: a real <see cref="ArchiveService"/> with a
/// real <see cref="AuditLogService"/> (so the audit row is really written and read back through the camelCase JSON
/// round trip) and the real <see cref="DataLifecycleModel"/> download handlers. Only collaborators the chain does not
/// touch (purge and import services) are mocks.
///
/// The RED result depends on the machine's local zone not being UTC. It is not conditioned on or skipped for any
/// zone. On the machine that produced the RED run (Israel Standard Time, UTC+02:00 in November) the names differed
/// by two hours, so the download tests failed with the 404 "Archive file not found.". On a machine whose zone is
/// UTC these tests would also pass on the old code, except in the rare case that the data collection straddles a
/// second boundary (the old code read the name clock before the collection and the creation time after it).
/// </summary>
public class ArchiveDownloadTests : IDisposable
{
    private const int TestCompanyId = 1;
    private const int OwnerUserId = 7;
    private static readonly DateOnly Cutoff = new(2026, 6, 1);

    private readonly string _contentRoot;
    private readonly string _archivesFolder;
    private readonly SqliteConnection _sqliteConnection;
    private readonly AppDbContext _db;
    private readonly ClaimsPrincipal _owner;
    private readonly Mock<ITenantResolver> _tenantResolver = new();
    private readonly Mock<ICompanyCacheService> _companyCache = new();
    private readonly Mock<IWebHostEnvironment> _env = new();
    private readonly ArchiveService _archiveService;
    private readonly AuditLogService _auditLogService;

    public ArchiveDownloadTests()
    {
        // Real folder owned by this test instance; removed in Dispose.
        _contentRoot = Path.Combine(Path.GetTempPath(), $"archive-download-test-{Guid.NewGuid():N}");
        _archivesFolder = Path.Combine(_contentRoot, "Archives");
        Directory.CreateDirectory(_contentRoot);

        _sqliteConnection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _sqliteConnection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_sqliteConnection)
            .Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _db.Users.Add(new AppUser { Id = OwnerUserId, CompanyId = TestCompanyId, Email = "owner@example.test", DisplayName = "Owner" });
        _db.SaveChanges();

        _owner = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, OwnerUserId.ToString(CultureInfo.InvariantCulture)) }, "test"));

        _tenantResolver.Setup(x => x.GetCurrentTenantId()).Returns(TestCompanyId);
        _companyCache.Setup(x => x.GetCompanyAsync(TestCompanyId))
            .ReturnsAsync(new Company { Id = TestCompanyId, Name = "Test Company" });
        _env.Setup(e => e.ContentRootPath).Returns(_contentRoot);

        var httpContextAccessor = new Mock<IHttpContextAccessor>();
        httpContextAccessor.Setup(a => a.HttpContext).Returns(new DefaultHttpContext { User = _owner });

        _auditLogService = new AuditLogService(
            _db, _tenantResolver.Object, httpContextAccessor.Object, NullLogger<AuditLogService>.Instance);

        // A real (empty) configuration: ArchiveService reads Archive:MaxRecordsPerEntity with a default.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

        _archiveService = new ArchiveService(
            _db,
            _tenantResolver.Object,
            _auditLogService,
            _env.Object,
            NullLogger<ArchiveService>.Instance,
            httpContextAccessor.Object,
            configuration,
            _companyCache.Object);
    }

    public void Dispose()
    {
        _db.Dispose();
        _sqliteConnection.Dispose();
        if (Directory.Exists(_contentRoot))
        {
            Directory.Delete(_contentRoot, recursive: true);
        }
        GC.SuppressFinalize(this);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private async Task<ArchiveResult> CreateArchiveAsync()
    {
        var result = await _archiveService.CreateArchiveAsync(new ArchiveRequest { CutoffDate = Cutoff, Types = ArchiveDataTypes.All });
        result.Success.Should().BeTrue("archive creation must work; error was: {0}", result.Error);
        return result;
    }

    /// <summary>The real Owner page model, built the way the page tests of this repo build theirs.</summary>
    private DataLifecycleModel BuildPageModel()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var model = new DataLifecycleModel(
            localizer.Object,
            _db,
            _archiveService,
            Mock.Of<IPurgeService>(),
            Mock.Of<IImportService>(),
            _tenantResolver.Object,
            _auditLogService,
            NullLogger<DataLifecycleModel>.Instance,
            _env.Object,
            _companyCache.Object);

        var httpContext = new DefaultHttpContext { User = _owner };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return model;
    }

    /// <summary>States which answer a handler gave; the 404 text tells the two "not found" causes apart.</summary>
    private static string Describe(IActionResult result)
        => result is NotFoundObjectResult notFound
            ? $"NotFound(\"{notFound.Value}\")"
            : result.GetType().Name;

    private static string UtcStamp(DateTime createdAtUtc)
        => createdAtUtc.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------------------------------------
    // Tests
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// ARC-07: the CSV download returns the zip that archive creation just wrote (the user's flow: create, then
    /// download). Fails on the old code with 404 "Archive file not found." on a server whose zone is not UTC.
    /// </summary>
    [Fact]
    public async Task ARC07_DownloadCsv_ReturnsTheCsvZipJustCreated()
    {
        var created = await CreateArchiveAsync();

        var action = await BuildPageModel().OnGetDownloadCsvAsync();

        action.Should().BeOfType<FileContentResult>("the handler answered {0}", Describe(action));
        var file = (FileContentResult)action;
        file.ContentType.Should().Be("application/zip");
        file.FileDownloadName.Should().Be(created.CsvZipFileName);
        file.FileContents.Should().Equal(File.ReadAllBytes(created.CsvZipPath), "the download is the file on disk");
    }

    /// <summary>
    /// ARC-08: the re-importable download returns the zip that archive creation just wrote, and its bytes hash to the
    /// SHA-256 that creation recorded.
    /// </summary>
    [Fact]
    public async Task ARC08_DownloadNdjson_ReturnsTheImportZipJustCreated_WithTheRecordedHash()
    {
        var created = await CreateArchiveAsync();

        var action = await BuildPageModel().OnGetDownloadNdjsonAsync();

        action.Should().BeOfType<FileContentResult>("the handler answered {0}", Describe(action));
        var file = (FileContentResult)action;
        file.ContentType.Should().Be("application/zip");
        file.FileDownloadName.Should().Be(created.NdjsonZipFileName);
        file.FileContents.Should().Equal(File.ReadAllBytes(created.NdjsonZipPath), "the download is the file on disk");
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file.FileContents)).ToLowerInvariant()
            .Should().Be(created.Sha256Hash, "the downloaded bytes are the hashed file");
    }

    /// <summary>
    /// ARC-09 (which 404): the lookup itself works. <see cref="IArchiveService.GetLatestArchiveAsync"/> returns the
    /// new archive's metadata with the right company and the exact creation time (the camelCase audit-row round trip),
    /// and that creation time is UTC. So the download 404 was never "No archive found."; it was the file name.
    /// This test passes on the old code too: it is the evidence that the lookup is not part of the defect.
    /// </summary>
    [Fact]
    public async Task ARC09_GetLatestArchive_ReturnsTheNewArchive_WithItsUtcCreationTime()
    {
        var created = await CreateArchiveAsync();

        var latest = await _archiveService.GetLatestArchiveAsync();

        latest.Should().NotBeNull("the ArchiveCreated audit row was just written for this company");
        latest!.CompanyId.Should().Be(TestCompanyId);
        latest.CreatedAt.Should().Be(created.Metadata.CreatedAt, "the audit-row JSON round trip keeps the exact creation time");
        latest.CreatedAt.Kind.Should().Be(DateTimeKind.Utc, "the stored creation time is UTC");
        latest.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// ARC-10 (one timestamp for one archive): both zip names carry the stored UTC creation time, formatted
    /// <c>yyyyMMdd_HHmmss</c> with the invariant culture, which is exactly what the download handlers rebuild.
    /// Fails on the old code on a server whose zone is not UTC (the names carried local time).
    /// </summary>
    [Fact]
    public async Task ARC10_ZipNames_AreFormattedFromTheStoredUtcCreationTime()
    {
        var created = await CreateArchiveAsync();
        var latest = await _archiveService.GetLatestArchiveAsync();
        latest.Should().NotBeNull();
        var stamp = UtcStamp(latest!.CreatedAt);

        created.CsvZipFileName.Should().Be($"archive_csv_{TestCompanyId}_{stamp}.zip");
        created.NdjsonZipFileName.Should().Be($"archive_import_{TestCompanyId}_{stamp}.zip");
        Directory.GetFiles(_archivesFolder).Select(Path.GetFileName)
            .Should().BeEquivalentTo(new[] { created.CsvZipFileName, created.NdjsonZipFileName });
    }

    /// <summary>
    /// ARC-11 (the other 404 is unchanged): with no archive at all both handlers still answer 404 "No archive found."
    /// (a different message from the missing-file 404).
    /// </summary>
    [Fact]
    public async Task ARC11_NoArchiveYet_BothDownloadsAnswerNoArchiveFound()
    {
        var csv = await BuildPageModel().OnGetDownloadCsvAsync();
        var ndjson = await BuildPageModel().OnGetDownloadNdjsonAsync();

        csv.Should().BeOfType<NotFoundObjectResult>().Which.Value.Should().Be("No archive found.");
        ndjson.Should().BeOfType<NotFoundObjectResult>().Which.Value.Should().Be("No archive found.");
    }

    /// <summary>
    /// ARC-12 (no fallback): when the latest archive's file really is gone, the handlers still answer 404 "Archive
    /// file not found.". The fix does not search the folder for a "close enough" file.
    /// </summary>
    [Fact]
    public async Task ARC12_LatestArchiveFileDeleted_BothDownloadsAnswerArchiveFileNotFound()
    {
        var created = await CreateArchiveAsync();
        File.Delete(created.CsvZipPath);
        File.Delete(created.NdjsonZipPath);

        var csv = await BuildPageModel().OnGetDownloadCsvAsync();
        var ndjson = await BuildPageModel().OnGetDownloadNdjsonAsync();

        csv.Should().BeOfType<NotFoundObjectResult>().Which.Value.Should().Be("Archive file not found.");
        ndjson.Should().BeOfType<NotFoundObjectResult>().Which.Value.Should().Be("Archive file not found.");
    }
}
