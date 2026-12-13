using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using DeleteDayNoteModel = ShiftManager.Pages.Api.Calendar.DeleteDayNoteModel;
using QuickAddDayNoteModel = ShiftManager.Pages.Api.Calendar.QuickAddDayNoteModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-03 (D15, AC 21 part; 05 section 6, MIG-04): with the annotation switch ON the legacy day-note create endpoint
/// <c>POST /Api/Calendar/QuickAddDayNote</c> writes nothing. Quick Entry's "Add day note" now opens the header Free Text
/// editor (or Add note), so a browser tab still running the old script gets 400 <c>LEGACY_WRITE_DISABLED</c> with the
/// localized reload message (the status the old client shows verbatim) - the same answer, helper shape and resx key
/// as <c>QuickAddTextEntry</c> (CH-01) and the Overview save (OV-01); no new resx key.
///
/// With the switch OFF (or in a container that has no switch service) the endpoint is exactly today's: 200 with the same
/// bytes and one row. The legacy A chips keep rendering and deleting with the switch on: <c>DeleteDayNote</c> has no switch
/// dependency at all.
/// </summary>
public sealed class QuickAddDayNoteLegacyGateTests
{
    private const int Caller = 7;
    private static readonly string TomorrowIso = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");

    private static string Body(string? text = "Fire drill 10:00") =>
        JsonSerializer.Serialize(new { date = TomorrowIso, text, moleculeId = 1, jobTypeId = 1, tabId = (int?)null });

    private sealed class MutableSwitch : IAnnotationFeature
    {
        public bool On { get; set; }

        public Task<bool> IsEnabledAsync() => Task.FromResult(On);
    }

    private sealed record Harness(
        QuickAddDayNoteModel Model, Mock<IAuditLogService> Audit, Mock<ICalendarNotificationService> Notifications,
        Mock<IGrantService> Grants);

    private static async Task<SqliteDbContextFixture> SeedAsync()
    {
        var f = await SqliteDbContextFixture.CreateAsync();
        var db = f.Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A1", DisplayName = "A1" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = 1, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 });
        db.Users.Add(new AppUser { Id = Caller, Email = "c@test", DisplayName = "Caller", CompanyId = 1, IsActive = true });
        db.JobTypes.Add(new JobType { Id = 1, AreaId = 1, Name = "Alhut", DisplayName = "Alhut", IsActive = true, SortOrder = 1 });
        await db.SaveChangesAsync();
        return f;
    }

