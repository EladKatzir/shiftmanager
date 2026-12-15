using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Telemetry;
using ShiftManager.Pages.Owner;
using ShiftManager.Pages.Owner.Hub;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-25b (O9, sweep 8.B "data access"): reading or exporting personal data, running SQL against the database, seeding data and
/// deleting telemetry leave ONE readable row each - who did it, and for an export whose data (the structured subject). The result of
/// the action is unchanged (same file, same page, same message); a console query row carries the row count and NEVER the typed SQL or its
/// result (the row is filed under the viewed desk, whose managers read it: a typed e-mail address or key would reach them); a refused
/// or empty-handed attempt writes nothing, except a refused console query, which is itself worth a row.
/// </summary>
public sealed class AuditCoverageDataAccessTests : IDisposable
{
    private const int Owner = 1;

    private readonly PageAuditKit _kit = new();

    public void Dispose() => _kit.Dispose();

    // ---------------------------------------------------------------- personal-data export

    private ExportUserDataModel ExportPage()
    {
        var roles = new Mock<IRoleService>();
        roles.Setup(r => r.GetUserRolesAsync(It.IsAny<int>())).ReturnsAsync(new List<UserRoleAssignment>());
        _kit.Use(new UserDataExportService(_kit.Db, NullLogger<UserDataExportService>.Instance, roles.Object));
        return _kit.Page<ExportUserDataModel>(Owner);
    }

    [Fact]
    public async Task Export_OfOnePerson_WritesOneRow_WithThePersonAsSubject_AndTheFileIsUnchanged()
    {
        _kit.AddUser(Owner, "the-owner");
        _kit.AddUser(10, "Dana Levi");

        var result = await ExportPage().OnGetAsync(10);

        var file = result.Should().BeOfType<FileContentResult>().Subject;
        file.ContentType.Should().Be("application/json");
        file.FileDownloadName.Should().StartWith("UserData_10_").And.EndWith(".json");
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("UserDataExported");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(10);
        row.SubjectUserId.Should().Be(10);
        row.ActorId.Should().Be(Owner);
        row.Description.Should().Be("Exported the personal data of Dana Levi (10)");
    }

    [Fact]
    public async Task Export_OfOnePerson_IsFiledUnderThePersonsOwnDesk_NotTheViewedDesk()
    {
        _kit.AddUser(Owner, "the-owner", companyId: 1);
        _kit.AddUser(10, "Dana Levi", companyId: 2);

        await ExportPage().OnGetAsync(10);

        _kit.Audit.Entries.Should().ContainSingle().Which.CompanyId.Should().Be(2);
    }

    [Fact]
    public async Task Export_OfAPersonWithNoDesk_FallsBackToTheViewedDesk_AndStillWritesTheRow()
    {
        _kit.AddUser(Owner, "the-owner", companyId: 1);
        _kit.AddUser(10, "Dana Levi", companyId: 0);

        await ExportPage().OnGetAsync(10);

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.CompanyId.Should().BeNull("no explicit desk: the service files the row under the viewed desk, as before");
        row.Description.Should().Be("Exported the personal data of Dana Levi (10)");
    }

    [Fact]
    public async Task BatchExport_FilesEachRowUnderTheExportedPersonsOwnDesk()
    {
        _kit.AddUser(Owner, "the-owner", companyId: 1);
        _kit.AddUser(10, "Dana Levi", companyId: 2);
        _kit.AddUser(11, "Eli Katz", companyId: 1);
        var page = ExportPage();
        page.SelectedUserIds = new List<int> { 10, 11 };

        await page.OnPostExportBatchAsync();

        _kit.Audit.Entries.Select(e => (e.SubjectUserId, e.CompanyId)).Should().Equal((10, 2), (11, 1));
    }

