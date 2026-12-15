using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftHistoryModel = ShiftManager.Pages.Api.Calendar.ShiftHistoryModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-22 (PD-8): the "history of this person" lookup of <c>/Api/Calendar/ShiftHistory</c> finds a row by the structured
/// <c>AuditLogs.SubjectUserId</c> first and keeps a TIGHTENED text match for the old rows that have no subject.
///
/// The old match was <c>Description.Contains("user 1")</c>, which also matches "user 12", "user 100" ... so the history of
/// user 1 listed the actions on user 12. The tightened match needs the id to end at a boundary: a space, "(", ",", ")" or the
/// end of the description, and the same for the "UserId=" form. Rows written by the actor (<c>UserId</c>) still count.
///
/// Real SQLite (the match is translated to SQL; the InMemory provider would not show a translation problem). The viewer is a
/// plain user of desk A, so a row of desk B stays invisible (tenant scoping unchanged).
/// </summary>
public sealed class ShiftHistorySubjectFilterTests
{
    private const int DeskA = 1, DeskB = 2;
    private const int Viewer = 7, UserOne = 1, UserTwelve = 12, UserOfB = 20;

    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private static async Task<SqliteDbContextFixture> SeedAsync()
    {
        var fx = await SqliteDbContextFixture.CreateAsync();
        var db = fx.Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = DeskA, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 },
            new Company { Id = DeskB, Name = "B", Slug = "b", DisplayName = "B", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = Viewer, Email = "v@test", DisplayName = "Viewer", CompanyId = DeskA, IsActive = true },
            new AppUser { Id = UserOne, Email = "one@test", DisplayName = "One", CompanyId = DeskA, IsActive = true },
            new AppUser { Id = UserTwelve, Email = "twelve@test", DisplayName = "Twelve", CompanyId = DeskA, IsActive = true },
            new AppUser { Id = UserOfB, Email = "b@test", DisplayName = "OfB", CompanyId = DeskB, IsActive = true });

        var n = 0;
        AuditLog Row(string description, int company = DeskA, int? subject = null, int? actor = null, string entityType = "ShiftAssignment")
        {
            n++;
            return new AuditLog
            {
                CompanyId = company, UserId = actor, SubjectUserId = subject, UserEmail = "x", UserDisplayName = "x",
                Action = "A" + n, EntityType = entityType, EntityId = n, Description = description,
                Timestamp = T0.AddMinutes(n), IpAddress = "ip", UserAgent = "ua"
            };
        }

        db.AuditLogs.AddRange(
            Row("structured-1: Assigned One (1) to Early 2026-12-15 (121)", subject: UserOne),
            Row("structured-12: Assigned Twelve (12) to Early 2026-12-15 (121)", subject: UserTwelve),
            Row("legacy-12: Assigned user 12 to shift instance 126"),
            Row("legacy-1: Assigned user 1 to shift instance 126"),
            Row("legacy-1-end: Unassigned user 1"),
            Row("legacy-12-end: Unassigned user 12"),
            Row("legacy-1-space: Created chore 'x' for user 1 on 2026-01-01 via calendar quick-add"),
            Row("legacy-1-paren: Replaced shift for user 1(One)"),
            Row("legacy-12-comma: Replaced shift for user 12, then more"),
            Row("legacy-userid-1: moved UserId=1;from=1;to=2"),
            Row("legacy-userid-12: moved UserId=12;from=1;to=2"),
            Row("legacy-userid-1-end: moved shift of UserId=1"),
            Row("legacy-user-100: Assigned user 100 to shift instance 5"),
            Row("by-actor-1: something done by user one", actor: UserOne),
            Row("other-entity-type: structured but not a shift row", subject: UserOne, entityType: "Settings"),
            Row("other-desk: Assigned user 1 on desk B", company: DeskB, subject: UserOne));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return fx;
    }

    private static async Task<List<string>> HistoryOfAsync(SqliteDbContextFixture fx, int userId)
    {
        var grants = new Mock<IGrantService>();   // no AdminAccess, no DirectorHubAccess: a plain user of his own desk
        var directors = new Mock<IDirectorService>();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, Viewer.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
        var model = new ShiftHistoryModel(fx.Db, grants.Object, directors.Object)
        {
            PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http }
        };

        var result = await model.OnGetAsync(userId, null, 200);

        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.EnumerateArray()
            .Select(e => e.GetProperty("Description").GetString()!.Split(':')[0])
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public async Task HistoryOfUser1_FindsTheStructuredRows_AndOnlyTheLegacyRowsThatNameUser1()
    {
        await using var fx = await SeedAsync();

        var found = await HistoryOfAsync(fx, UserOne);

        found.Should().BeEquivalentTo(new[]
        {
            "structured-1", "legacy-1", "legacy-1-end", "legacy-1-space", "legacy-1-paren",
            "legacy-userid-1", "legacy-userid-1-end", "by-actor-1"
        });
        found.Should().NotContain("legacy-12").And.NotContain("legacy-12-end").And.NotContain("legacy-12-comma")
            .And.NotContain("legacy-userid-12").And.NotContain("legacy-user-100").And.NotContain("structured-12");
    }

    [Fact]
    public async Task HistoryOfUser12_DoesNotPickUpUser1_OrUser100()
    {
        await using var fx = await SeedAsync();

        var found = await HistoryOfAsync(fx, UserTwelve);

        found.Should().BeEquivalentTo(new[]
        {
            "structured-12", "legacy-12", "legacy-12-end", "legacy-12-comma", "legacy-userid-12"
        });
    }

    [Fact]
    public async Task ARowWithTheStructuredSubject_IsFoundWithoutAnyTextToMatch()
    {
        await using var fx = await SeedAsync();

        var found = await HistoryOfAsync(fx, UserOne);

        found.Should().Contain("structured-1", "its description ('Assigned One (1) ...') names no 'user 1' token at all");
    }

    [Fact]
    public async Task RowsOfAnotherDeskAndOfOtherEntityTypes_StayOutOfTheHistory()
    {
        await using var fx = await SeedAsync();

        var found = await HistoryOfAsync(fx, UserOne);

        found.Should().NotContain("other-desk").And.NotContain("other-entity-type");
    }
}
