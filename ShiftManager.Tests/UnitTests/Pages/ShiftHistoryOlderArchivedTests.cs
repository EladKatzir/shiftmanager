using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;
using ShiftHistoryModel = ShiftManager.Pages.Api.Calendar.ShiftHistoryModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-27 (Q25): once old audit months are zipped, a history list that comes back short may be short because the rest is in the monthly
/// archive. The endpoint keeps its body (a bare JSON array: the QA spec and every consumer read it as one) and says so in the response
/// header <c>X-Older-History-Archived: true</c>.
/// </summary>
public sealed class ShiftHistoryOlderArchivedTests
{
    private const string Header = "X-Older-History-Archived";
    private const int Desk = 1, Viewer = 7;

    private static async Task<SqliteDbContextFixture> SeedAsync(int shiftRows)
    {
        var fx = await SqliteDbContextFixture.CreateAsync();
        fx.Db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        fx.Db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        fx.Db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        fx.Db.Companies.Add(new Company { Id = Desk, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 });
        fx.Db.Users.Add(new AppUser { Id = Viewer, Email = "v@test", DisplayName = "Viewer", CompanyId = Desk, IsActive = true });
        for (var i = 0; i < shiftRows; i++)
        {
            fx.Db.AuditLogs.Add(new AuditLog
            {
                CompanyId = Desk, UserEmail = "x", UserDisplayName = "x", Action = "Assigned", EntityType = "ShiftAssignment", EntityId = 100,
                Description = "row " + i, Timestamp = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc).AddMinutes(i), IpAddress = "ip", UserAgent = "ua",
            });
        }

        await fx.Db.SaveChangesAsync();
        fx.Db.ChangeTracker.Clear();
        return fx;
    }

    private static async Task<(IActionResult Result, HttpContext Http)> GetAsync(SqliteDbContextFixture fx, IMonthlyArchiver? archiver, int limit)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test")),
        };
        // M-5: the hint is only sent in the Apply mode (ShiftHistoryArchiveHeaderModeTests pins the other modes).
        var apply = new HousekeepingSettings(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Housekeeping:Mode"] = "Apply" }).Build(),
            Path.GetTempPath());
        var model = new ShiftHistoryModel(fx.Db, new Mock<IGrantService>().Object, new Mock<IDirectorService>().Object, archiver, apply)
        {
            PageContext = new PageContext { HttpContext = http },
        };
        return (await model.OnGetAsync(null, 100, limit), http);
    }

    private static Mock<IMonthlyArchiver> Archiver(bool hasAuditArchive)
    {
        var archiver = new Mock<IMonthlyArchiver>();
        archiver.Setup(a => a.HasArchives(HousekeepingTable.AuditLogs)).Returns(hasAuditArchive);
        return archiver;
    }

    [Fact]
    public async Task AShortList_WithAnAuditArchive_SaysOlderHistoryIsArchived_BodyStaysABareArray()
    {
        await using var fx = await SeedAsync(3);

        var (result, http) = await GetAsync(fx, Archiver(true).Object, limit: 50);

        http.Response.Headers[Header].ToString().Should().Be("true");
        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Array);
        doc.RootElement.GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task AFullList_MeansThereIsMoreInTheDatabase_NoHeader()
    {
        await using var fx = await SeedAsync(5);

        var (_, http) = await GetAsync(fx, Archiver(true).Object, limit: 5);

        http.Response.Headers.ContainsKey(Header).Should().BeFalse();
    }

    [Fact]
    public async Task WithNoAuditArchive_NoHeader()
    {
        await using var fx = await SeedAsync(3);

        var (_, http) = await GetAsync(fx, Archiver(false).Object, limit: 50);

        http.Response.Headers.ContainsKey(Header).Should().BeFalse();
    }

    [Fact]
    public async Task WithoutAnArchiver_TheEndpointBehavesAsBefore()
    {
        await using var fx = await SeedAsync(3);

        var (result, http) = await GetAsync(fx, null, limit: 50);

        http.Response.Headers.ContainsKey(Header).Should().BeFalse();
        result.Should().BeOfType<JsonResult>();
    }

    [Fact]
    public async Task AnArchiverThatFails_NeverBreaksTheHistory()
    {
        await using var fx = await SeedAsync(3);
        var archiver = new Mock<IMonthlyArchiver>();
        archiver.Setup(a => a.HasArchives(It.IsAny<HousekeepingTable>())).Throws(new IOException("share is down"));

        var (result, http) = await GetAsync(fx, archiver.Object, limit: 50);

        http.Response.Headers.ContainsKey(Header).Should().BeFalse();
        result.Should().BeOfType<JsonResult>();
    }
}
