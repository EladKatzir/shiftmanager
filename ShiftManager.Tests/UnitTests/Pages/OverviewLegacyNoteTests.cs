using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// LEG-02: <c>POST /Calendar/Overview?handler=SaveLegacyNote</c> — the Overview writer edits or deletes an EXISTING legacy
/// note ("C") by its id (D13, D17, D40; AC 20 C part; RD-06; DEF-COVR). The brief's list:
/// <list type="bullet">
/// <item>an existing note is edited (200), by the right it always needed — <c>WriteOverviewNotes</c> on the ACTIVE desk;</item>
/// <item>an unknown or missing id is 404 — the handler NEVER creates (no C creation path is left with the switch on);</item>
/// <item>a note of another desk is 404; a desk the caller only sees on Team is read-only (403 — the row-id invariant: the
/// resolver says it is viewable, the writer rule then refuses);</item>
/// <item>the audit row carries the real entity id and NO text (P0-11); the realtime event carries no text either;</item>
/// <item>legacy last-write-wins is kept: the text and <c>UpdatedAt</c> change, the creator stays.</item>
/// </list>
/// Everything runs the REAL services of the annotation world (resolver, roster, grant service, text-entry service, audit log);
/// only the SignalR sender is a recording mock.
/// </summary>
public sealed class OverviewLegacyNoteTests : IAsyncLifetime
{
    private AnnotationEndpointHarness _h = null!;
    private W World => _h.World;
    private readonly List<(string Group, CalendarNoteChangedEvent Event)> _noteEvents = new();

    public async Task InitializeAsync()
    {
        _h = await AnnotationEndpointHarness.CreateAsync();
        _h.Notifications
            .Setup(n => n.NotifyNoteChangedAsync(It.IsAny<string>(), It.IsAny<CalendarNoteChangedEvent>()))
            .Callback<string, CalendarNoteChangedEvent>((group, evt) => _noteEvents.Add((group, evt)))
            .Returns(Task.CompletedTask);
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly DateOnly D = W.D;
    private static readonly DateTime Created = new(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);

    // ---- seeding ---------------------------------------------------------------------------------------------------------

    private int Note(int subject, int author = W.Carol, string text = "Gate code 1234", int? desk = null, DateOnly? date = null,
        CalendarTextEntryType type = CalendarTextEntryType.OverviewNote)
    {
        var entry = new CalendarTextEntry
        {
            UserId = subject, Date = date ?? D, Text = text, CompanyId = desk ?? W.HomeDeskOf(subject), CreatedByUserId = author,
            CreatedAt = Created, EntryType = type
        };
        World.Db.CalendarTextEntries.Add(entry);
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        return entry.Id;
    }

    private CalendarTextEntry Stored(int id)
    {
        World.Db.ChangeTracker.Clear();
        return World.Db.CalendarTextEntries.IgnoreQueryFilters().AsNoTracking().Single(e => e.Id == id);
    }

    private int CountEntries()
    {
        World.Db.ChangeTracker.Clear();
        return World.Db.CalendarTextEntries.IgnoreQueryFilters().Count();
    }

    // ---- requests --------------------------------------------------------------------------------------------------------

    private async Task<IActionResult> SaveAsync(int actor, int id, string note, int? switchedDesk = null, bool? switchOn = null)
    {
        if (switchOn is bool on)
            _h.SwitchOn = on;
        using var caller = World.As(actor, switchedDesk);
        caller.Http.Request.Method = "POST";
        var accessor = new HttpContextAccessor { HttpContext = caller.Http };
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, "L:" + k));
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(() => _h.SwitchOn);
        var model = new OverviewModel(
            db: caller.Db,
            textEntryService: new CalendarTextEntryService(caller.Db),
            grantService: caller.Grants,
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            companyLocalizationService: Mock.Of<ICompanyLocalizationService>(),
            tenantResolver: caller.Tenant,
            auditLogService: new AuditLogService(caller.Db, caller.Tenant, accessor, NullLogger<AuditLogService>.Instance),
            notificationService: _h.Notifications.Object,
            calendarBuilder: Mock.Of<IOverviewCalendarBuilder>(),
            logger: NullLogger<OverviewModel>.Instance,
            annotationFeature: feature.Object,
            scopeResolver: W.Resolver(caller),
            teamRoster: new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        return await model.OnPostSaveLegacyNoteAsync(new OverviewModel.SaveLegacyNoteRequest { Id = id, Note = note });
    }