    [Fact]
    public async Task Export_OfAMissingPerson_WritesNoRow()
    {
        _kit.AddUser(Owner, "the-owner");

        var result = await ExportPage().OnGetAsync(987);

        result.Should().BeOfType<NotFoundObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task BatchExport_WritesOneRowPerPersonExported_AndNoneForAMissingOne()
    {
        _kit.AddUser(Owner, "the-owner");
        _kit.AddUser(10, "Dana Levi");
        _kit.AddUser(11, "Eli Katz");
        var page = ExportPage();
        page.SelectedUserIds = new List<int> { 10, 987, 11 };

        var result = await page.OnPostExportBatchAsync();

        var file = result.Should().BeOfType<FileContentResult>().Subject;
        file.FileDownloadName.Should().StartWith("BatchUserData_").And.EndWith(".json");
        _kit.Audit.Entries.Select(e => e.SubjectUserId).Should().Equal(10, 11);
        _kit.Audit.Entries.Should().OnlyContain(e => e.Action == "UserDataExported" && e.EntityType == "User" && e.ActorId == Owner);
        _kit.Audit.Entries[0].Description.Should().Be("Exported the personal data of Dana Levi (10) as part of a batch of 2 people");
        _kit.Audit.Entries[1].Description.Should().Be("Exported the personal data of Eli Katz (11) as part of a batch of 2 people");
    }

    [Fact]
    public async Task BatchExport_WithNobodySelected_WritesNoRow()
    {
        _kit.AddUser(Owner, "the-owner");

        var result = await ExportPage().OnPostExportBatchAsync();

        result.Should().BeOfType<PageResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- database console

    private (DatabaseConsoleModel Page, string File) ConsolePage()
    {
        var path = Path.Combine(Path.GetTempPath(), "pts7", $"console-{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var seed = new SqliteConnection($"Data Source={path}"))
        {
            seed.Open();
            using var cmd = seed.CreateCommand();
            cmd.CommandText = "CREATE TABLE T (A TEXT); INSERT INTO T VALUES ('SECRET-RESULT-VALUE'), ('second');";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = $"Data Source={path}" }).Build();
        _kit.Use<IConfiguration>(configuration);
        return (_kit.Page<DatabaseConsoleModel>(Owner), path);
    }

    [Fact]
    public async Task Console_ARunQuery_WritesOneRow_WithTheRowCount_NeverTheQueryOrTheResult()
    {
        var (page, _) = ConsolePage();
        page.Query = "SELECT A FROM T";

        var result = await page.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        page.ResultRows.Should().HaveCount(2, "the page shows its result as before");
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("DatabaseQueryExecuted");
        row.EntityType.Should().Be("Database");
        row.ActorId.Should().Be(Owner);
        row.Description.Should().Be("Ran a read-only query (2 rows returned)");
        row.Details.Should().BeNull();
        (row.Description + row.Details).Should().NotContain("SECRET-RESULT-VALUE").And.NotContain("SELECT A FROM T");
    }

    [Fact]
    public async Task Console_ALongQuery_WritesTheSameShortRow()
    {
        var (page, _) = ConsolePage();
        page.Query = "SELECT A FROM T WHERE A <> '" + new string('x', 900) + "'";

        await page.OnPostAsync();

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Description.Should().Be("Ran a read-only query (2 rows returned)");
        row.Details.Should().BeNull();
    }

    private const string SentinelEmail = "sentinel.person@example.test";
    private const string SentinelKey = "sk-SENTINEL-KEY-4F9A71C2";

    /// <summary>
    /// I-2 (batch 3 review): whatever the Owner typed never reaches a row that a desk manager reads - not the row's fields, not the
    /// desk audit page, not its CSV. The row is stored under the VIEWED desk, so it is rendered here through the real desk page and CSV.
    /// </summary>
    private async Task AssertNeverInTheRowOrItsCsvAsync()
    {
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        var fields = string.Join("|", row.Action, row.EntityType, row.EntityId, row.Description, row.Details, row.SubjectUserId);
        fields.Should().NotContain(SentinelEmail).And.NotContain(SentinelKey).And.NotContain("sentinel", because: "the row carries no part of the typed SQL");

        await using var world = await AuditPagesWorld.CreateAsync();
        await world.AddAuditAsync(companyId: 1, description: row.Description, action: row.Action, entityType: row.EntityType, details: row.Details);
        var csv = AuditPagesWorld.CsvOf(await world.AdminPage().OnGetExportCsvAsync()).Text;
        csv.Should().Contain(row.Description, "the row did reach the file, so the check below is not vacuous");
        csv.Should().NotContain(SentinelEmail).And.NotContain(SentinelKey);
        var page = world.AdminPage();
        await page.OnGetAsync();
        page.DescriptionFor(page.AuditLogs.Single()).Should().NotContain(SentinelEmail).And.NotContain(SentinelKey);
    }

    [Fact]
    public async Task Console_ARunQueryWithATypedEmailAndKey_NeverPutsThemInTheRowOrItsCsv()
    {
        var (page, _) = ConsolePage();
        page.Query = $"SELECT A FROM T WHERE A = '{SentinelEmail}' OR A = '{SentinelKey}'";

        var result = await page.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        _kit.Audit.Entries.Should().ContainSingle().Which.Action.Should().Be("DatabaseQueryExecuted");
        await AssertNeverInTheRowOrItsCsvAsync();
    }

    [Theory]
    [InlineData("UPDATE Users SET PasswordHash = 'sk-SENTINEL-KEY-4F9A71C2' WHERE Email = 'sentinel.person@example.test'")]
    [InlineData("SELECT A FROM T WHERE A = 'sentinel.person@example.test'; SELECT 'sk-SENTINEL-KEY-4F9A71C2'")]
    public async Task Console_ARefusedQueryWithATypedEmailAndKey_NeverPutsThemInTheRowOrItsCsv(string query)
    {
        var (page, _) = ConsolePage();
        page.Query = query;

        var result = await page.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        _kit.Audit.Entries.Should().ContainSingle().Which.Action.Should().Be("DatabaseQueryRefused");
        await AssertNeverInTheRowOrItsCsvAsync();
    }

    [Theory]
    [InlineData("DELETE FROM T")]
    [InlineData("SELECT 1; DROP TABLE T")]
    public async Task Console_ARefusedQuery_WritesOneRefusedRow(string query)
    {
        var (page, _) = ConsolePage();
        page.Query = query;

        var result = await page.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("DatabaseQueryRefused");
        row.EntityType.Should().Be("Database");
        row.ActorId.Should().Be(Owner);
        row.Description.Should().Be("Refused a query that is not a single read-only SELECT");
        row.Details.Should().BeNull();
        row.Description.Should().NotContain(query);
    }

    [Fact]
    public async Task Console_AnEmptyQuery_WritesNoRow()
    {
        var (page, _) = ConsolePage();
        page.Query = "   ";

        await page.OnPostAsync();

        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- seed data

    private SeedDataModel Seed() => _kit.Page<SeedDataModel>(Owner);

    [Fact]
    public async Task SeedGrantTypes_WritesOneRow_WithTheCount_AndASecondRunWritesNone()
    {
        var expected = GrantTypeSeed.GetGrantTypes().Count;

        await Seed().OnPostSeedGrantTypesAsync();
        await Seed().OnPostSeedGrantTypesAsync();   // everything exists: nothing changed

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SeedDataApplied");
        row.EntityType.Should().Be("SeedData");
        row.ActorId.Should().Be(Owner);
        row.Description.Should().Be($"Seeded {expected} grant types");
    }

    [Fact]
    public async Task SeedRoleTemplates_WritesOneRow_WithTheCount()
    {
        await Seed().OnPostSeedGrantTypesAsync();
        _kit.Audit.Entries.Clear();
        var expected = RoleTemplateSeed.GetRoleTemplates().Count;

        await Seed().OnPostSeedRoleTemplatesAsync();

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SeedDataApplied");
        row.Description.Should().Be($"Seeded {expected} role templates with their grants");
    }

    [Fact]
    public async Task SeedFeatureFlags_WritesOneRow_WithTheCount()
    {
        var expected = FeatureFlagSeed.GetFeatureFlags().Count;

        await Seed().OnPostSeedFeatureFlagsAsync();

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SeedDataApplied");
        row.Description.Should().Be($"Seeded {expected} feature flags");
    }

    [Fact]
    public async Task SeedOrganization_WritesOneRow_AndASecondRunWritesNone()
    {
        await Seed().OnPostSeedOrganizationAsync();
        await Seed().OnPostSeedOrganizationAsync();

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SeedDataApplied");
        row.Description.Should().Be("Seeded the organization hierarchy");
    }

    [Fact]
    public async Task SeedAll_WritesOneSummaryRow()
    {
        await Seed().OnPostSeedAllAsync();

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SeedDataApplied");
        row.ActorId.Should().Be(Owner);
        row.Description.Should().Be("Applied all seed data: grant types, role templates, the organization and feature flags");
    }

    // ---------------------------------------------------------------- telemetry cleanup

    [Fact]
    public async Task TelemetryCleanup_WritesOneRow_WithTheCounts()
    {
        _kit.Double<IClientTelemetryService>().Setup(t => t.CleanupOldDataAsync(30)).ReturnsAsync((3, 2, 1));

        await _kit.Page<TelemetryModel>(Owner).OnPostCleanupAsync(30);

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TelemetryCleanedUp");
        row.EntityType.Should().Be("Telemetry");
        row.ActorId.Should().Be(Owner);
        row.Description.Should().Be("Deleted telemetry older than 30 days: 3 events, 2 errors, 1 metrics");
    }

    [Fact]
    public async Task TelemetryCleanup_WithAnInvalidRetention_WritesNoRow()
    {
        await _kit.Page<TelemetryModel>(Owner).OnPostCleanupAsync(0);

        _kit.Audit.Entries.Should().BeEmpty();
    }
}
