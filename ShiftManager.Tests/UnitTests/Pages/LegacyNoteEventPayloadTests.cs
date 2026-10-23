using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using DeleteTextEntryModel = ShiftManager.Pages.Api.Calendar.DeleteTextEntryModel;
using OverviewModel = ShiftManager.Pages.Calendar.OverviewModel;
using QuickAddTextEntryModel = ShiftManager.Pages.Api.Calendar.QuickAddTextEntryModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-11 (RD-02 item 8, AC-09): the legacy note realtime events never carry note text. A SignalR group is wider than
/// the set of people who may read a given cell, so the text must not travel over it. Peers refresh without reading the
/// payload; no client reads <c>Note</c>/<c>Text</c> (the only consumers are <c>calendar-realtime.js</c> pass-throughs and
/// <c>Overview.cshtml</c>'s <c>handleNoteChanged</c>, which ignores the payload).
///
/// Covered: Overview note save (event C, "created" and "updated"), Quick Entry create (event B, "created"); the two
/// delete paths already sent null and are pinned here so they cannot regress. Each event is also serialized the way
/// SignalR's default JSON protocol would, and the text must not appear anywhere in it.
/// </summary>
public sealed class LegacyNoteEventPayloadTests
{
    private const string NoteText = "Dentist appointment 14:00";

    // Fixed once per run: Quick Entry rejects past dates, so one midnight rollover mid-run cannot make it stale.
    private static readonly DateOnly Tomorrow = DateOnly.FromDateTime(DateTime.Today.AddDays(1));

    // ---- Event C: Overview note ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, "created")]
    [InlineData(true, "updated")]
    public async Task OverviewNoteSave_BroadcastsTheChange_WithoutTheNoteText(bool noteAlreadyExisted, string expectedChangeType)
    {
        await using var h = await OverviewNoteSaveHarness.CreateAsync(noteAlreadyExisted);

        var result = await h.Model.OnPostSaveNoteAsync(new OverviewModel.SaveNoteRequest
        {
            UserId = OverviewNoteSaveHarness.TargetUserId, Date = Tomorrow, Note = $"  {NoteText}  "
        });

        ((JsonResult)result).StatusCode.Should().BeNull("the save succeeded, so the broadcast step was reached");
        // The text is not lost: the (trimmed) note is what the page handed to the save call, once.
        h.TextEntries.Verify(
            s => s.SetOverviewNoteAsync(
                OverviewNoteSaveHarness.TargetUserId, Tomorrow, OverviewNoteSaveHarness.CompanyId, NoteText, OverviewNoteSaveHarness.CallerId),
            Times.Once);
        var broadcast = h.NoteEvents.Should().ContainSingle().Subject;
        broadcast.Group.Should().Be(CalendarGroups.Overview(OverviewNoteSaveHarness.CompanyId));
        broadcast.Event.Should().Be(
            new CalendarNoteChangedEvent(OverviewNoteSaveHarness.TargetUserId, Tomorrow, null, expectedChangeType),
            "the event still carries the ids, date and change type; only the text is gone");
        JsonSerializer.Serialize(broadcast.Event).Should().NotContain(NoteText).And.NotContain("Dentist");
    }

    [Fact]
    public async Task OverviewNoteDelete_BroadcastsNoText()
    {
        await using var h = await OverviewNoteSaveHarness.CreateAsync();

        var result = await h.Model.OnPostSaveNoteAsync(new OverviewModel.SaveNoteRequest
        {
            UserId = OverviewNoteSaveHarness.TargetUserId, Date = Tomorrow, Note = "   "
        });

        ((JsonResult)result).StatusCode.Should().BeNull();
        var broadcast = h.NoteEvents.Should().ContainSingle().Subject;
        broadcast.Event.Should().Be(
            new CalendarNoteChangedEvent(OverviewNoteSaveHarness.TargetUserId, Tomorrow, null, "deleted"));
    }

    // ---- Event B: Quick Entry text entry ---------------------------------------------------------------------------

    private const int RowUser = 7;
    private const int TextEntryCompanyId = 1;