    private static int StatusOf(IActionResult r) => r switch
    {
        JsonResult json => json.StatusCode ?? 200,
        _ => AnnotationEndpointHarness.StatusOf(r)
    };

    private static string? ErrorOf(IActionResult r) =>
        r is JsonResult json
            ? JsonSerializer.SerializeToElement(json.Value).TryGetProperty("error", out var e) ? e.GetString() : null
            : null;

    private async Task<List<AuditLog>> AuditAsync() => await _h.AuditRowsAsync();

    // ---- 200: an existing note is edited ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TheWriterOfTheActiveDesk_EditsAnExistingNote_200()
    {
        var id = Note(W.Alice, author: W.Bob, text: "old text");

        var result = await SaveAsync(W.PEmployee, id, "  new text  ");

        StatusOf(result).Should().Be(200);
        var stored = Stored(id);
        stored.Text.Should().Be("new text", "trimmed, like SaveNote");
        stored.UpdatedAt.Should().NotBeNull("the edit stamps the last update");
        stored.CreatedByUserId.Should().Be(W.Bob, "last write wins, but the row keeps its creator (no overwrite of the creator)");
        stored.CreatedAt.Should().Be(Created);
        stored.CompanyId.Should().Be(W.Desk1);
        CountEntries().Should().Be(1, "an edit never creates a row");
    }

    [Fact]
    public async Task TheEditOfAnotherWritersNote_IsAllowed_LastWriteWinsIsKept()
    {
        var id = Note(W.Alice, author: W.Bob, text: "mine");

        StatusOf(await SaveAsync(W.PEmployee, id, "colleague one")).Should().Be(200);
        StatusOf(await SaveAsync(W.PLead, id, "colleague two")).Should().Be(200);

        Stored(id).Text.Should().Be("colleague two");
    }

    [Fact]
    public async Task AnEmptyText_DeletesTheExistingNote_LikeTheModalsDeleteDoes()
    {
        var id = Note(W.Alice);

        StatusOf(await SaveAsync(W.PEmployee, id, "   ")).Should().Be(200);

        CountEntries().Should().Be(0);
    }

    [Fact]
    public async Task ADeactivatedPersonsNote_IsEditable_TheDesksOverviewListsThem()
    {
        var id = Note(W.Ina);

        StatusOf(await SaveAsync(W.PEmployee, id, "still here")).Should().Be(200);

        Stored(id).Text.Should().Be("still here");
    }

    // ---- 404: the handler never creates, and the id names a note of the caller's desk -------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(99999)]
    public async Task AMissingOrUnknownId_Is404_AndNothingIsCreated(int id)
    {
        Note(W.Alice);

        var result = await SaveAsync(W.PEmployee, id, "a brand new text");

        StatusOf(result).Should().Be(404);
        CountEntries().Should().Be(1, "SaveLegacyNote refuses creation: only SaveNote's upsert creates, and the switch refuses that");
    }

    [Fact]
    public async Task ANoteOfADeskTheCallerCannotOpen_Is404_AndNotChanged()
    {
        var id = Note(W.Dan, author: W.Dan, text: "untouched");   // Desk3, Molecule 2

        StatusOf(await SaveAsync(W.PEmployee, id, "overwritten")).Should().Be(404);

        Stored(id).Text.Should().Be("untouched");
    }

    [Fact]
    public async Task ANoteOfAnotherProject_Is404()
    {
        var id = Note(W.Pat, author: W.Pat, text: "untouched");

        StatusOf(await SaveAsync(W.PEmployee, id, "overwritten")).Should().Be(404);
        StatusOf(await SaveAsync(W.PP2Manager, Note(W.Alice), "overwritten")).Should().Be(404);

        Stored(id).Text.Should().Be("untouched");
    }

