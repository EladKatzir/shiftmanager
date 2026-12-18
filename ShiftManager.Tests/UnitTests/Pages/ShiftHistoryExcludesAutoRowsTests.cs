using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftHistoryModel = ShiftManager.Pages.Api.Calendar.ShiftHistoryModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-26 (B3): <c>/Api/Calendar/ShiftHistory</c> ("what happened to my shifts") lists the hand-written rows of the shift-related entities. The
/// automatic capture now ALSO writes <c>Auto:ShiftAssignment:*</c>, <c>Auto:ShiftInstance:*</c>, <c>Auto:Chore:*</c> and <c>Auto:OnDuty:*</c> rows for the
/// same changes (with the same entity type and id): listed here they would double every line of a person's history. The automatic rows stay in the
/// audit pages; the history excludes them, by person and by shift instance alike.
/// </summary>
public sealed class ShiftHistoryExcludesAutoRowsTests
{
    private const int Desk = 1, Viewer = 7, Person = 8, InstanceId = 121;

    private static async Task<SqliteDbContextFixture> SeedAsync()
    {
        var fx = await SqliteDbContextFixture.CreateAsync();
        var db = fx.Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = Desk, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = Viewer, Email = "v@test", DisplayName = "Viewer", CompanyId = Desk, IsActive = true },
            new AppUser { Id = Person, Email = "p@test", DisplayName = "Person", CompanyId = Desk, IsActive = true });

        var at = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        AuditLog Row(string action, string entityType, string description, int minute) => new()
        {
            CompanyId = Desk, UserId = Viewer, SubjectUserId = Person, UserEmail = "v@test", UserDisplayName = "Viewer",
            Action = action, EntityType = entityType, EntityId = InstanceId, Description = description,
            Timestamp = at.AddMinutes(minute), IpAddress = "ip", UserAgent = "ua",
        };
        db.AuditLogs.AddRange(
            Row("ShiftAssigned", "ShiftAssignment", "hand written assignment", 1),
            Row("Auto:ShiftAssignment:Added", "ShiftAssignment", "auto assignment", 2),
            Row("Auto:ShiftInstance:Modified", "ShiftInstance", "auto instance", 3),
            Row("Auto:Chore:Added", "Chore", "auto chore", 4),
            Row("Auto:OnDuty:Deleted", "OnDuty", "auto on duty", 5),
            Row("ChoreCreated", "Chore", "hand written chore", 6),
            Row("DraftCommitted", "DraftSession", "committed draft", 7));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return fx;
    }

    private static async Task<List<string>> HistoryAsync(SqliteDbContextFixture fx, int? userId, int? instanceId)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, Viewer.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
        var model = new ShiftHistoryModel(fx.Db, new Mock<IGrantService>().Object, new Mock<IDirectorService>().Object)
        {
            PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http },
        };

        var result = await model.OnGetAsync(userId, instanceId, 200);

        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.EnumerateArray().Select(e => e.GetProperty("Description").GetString()!).OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public async Task TheHistory_OfAPerson_AndOfAShiftInstance_ListsTheHandWrittenRowsAndNoAutomaticOne()
    {
        await using var fx = await SeedAsync();

        var ofPerson = await HistoryAsync(fx, Person, null);
        var ofInstance = await HistoryAsync(fx, null, InstanceId);

        ofPerson.Should().Equal("hand written assignment", "hand written chore");
        ofInstance.Should().Equal("hand written assignment", "hand written chore");
    }
}