    private static async Task SeedTextEntryDeskAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = TextEntryCompanyId, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 });
        db.Users.Add(new AppUser
        {
            Id = RowUser, Email = "u@test", DisplayName = "Row user", CompanyId = TextEntryCompanyId, IsActive = true
        });
        await db.SaveChangesAsync();
    }

    private static DefaultHttpContext HttpFor(int callerId, string jsonBody)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, callerId.ToString(CultureInfo.InvariantCulture)) }, "test"))
        };
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(jsonBody));
        return http;
    }

    private static IStringLocalizer<SharedResources> EchoLocalizer()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return loc.Object;
    }

    private static Mock<ICalendarNotificationService> RecordTextEntryEvents(
        List<(string Group, CalendarTextEntryChangedEvent Event)> sink)
    {
        var notifications = new Mock<ICalendarNotificationService>();
        notifications
            .Setup(n => n.NotifyTextEntryChangedAsync(It.IsAny<string>(), It.IsAny<CalendarTextEntryChangedEvent>()))
            .Callback<string, CalendarTextEntryChangedEvent>((group, evt) => sink.Add((group, evt)))
            .Returns(Task.CompletedTask);
        return notifications;
    }

    [Fact]
    public async Task QuickEntryCreate_BroadcastsTheChange_WithoutTheEntryText()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedTextEntryDeskAsync(f.Db);

        // The caller writes on their own row: allowed by the note grant and the scope check, so the create goes through.
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasCalendarNotePermissionAsync(RowUser)).ReturnsAsync(true);
        grants.Setup(g => g.CanReachUserForNoteAsync(RowUser, RowUser)).ReturnsAsync(true);

        var events = new List<(string Group, CalendarTextEntryChangedEvent Event)>();
        var body = JsonSerializer.Serialize(new { userId = RowUser, date = Tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), text = NoteText });

        var model = new QuickAddTextEntryModel(
            new CalendarTextEntryService(f.Db),
            Mock.Of<IAuditLogService>(),
            grants.Object,
            RecordTextEntryEvents(events).Object,
            Mock.Of<INotificationService>(),
            f.Db,
            NullLogger<QuickAddTextEntryModel>.Instance,
            EchoLocalizer())
        { PageContext = new PageContext { HttpContext = HttpFor(RowUser, body) } };

        var result = await model.OnPostAsync();

        ((JsonResult)result).StatusCode.Should().BeNull("the entry was created, so the broadcast step was reached");
        var created = f.Db.CalendarTextEntries.Should().ContainSingle().Subject;
        created.Text.Should().Be(NoteText, "the text is stored; it just must not be broadcast");

        var broadcast = events.Should().ContainSingle().Subject;
        broadcast.Group.Should().Be(CalendarGroups.Shifts(1, null));
        broadcast.Event.Should().Be(
            new CalendarTextEntryChangedEvent(created.Id, RowUser, Tomorrow, null, "created"),
            "the event still carries the ids, date and change type; only the text is gone");
        JsonSerializer.Serialize(broadcast.Event).Should().NotContain(NoteText).And.NotContain("Dentist");
    }

    [Fact]
    public async Task QuickEntryDelete_BroadcastsNoText()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedTextEntryDeskAsync(f.Db);
        var entry = new CalendarTextEntry
        {
            UserId = RowUser, Date = Tomorrow, Text = NoteText, CompanyId = TextEntryCompanyId, CreatedByUserId = RowUser
        };
        f.Db.CalendarTextEntries.Add(entry);
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        // The row's owner deletes their own entry: no assign-tier check is needed.
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasCalendarNotePermissionAsync(RowUser)).ReturnsAsync(true);

        var events = new List<(string Group, CalendarTextEntryChangedEvent Event)>();

        var model = new DeleteTextEntryModel(
            new CalendarTextEntryService(f.Db),
            Mock.Of<IAuditLogService>(),
            grants.Object,
            RecordTextEntryEvents(events).Object,
            f.Db,
            NullLogger<DeleteTextEntryModel>.Instance,
            EchoLocalizer())
        { PageContext = new PageContext { HttpContext = HttpFor(RowUser, $"{{\"id\":{entry.Id}}}") } };

        var result = await model.OnPostAsync();

        ((JsonResult)result).StatusCode.Should().BeNull("the entry was deleted, so the broadcast step was reached");
        var broadcast = events.Should().ContainSingle().Subject;
        broadcast.Event.Should().Be(
            new CalendarTextEntryChangedEvent(entry.Id, RowUser, Tomorrow, null, "deleted"));
    }
}