    [Fact]
    public async Task ANoteStampedWithNoDesk_Is404_NotAServerError()
    {
        var id = Note(W.Alice, desk: 0, text: "untouched");

        StatusOf(await SaveAsync(W.PEmployee, id, "overwritten")).Should().Be(404);

        Stored(id).Text.Should().Be("untouched");
    }

    // ---- fix round 1 (M-1): the subject must still belong to the note's desk, like legacy SaveNote's "user in company" gate --------

    private void MoveToDesk(int userId, int desk)
    {
        World.Db.Users.IgnoreQueryFilters().Single(u => u.Id == userId).CompanyId = desk;
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task ANoteOfAPersonWhoMovedToAnotherDesk_IsAnUnknownId_ForTheWriter_404_NothingWritten()
    {
        var id = Note(W.Alice, text: "untouched");   // stamped Desk1, Alice's desk when it was written
        MoveToDesk(W.Alice, W.Desk2);

        var edit = await SaveAsync(W.PEmployee, id, "overwritten");

        StatusOf(edit).Should().Be(404);
        ErrorOf(edit).Should().Be(ErrorOf(await SaveAsync(W.PEmployee, 99999, "overwritten")), "the same answer as an unknown id");
        Stored(id).Text.Should().Be("untouched");
        Stored(id).UpdatedAt.Should().BeNull();
        (await AuditAsync()).Should().BeEmpty();
        _noteEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task ANoteOfAPersonWhoMovedToAnotherDesk_CannotBeDeleted_404_RowKept()
    {
        var id = Note(W.Alice, text: "untouched");
        MoveToDesk(W.Alice, W.Desk2);

        StatusOf(await SaveAsync(W.PEmployee, id, "")).Should().Be(404);

        Stored(id).Text.Should().Be("untouched");
        CountEntries().Should().Be(1);
        (await AuditAsync()).Should().BeEmpty();
        _noteEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task ANoteOfAPersonWhoNoLongerExists_IsAnUnknownId_404_NothingWritten()
    {
        var id = Note(W.Alice, text: "untouched");
        World.Db.Users.Remove(World.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Alice));
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();

        StatusOf(await SaveAsync(W.PEmployee, id, "overwritten")).Should().Be(404);

        Stored(id).Text.Should().Be("untouched");
        (await AuditAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task APersonWhoMovedBackToTheDesk_IsEditableAgain()
    {
        var id = Note(W.Alice, text: "before");
        MoveToDesk(W.Alice, W.Desk2);
        MoveToDesk(W.Alice, W.Desk1);

        StatusOf(await SaveAsync(W.PEmployee, id, "after")).Should().Be(200);

        Stored(id).Text.Should().Be("after");
    }

    [Fact]
    public async Task APersonNote_IsNoOverviewNote_404()
    {
        var id = Note(W.Alice, type: CalendarTextEntryType.QuickEntry, text: "person note");

        StatusOf(await SaveAsync(W.PEmployee, id, "overwritten")).Should().Be(404);

        Stored(id).Text.Should().Be("person note");
    }

    [Fact]
    public async Task ANoteOnAPersonTheTeamPageDoesNotList_IsAnUnknownId_ForATeamViewer()
    {
        var id = Note(W.Ina, text: "untouched");

        StatusOf(await SaveAsync(W.POtherDeskDirector, id, "overwritten")).Should().Be(404, "SEC-1: hidden people are unknown ids, before the 403");
        Stored(id).Text.Should().Be("untouched");
    }

    // ---- 403: a desk the caller sees on Team only is read-only --------------------------------------------------------------------

    [Fact]
    public async Task ATeamVisibleDesk_IsReadOnly_EditIs403_AndNothingChanges()
    {
        var id = Note(W.Alice, text: "untouched");
        World.AddMembership(W.PEmployee, W.Desk2);

        // switched to Desk2, Desk1's Overview is a Team projection for the caller, who holds WriteOverviewNotes
        var result = await SaveAsync(W.PEmployee, id, "overwritten", switchedDesk: W.Desk2);

        StatusOf(result).Should().Be(403);
        Stored(id).Text.Should().Be("untouched");
        (await AuditAsync()).Should().BeEmpty();
        _noteEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task ADirectorOfAnotherDesk_IsReadOnlyOnTheDesksNote_403()
    {
        var id = Note(W.Alice, text: "untouched");

        StatusOf(await SaveAsync(W.POtherDeskDirector, id, "overwritten")).Should().Be(403);

        Stored(id).Text.Should().Be("untouched");
    }

    [Fact]
    public async Task ACallerWithoutTheNoteRight_Is403()
    {
        var id = Note(W.Alice, text: "untouched");
        World.RevokeAll(W.PEmployee, "WriteOverviewNotes");

        StatusOf(await SaveAsync(W.PEmployee, id, "overwritten")).Should().Be(403);

        Stored(id).Text.Should().Be("untouched");
    }

    // ---- the request's own shape ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANoteOver500Characters_Is400_AndNothingChanges()
    {
        var id = Note(W.Alice, text: "untouched");

        var result = await SaveAsync(W.PEmployee, id, new string('x', 501));

        StatusOf(result).Should().Be(400);
        Stored(id).Text.Should().Be("untouched");
    }

    [Fact]
    public async Task ANote_Of500Characters_IsAccepted()
    {
        var id = Note(W.Alice);

        StatusOf(await SaveAsync(W.PEmployee, id, new string('x', 500))).Should().Be(200);
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_TheHandlerDoesNotExist_404()
    {
        var id = Note(W.Alice, text: "untouched");

        StatusOf(await SaveAsync(W.PEmployee, id, "overwritten", switchOn: false)).Should().Be(404);

        Stored(id).Text.Should().Be("untouched");
    }

    [Fact]
    public async Task WithoutAUserInThePrincipal_Is401()
    {
        var id = Note(W.Alice);
        using var caller = World.As(W.PEmployee);
        caller.Http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim("CompanyId", "1") }, "leg02-test"));
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        var model = new OverviewModel(caller.Db, new CalendarTextEntryService(caller.Db), caller.Grants, Mock.Of<ICompanyContext>(),
            Mock.Of<IStringLocalizer<SharedResources>>(), Mock.Of<ICompanyLocalizationService>(), caller.Tenant, Mock.Of<IAuditLogService>(),
            _h.Notifications.Object, Mock.Of<IOverviewCalendarBuilder>(), NullLogger<OverviewModel>.Instance, feature.Object,
            W.Resolver(caller), new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };

        var result = await model.OnPostSaveLegacyNoteAsync(new OverviewModel.SaveLegacyNoteRequest { Id = id, Note = "x" });

        StatusOf(result).Should().Be(401);
    }

    [Fact]
    public async Task AMissingBody_Is400()
    {
        using var caller = World.As(W.PEmployee);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        var model = new OverviewModel(caller.Db, new CalendarTextEntryService(caller.Db), caller.Grants, Mock.Of<ICompanyContext>(),
            Mock.Of<IStringLocalizer<SharedResources>>(), Mock.Of<ICompanyLocalizationService>(), caller.Tenant, Mock.Of<IAuditLogService>(),
            _h.Notifications.Object, Mock.Of<IOverviewCalendarBuilder>(), NullLogger<OverviewModel>.Instance, feature.Object,
            W.Resolver(caller), new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };

        StatusOf(await model.OnPostSaveLegacyNoteAsync(null)).Should().Be(400);
    }

    // ---- the audit row and the realtime event: the real id, never the text (P0-11) -----------------------------------------------------

    [Fact]
    public async Task AnEdit_IsAudited_WithTheRealNoteId_AndNoText()
    {
        var id = Note(W.Alice, text: "old secret text");

        await SaveAsync(W.PEmployee, id, "new secret text");

        var rows = await AuditAsync();
        var row = rows.Should().ContainSingle().Subject;
        row.Action.Should().Be("OverviewNoteUpdated");
        row.EntityType.Should().Be("CalendarTextEntry");
        row.EntityId.Should().Be(id).And.BeGreaterThan(0);
        row.Description.Should().Contain(id.ToString(CultureInfo.InvariantCulture)).And.Contain("2026-12-13")
            .And.Contain(W.Alice.ToString(CultureInfo.InvariantCulture)).And.Contain("15 characters");
        row.Description.Should().NotContain("secret");
        (row.Details ?? "").Should().NotContain("secret");
    }

    [Fact]
    public async Task ADelete_IsAudited_WithTheRealNoteId_AndNoText()
    {
        var id = Note(W.Alice, text: "old secret text");

        await SaveAsync(W.PEmployee, id, "");

        var row = (await AuditAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("OverviewNoteDeleted");
        row.EntityId.Should().Be(id, "unlike SaveNote's delete (entity id 0), the id is known: the row was loaded by it");
        row.Description.Should().NotContain("secret");
    }

    [Fact]
    public async Task TheRealtimeEvent_NamesThePersonAndDay_AndCarriesNoText()
    {
        var id = Note(W.Alice);

        await SaveAsync(W.PEmployee, id, "a new secret text");

        var (group, evt) = _noteEvents.Should().ContainSingle().Subject;
        group.Should().Be(CalendarGroups.Overview(W.Desk1));
        evt.UserId.Should().Be(W.Alice);
        evt.Date.Should().Be(D);
        evt.ChangeType.Should().Be("updated");
        JsonSerializer.Serialize(evt).Should().NotContain("secret");
    }

    [Fact]
    public async Task ADelete_SendsTheDeletedChange()
    {
        var id = Note(W.Alice);

        await SaveAsync(W.PEmployee, id, "");

        _noteEvents.Should().ContainSingle().Which.Event.ChangeType.Should().Be("deleted");
    }

    [Fact]
    public async Task ARefusedRequest_WritesNoAudit_AndSendsNoEvent()
    {
        var id = Note(W.Alice);

        await SaveAsync(W.PEmployee, 99999, "x");
        await SaveAsync(W.POtherDeskDirector, id, "x");
        await SaveAsync(W.Dan, id, "x");

        (await AuditAsync()).Should().BeEmpty();
        _noteEvents.Should().BeEmpty();
    }

    // ---- SaveNote is untouched: it still edits and refuses creation -----------------------------------------------------------------------

    [Fact]
    public async Task TheHandlerAndSaveNote_ShareTheServiceButNotTheCreationPath()
    {
        // the id-based service calls only touch an existing overview note of that desk
        using var caller = World.As(W.PEmployee);
        var service = new CalendarTextEntryService(caller.Db);
        var id = Note(W.Alice, text: "old");

        (await service.UpdateOverviewNoteByIdAsync(99999, W.Desk1, "x")).Should().BeNull();
        (await service.UpdateOverviewNoteByIdAsync(id, W.Desk2, "x")).Should().BeNull("another desk's id is not this desk's note");
        (await service.DeleteOverviewNoteByIdAsync(id, W.Desk2)).Should().BeFalse();
        var personNote = Note(W.Alice, type: CalendarTextEntryType.QuickEntry);
        (await service.UpdateOverviewNoteByIdAsync(personNote, W.Desk1, "x")).Should().BeNull("a person note is no overview note");
        (await service.DeleteOverviewNoteByIdAsync(personNote, W.Desk1)).Should().BeFalse();

        var updated = await service.UpdateOverviewNoteByIdAsync(id, W.Desk1, "new");
        updated.Should().NotBeNull();
        updated!.Text.Should().Be("new");
        updated.UpdatedAt.Should().NotBeNull();
        (await service.DeleteOverviewNoteByIdAsync(id, W.Desk1)).Should().BeTrue();
        (await service.DeleteOverviewNoteByIdAsync(id, W.Desk1)).Should().BeFalse("already gone");
    }
}
