using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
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
/// Batch-2 review M-5: <c>X-Older-History-Archived: true</c> says "the rest of the history is in the monthly archive". In DryRun the zips
/// exist but the rows are still in the database, and with the mode Off nothing is archived at all, so the header is sent only when the mode
/// is Apply (and an audit archive exists, and the list came back short).
/// </summary>
public sealed class ShiftHistoryArchiveHeaderModeTests
{
    private const string Header = "X-Older-History-Archived";

    private static async Task<SqliteDbContextFixture> SeedAsync(int rows)
    {
        var fx = await SqliteDbContextFixture.CreateAsync();
        fx.Db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        fx.Db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        fx.Db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        fx.Db.Companies.Add(new Company { Id = 1, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 });
        fx.Db.Users.Add(new AppUser { Id = 7, Email = "v@test", DisplayName = "Viewer", CompanyId = 1, IsActive = true });
        for (var i = 0; i < rows; i++)
        {
            fx.Db.AuditLogs.Add(new AuditLog
            {
                CompanyId = 1, UserEmail = "x", UserDisplayName = "x", Action = "Assigned", EntityType = "ShiftAssignment", EntityId = 100,
                Description = "row " + i, Timestamp = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc).AddMinutes(i), IpAddress = "ip", UserAgent = "ua",
            });
        }

        await fx.Db.SaveChangesAsync();
        fx.Db.ChangeTracker.Clear();
        return fx;
    }

    private static HousekeepingSettings Settings(string? mode)
    {
        var values = new Dictionary<string, string?>();
        if (mode is not null)
            values["Housekeeping:Mode"] = mode;
        return new HousekeepingSettings(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), Path.GetTempPath());
    }

    private static async Task<HttpContext> GetAsync(SqliteDbContextFixture fx, bool hasArchive, HousekeepingSettings? settings, int limit = 50)
    {
        var archiver = new Mock<IMonthlyArchiver>();
        archiver.Setup(a => a.HasArchives(HousekeepingTable.AuditLogs)).Returns(hasArchive);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test")),
        };
        var model = new ShiftHistoryModel(fx.Db, new Mock<IGrantService>().Object, new Mock<IDirectorService>().Object, archiver.Object, settings)
        {
            PageContext = new PageContext { HttpContext = http },
        };
        await model.OnGetAsync(null, 100, limit);
        return http;
    }

    [Theory]
    [InlineData("DryRun")]
    [InlineData("Off")]
    [InlineData(null)]
    [InlineData("nonsense")]
    public async Task WhenNothingWasActuallyArchived_NoHeader_EvenIfZipsExist(string? mode)
    {
        await using var fx = await SeedAsync(3);

        var http = await GetAsync(fx, hasArchive: true, Settings(mode));

        http.Response.Headers.ContainsKey(Header).Should().BeFalse("the mode is not Apply: older rows are still in the database");
    }

    [Fact]
    public async Task InApplyMode_AShortList_WithAnAuditArchive_SaysOlderHistoryIsArchived()
    {
        await using var fx = await SeedAsync(3);

        var http = await GetAsync(fx, hasArchive: true, Settings("Apply"));

        http.Response.Headers[Header].ToString().Should().Be("true");
    }

    [Fact]
    public async Task InApplyMode_AFullList_OrNoArchive_NoHeader()
    {
        await using var full = await SeedAsync(5);
        (await GetAsync(full, hasArchive: true, Settings("Apply"), limit: 5)).Response.Headers.ContainsKey(Header).Should().BeFalse();

        await using var none = await SeedAsync(3);
        (await GetAsync(none, hasArchive: false, Settings("Apply"))).Response.Headers.ContainsKey(Header).Should().BeFalse();
    }

    [Fact]
    public async Task WithoutSettings_NoHeader()
    {
        await using var fx = await SeedAsync(3);

        var http = await GetAsync(fx, hasArchive: true, settings: null);

        http.Response.Headers.ContainsKey(Header).Should().BeFalse("without the mode nobody can say the rows were archived");
    }
}