    private static Harness Make(AppDbContext db, string body, bool strictGrants, IAnnotationFeature? feature, bool canWriteNotes = true)
    {
        var grants = new Mock<IGrantService>(strictGrants ? MockBehavior.Strict : MockBehavior.Default);
        if (!strictGrants)
        {
            grants.Setup(g => g.HasCalendarNotePermissionAsync(Caller)).ReturnsAsync(canWriteNotes);
            grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, "ViewShifts")).ReturnsAsync(new List<int> { 1 });
        }

        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1);

        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var jobTypes = new JobTypeService(db, Mock.Of<IHierarchyService>(), NullLogger<JobTypeService>.Instance, loc.Object);

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Caller.ToString()) }, "test"))
        };
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));

        var audit = new Mock<IAuditLogService>();
        var notifications = new Mock<ICalendarNotificationService>();
        var model = new QuickAddDayNoteModel(
            db, new CalendarDayNoteService(db), audit.Object, grants.Object, jobTypes, notifications.Object, tenant.Object,
            NullLogger<QuickAddDayNoteModel>.Instance, loc.Object, annotationFeature: feature)
        {
            PageContext = new PageContext { HttpContext = http }
        };
        return new Harness(model, audit, notifications, grants);
    }

    private static Task<int> NoteCountAsync(AppDbContext db) => db.CalendarDayNotes.IgnoreQueryFilters().CountAsync();

    private static (int? Status, JsonElement Payload) Read(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        return (json.StatusCode, JsonSerializer.SerializeToElement(json.Value));
    }

    // ---- switch on: refused ------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOn_TheLegacyCreate_Is400LegacyWriteDisabled_WithTheReloadMessage_AndWritesNothing()
    {
        await using var f = await SeedAsync();
        var h = Make(f.Db, Body(), strictGrants: false, new MutableSwitch { On = true });

        var (status, payload) = Read(await h.Model.OnPostAsync());

        status.Should().Be(400);
        payload.GetProperty("success").GetBoolean().Should().BeFalse();
        payload.GetProperty("error").GetString().Should().Be("LEGACY_WRITE_DISABLED");
        payload.GetProperty("message").GetString().Should().Be("LegacyWrite_Disabled", "the localized reload message (the old client shows it verbatim)");
        (await NoteCountAsync(f.Db)).Should().Be(0, "no row");
        h.Audit.VerifyNoOtherCalls();
        h.Notifications.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"date\":\"not a date\"}")]
    [InlineData("{\"date\":\"2026-09-18\",\"text\":\"x\",\"moleculeId\":999,\"jobTypeId\":1}")]
    public async Task WithTheSwitchOn_TheGateAnswersBeforeTheBodyIsLookedAt_AndBeforeAnyCollaborator(string body)
    {
        await using var f = await SeedAsync();
        // Strict grants: any call (permission, molecule reach) throws, which would make this a 500, not the 400 below.
        var h = Make(f.Db, body, strictGrants: true, new MutableSwitch { On = true });

        var (status, payload) = Read(await h.Model.OnPostAsync());

        status.Should().Be(400);
        payload.GetProperty("error").GetString().Should().Be("LEGACY_WRITE_DISABLED");
        (await NoteCountAsync(f.Db)).Should().Be(0);
        h.Grants.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WithTheSwitchOn_ACallerWithoutNotePermission_GetsTheSameGateAnswer_NotA403()
    {
        await using var f = await SeedAsync();
        var h = Make(f.Db, Body(), strictGrants: false, new MutableSwitch { On = true }, canWriteNotes: false);

        var (status, payload) = Read(await h.Model.OnPostAsync());

        status.Should().Be(400, "the old client is told to reload whoever it is; the gate carries no permission oracle");
        payload.GetProperty("error").GetString().Should().Be("LEGACY_WRITE_DISABLED");
    }

    // ---- switch off / no switch service: today's endpoint ------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task WithTheSwitchOff_TheLegacyCreate_StillWorks_WithTodaysExactBytes(bool? switchOn)
    {
        await using var f = await SeedAsync();
        IAnnotationFeature? feature = switchOn is bool on ? new MutableSwitch { On = on } : null;
        var h = Make(f.Db, Body(), strictGrants: false, feature);

        var result = await h.Model.OnPostAsync();

        var json = result.Should().BeOfType<JsonResult>().Subject;
        json.StatusCode.Should().BeNull("a plain 200");
        var note = await f.Db.CalendarDayNotes.IgnoreQueryFilters().SingleAsync();
        note.Text.Should().Be("Fire drill 10:00");
        note.MoleculeId.Should().Be(1);
        note.JobTypeId.Should().Be(1);
        // The bytes of today's response: success, the new note's id and the English message, in this order and nothing else.
        JsonSerializer.Serialize(json.Value).Should().Be("{\"success\":true,\"dayNoteId\":" + note.Id + ",\"message\":\"Day note saved successfully\"}");
        h.Audit.Verify(a => a.LogAsync("DayNoteSaved", "CalendarDayNote", note.Id, It.IsAny<string>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task TheSwitchIsReadOnEveryRequest_TurningItOffRestoresTheLegacyCreate()
    {
        await using var f = await SeedAsync();
        var sw = new MutableSwitch { On = true };

        var refused = Read(await Make(f.Db, Body(), strictGrants: false, sw).Model.OnPostAsync());
        sw.On = false;
        var accepted = Read(await Make(f.Db, Body("after the rollback"), strictGrants: false, sw).Model.OnPostAsync());

        refused.Status.Should().Be(400);
        accepted.Status.Should().BeNull();
        accepted.Payload.GetProperty("success").GetBoolean().Should().BeTrue();
        (await NoteCountAsync(f.Db)).Should().Be(1, "switch off restores A creation (rollback)");
    }

    // ---- the legacy chips keep deleting with the switch on -----------------------------------------------------------

    [Fact]
    public void DeleteDayNote_HasNoSwitchDependency_SoLegacyChipsKeepDeletingWithTheSwitchOn()
    {
        var parameters = typeof(DeleteDayNoteModel).GetConstructors().Single().GetParameters();

        parameters.Select(p => p.ParameterType).Should().NotContain(typeof(IAnnotationFeature),
            "the legacy A delete is deliberately not gated: a note written before the switch went on must stay removable");
    }

    [Fact]
    public async Task ANoteWrittenBeforeTheSwitchWentOn_IsStillDeletedByItsAuthor_WithTheSwitchOn()
    {
        await using var f = await SeedAsync();
        var sw = new MutableSwitch { On = false };
        Read(await Make(f.Db, Body("legacy note"), strictGrants: false, sw).Model.OnPostAsync()).Status.Should().BeNull();
        var noteId = (await f.Db.CalendarDayNotes.IgnoreQueryFilters().SingleAsync()).Id;
        f.Db.ChangeTracker.Clear();
        sw.On = true;     // the switch goes on afterwards; the delete does not look at it

        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasCalendarNotePermissionAsync(Caller)).ReturnsAsync(true);
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, "ViewShifts")).ReturnsAsync(new List<int> { 1 });
        grants.Setup(g => g.HasGrantWithScopeAsync(
                Caller, "AssignShifts", It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(false);
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1);
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Caller.ToString()) }, "test"))
        };
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"noteId\":" + noteId + "}"));
        var delete = new DeleteDayNoteModel(
            f.Db, new CalendarDayNoteService(f.Db), Mock.Of<IAuditLogService>(), grants.Object,
            Mock.Of<ICalendarNotificationService>(), tenant.Object, NullLogger<DeleteDayNoteModel>.Instance, loc.Object)
        {
            PageContext = new PageContext { HttpContext = http }
        };

        var (status, payload) = Read(await delete.OnPostAsync());

        status.Should().BeNull();
        payload.GetProperty("success").GetBoolean().Should().BeTrue();
        (await NoteCountAsync(f.Db)).Should().Be(0);
    }

    // ---- no new resx key ---------------------------------------------------------------------------------------------

    [Fact]
    public void TheGate_ReusesTheExistingReloadMessageKey_AndAddsNone()
    {
        var source = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Api", "Calendar", "QuickAddDayNote.cshtml.cs"));

        source.Should().Contain("\"LegacyWrite_Disabled\"").And.Contain("\"LEGACY_WRITE_DISABLED\"");
        typeof(QuickAddDayNoteModel).GetConstructors().Single().GetParameters().Last().ParameterType
            .Should().Be(typeof(IAnnotationFeature), "the same optional switch parameter as QuickAddTextEntry (CH-01)");
        typeof(QuickAddDayNoteModel).GetConstructors().Single().GetParameters().Last().HasDefaultValue.Should().BeTrue();
    }
}
