using System.Globalization;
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
using ShiftManager.Models.Api.Dto;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Services.Remediation;
using ShiftManager.Tests.Helpers;
using Xunit;
using PublicOnDutyModel = ShiftManager.Pages.Public.OnDutyModel;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// OD-02 (RD-01, DEF-OCRT): a duty change reaches the peers who have the On-Call calendar of that area open. Every duty writer
/// of the P0-07 inventory sends ONE <c>OnCallChanged</c> to <c>oncall-{area}</c> after its write is committed, through
/// <see cref="IOnCallBroadcaster"/>:
/// <list type="bullet">
/// <item>switch on (FF_CALENDAR_ANNOTATIONS): exactly one event, to the group of the area whose calendar lists the duty's person
/// (the person's home desk, its molecule, its area), carrying ids, date, type and change type - never the duty's notes;</item>
/// <item>switch off: nothing is sent and the writer sends no extra database command;</item>
/// <item>a failed send is swallowed and logged: the write has already happened and still reports success;</item>
/// <item>a write that is refused or changes nothing sends nothing.</item>
/// </list>
/// Writers: <c>CreateForActorAsync</c> / <c>CancelForActorAsync</c> (and through them QuickAddOnDuty, DeleteOnDuty and
/// Public/OnDuty), REST <c>OnDutyApiService</c> create / update / delete, <c>DutyRotationService</c>, and the draft-duty reconciler
/// (one event per area per commit, sent by the lifecycle after its transaction committed - never one per write inside it).
/// Real SQLite, real <see cref="OnDutyService"/> and <see cref="GrantService"/> (<see cref="OnDutyScopeWorld"/>), a recording hub.
/// </summary>
public sealed class OnCallBroadcastTests
{
    private static readonly DateOnly D = new(2027, 1, 12);
    private static readonly DateOnly D2 = new(2027, 1, 13);
    private const int Hakam = (int)OnDutyType.Hakam;
    private const string SecretNote = "SECRET-NOTE-sam-is-sick-again";
    private static readonly string[] ThreeAreaGroups = { "oncall-1", "oncall-2", "oncall-3" };

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static void ShouldBeOneEvent(OnCallBroadcastKit kit, string group, string changeType, int onDutyId, int userId, DateOnly date,
        OnDutyType type = OnDutyType.Hakam)
    {
        var sent = kit.Hub.OnCall.Should().ContainSingle("exactly one OnCallChanged per write").Subject;
        sent.Group.Should().Be(group);
        sent.InTransaction.Should().BeFalse("it is sent after the database commit, never inside the writer's transaction");
        sent.Event.Should().Be(new CalendarOnCallChangedEvent(onDutyId, userId, null, date, (int)type, type.ToString(), changeType));
        kit.Hub.Other.Should().Be(0, "no other kind of event");
        Json(sent.Event).Should().NotContain(SecretNote, "the event carries no note text").And.NotContain("Auto-assigned");
    }

    // =========================================================================================================
    // The broadcaster itself
    // =========================================================================================================

    [Fact]
    public async Task Notify_SwitchOn_SendsExactlyOneEvent_ToTheGroupOfTheArea()
    {
        using var kit = new OnCallBroadcastKit();
        var evt = new CalendarOnCallChangedEvent(7, W.UserA, null, D, Hakam, "Hakam", "assigned");

        await kit.Broadcaster.NotifyAsync(W.Area2, evt);

        kit.Hub.OnCall.Should().ContainSingle().Which.Should().Be(("oncall-2", evt, false));
        kit.Hub.Other.Should().Be(0);
    }

    [Fact]
    public async Task Notify_SwitchOff_SendsNothing()
    {
        using var kit = new OnCallBroadcastKit(switchOn: false);

        await kit.Broadcaster.NotifyAsync(W.Area1, new CalendarOnCallChangedEvent(7, W.UserA, null, D, Hakam, "Hakam", "assigned"));

        kit.Hub.Attempts.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task Notify_WithoutAnArea_SendsNothing(int areaId)
    {
        using var kit = new OnCallBroadcastKit();

        await kit.Broadcaster.NotifyAsync(areaId, new CalendarOnCallChangedEvent(7, W.UserA, null, D, Hakam, "Hakam", "assigned"));

        kit.Hub.Attempts.Should().Be(0, "there is no group of area 0");
    }

    [Fact]
    public async Task Notify_AFailingSend_IsSwallowed()
    {
        using var kit = new OnCallBroadcastKit(hubFails: true);

        var act = () => kit.Broadcaster.NotifyAsync(W.Area1, new CalendarOnCallChangedEvent(7, W.UserA, null, D, Hakam, "Hakam", "assigned"));

        await act.Should().NotThrowAsync("the write is already committed: a dead hub is logged, not turned into an error");
        kit.Hub.Attempts.Should().Be(1);
    }

    [Theory]
    [InlineData(W.UserA, 1)]
    [InlineData(W.UserB, 1)]
    [InlineData(W.UserC, 2)]
    [InlineData(W.UserP2, 3)]
    [InlineData(W.MultiDesk, 2)]   // the HOME desk decides (DeskC), not the extra CompanyMembership
    public async Task NotifyDuty_GoesToTheAreaOfThePersonsHomeDesk(int userId, int expectedArea)
    {
        using var kit = new OnCallBroadcastKit();
        var duty = new OnDuty { Id = 41, UserId = userId, Date = D, Type = OnDutyType.Lead, Notes = SecretNote };

        await kit.Broadcaster.NotifyDutyAsync(duty, "updated");

        var sent = kit.Hub.OnCall.Should().ContainSingle().Subject;
        sent.Group.Should().Be("oncall-" + expectedArea.ToString(CultureInfo.InvariantCulture));
        sent.Event.Should().Be(new CalendarOnCallChangedEvent(41, userId, null, D, (int)OnDutyType.Lead, "Lead", "updated"));
        Json(sent.Event).Should().NotContain(SecretNote);
    }

    [Theory]
    [InlineData(W.Deskless)]    // no home desk
    [InlineData(W.DeletedUser)] // no user row
    public async Task NotifyDuty_ForAPersonWithoutAnArea_SendsNothing(int userId)
    {
        using var kit = new OnCallBroadcastKit();

        await kit.Broadcaster.NotifyDutyAsync(new OnDuty { Id = 1, UserId = userId, Date = D, Type = OnDutyType.Hakam }, "assigned");

        kit.Hub.Attempts.Should().Be(0, "no On-Call calendar lists this person, so no group is waiting for it");
    }

    [Fact]
    public async Task NotifyDuty_AFailingSend_IsSwallowed()
    {
        using var kit = new OnCallBroadcastKit(hubFails: true);

        var act = () => kit.Broadcaster.NotifyDutyAsync(new OnDuty { Id = 1, UserId = W.UserA, Date = D, Type = OnDutyType.Hakam }, "assigned");

        await act.Should().NotThrowAsync();
        kit.Hub.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task WithTheSwitchOff_TheBroadcasterSendsNoCommandToTheDatabase_AndWithItOn_OneLookup()
    {
        using var world = OnDutyScopeWorld.Create();
        var counter = new AnnotationQueryCounter();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(world.Connection).AddInterceptors(counter).Options);
        var hub = new RecordingCalendarNotifications();
        var duty = new OnDuty { Id = 1, UserId = W.UserA, Date = D, Type = OnDutyType.Hakam };

        var off = new OnCallBroadcaster(hub, new ChoresPageHarness.FixedSwitch(false), db, NullLogger<OnCallBroadcaster>.Instance);
        await off.NotifyDutyAsync(duty, "assigned");
        (await off.ResolveAreaAsync(W.UserA)).Should().BeNull("with the switch off nothing is resolved either");
        counter.Commands.Should().BeEmpty("the switch is read first: with it off a writer pays nothing");
        hub.Attempts.Should().Be(0);

        var on = new OnCallBroadcaster(hub, new ChoresPageHarness.FixedSwitch(true), db, NullLogger<OnCallBroadcaster>.Instance);
        await on.NotifyDutyAsync(duty, "assigned");
        counter.Commands.Should().HaveCount(1, "one lookup: the area of the person's home desk");
        hub.OnCall.Should().ContainSingle();
    }

    // =========================================================================================================
    // Writer 1/2: OnDutyService.CreateForActorAsync / CancelForActorAsync
    // =========================================================================================================

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, "oncall-1")]
    [InlineData(W.Assigner, W.UserA, "oncall-1")]
    [InlineData(W.Admin, W.UserC, "oncall-2")]
    [InlineData(W.Admin, W.UserP2, "oncall-3")]
    public async Task Create_SwitchOn_SendsOneEvent_ToTheAssigneesArea_WithoutNotes(int actor, int assignee, string group)
    {
        using var kit = new OnCallBroadcastKit();

        var (success, _, duty, _, _) = await kit.OnDuty().CreateForActorAsync(actor, assignee, D, OnDutyType.Hakam, notes: SecretNote);

        success.Should().BeTrue();
        ShouldBeOneEvent(kit, group, "assigned", duty!.Id, assignee, D);
    }

    [Fact]
    public async Task Create_SwitchOff_SendsNothing_AndStillWrites()
    {
        using var kit = new OnCallBroadcastKit(switchOn: false);

        var (success, _, _, _, _) = await kit.OnDuty().CreateForActorAsync(W.AreaEditor, W.UserA, D, OnDutyType.Hakam, notes: SecretNote);

        success.Should().BeTrue();
        (await kit.World.HasActiveDutyAsync(W.UserA, D)).Should().BeTrue();
        kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Create_AFailedSend_DoesNotFailTheWrite()
    {
        using var kit = new OnCallBroadcastKit(hubFails: true);

        var (success, message, duty, _, _) = await kit.OnDuty().CreateForActorAsync(W.AreaEditor, W.UserA, D, OnDutyType.Hakam);

        success.Should().BeTrue("the row is committed: the failed notification is only logged");
        message.Should().Be("On-duty assignment created successfully.");
        duty.Should().NotBeNull();
        (await kit.World.HasActiveDutyAsync(W.UserA, D)).Should().BeTrue();
        kit.Hub.Attempts.Should().Be(1, "the send was attempted");
    }

    [Fact]
    public async Task Create_ARefusedWrite_SendsNothing()
    {
        using var kit = new OnCallBroadcastKit();

        var (success, _, _, _, _) = await kit.OnDuty().CreateForActorAsync(W.AreaEditor, W.UserC, D, OnDutyType.Hakam); // Area 2: out of scope

        success.Should().BeFalse();
        kit.Hub.Attempts.Should().Be(0);
    }

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, "oncall-1")]
    [InlineData(W.Admin, W.UserP2, "oncall-3")]
    public async Task Cancel_SwitchOn_SendsOneEvent_ToTheDutysPersonsArea(int actor, int dutyOwner, string group)
    {
        using var kit = new OnCallBroadcastKit();
        var id = await kit.World.AddLiveDutyAsync(dutyOwner, D);

        var (success, _) = await kit.OnDuty().CancelForActorAsync(actor, id);

        success.Should().BeTrue();
        ShouldBeOneEvent(kit, group, "unassigned", id, dutyOwner, D);
    }

    [Fact]
    public async Task Cancel_SwitchOff_SendsNothing_AndStillWrites()
    {
        using var kit = new OnCallBroadcastKit(switchOn: false);
        var id = await kit.World.AddLiveDutyAsync(W.UserA, D);

        (await kit.OnDuty().CancelForActorAsync(W.AreaEditor, id)).Success.Should().BeTrue();

        (await kit.World.IsActiveDutyAsync(id)).Should().BeFalse();
        kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Cancel_AFailedSend_DoesNotFailTheWrite()
    {
        using var kit = new OnCallBroadcastKit(hubFails: true);
        var id = await kit.World.AddLiveDutyAsync(W.UserA, D);

        var (success, message) = await kit.OnDuty().CancelForActorAsync(W.AreaEditor, id);

        success.Should().BeTrue();
        message.Should().Be("On-duty assignment canceled successfully.");
        (await kit.World.IsActiveDutyAsync(id)).Should().BeFalse();
        kit.Hub.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task Cancel_ARefusedOrRepeatedOrUnknownCancel_SendsNothing()
    {
        using var kit = new OnCallBroadcastKit();
        var outOfScope = await kit.World.AddLiveDutyAsync(W.UserC, D);
        var mine = await kit.World.AddLiveDutyAsync(W.UserA, D);

        (await kit.OnDuty().CancelForActorAsync(W.AreaEditor, outOfScope)).Success.Should().BeFalse("area 2 is out of scope");
        (await kit.OnDuty().CancelForActorAsync(W.AreaEditor, 424242)).Success.Should().BeFalse("unknown id");
        kit.Hub.Attempts.Should().Be(0);

        (await kit.OnDuty().CancelForActorAsync(W.AreaEditor, mine)).Success.Should().BeTrue();
        (await kit.OnDuty().CancelForActorAsync(W.AreaEditor, mine)).Success.Should().BeFalse("already canceled");
        kit.Hub.OnCall.Should().ContainSingle("the repeated cancel changed nothing");
    }

    // ---- the page handlers that call those two methods ---------------------------------------------------------------

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return loc.Object;
    }

    private static DefaultHttpContext Http(int actor, string? jsonBody = null)
    {
        var http = new DefaultHttpContext { User = W.Principal(actor, W.HomeDeskOf(actor)) };
        if (jsonBody != null)
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(jsonBody));
        return http;
    }

    private static int StatusOf(IActionResult r) => ((JsonResult)r).StatusCode ?? 200;

    [Fact]
    public async Task QuickAddOnDuty_TheHandler_SendsOneEvent()
    {
        using var kit = new OnCallBroadcastKit();
        var future = DateOnly.FromDateTime(DateTime.Today.AddDays(10));
        var http = Http(W.AreaEditor, $"{{\"assigneeId\":{W.UserA},\"date\":\"{future:yyyy-MM-dd}\",\"onDutyType\":0,\"moleculeId\":1}}");
        var model = new QuickAddOnDutyModel(kit.OnDuty(http), Mock.Of<INotificationService>(), Mock.Of<IAuditLogService>(),
            NullLogger<QuickAddOnDutyModel>.Instance, Localizer(), Mock.Of<IFailureRemediationService>())
        { PageContext = new PageContext { HttpContext = http } };

        StatusOf(await model.OnPostAsync()).Should().Be(200);

        var sent = kit.Hub.OnCall.Should().ContainSingle().Subject;
        sent.Group.Should().Be("oncall-1");
        sent.Event.ChangeType.Should().Be("assigned");
        sent.Event.PrimaryUserId.Should().Be(W.UserA);
        sent.Event.Date.Should().Be(future);
    }

    [Fact]
    public async Task DeleteOnDuty_TheHandler_SendsOneEvent_AndARefusedOneSendsNone()
    {
        using var kit = new OnCallBroadcastKit();
        var mine = await kit.World.AddLiveDutyAsync(W.UserA, D);
        var theirs = await kit.World.AddLiveDutyAsync(W.UserC, D);

        async Task<int> DeleteAsync(int id)
        {
            var http = Http(W.AreaEditor, $"{{\"id\":{id}}}");
            var model = new DeleteOnDutyModel(kit.OnDuty(http), Mock.Of<INotificationService>(), Mock.Of<IAuditLogService>(),
                NullLogger<DeleteOnDutyModel>.Instance, Localizer())
            { PageContext = new PageContext { HttpContext = http } };
            return StatusOf(await model.OnPostAsync());
        }

        (await DeleteAsync(theirs)).Should().Be(403);
        kit.Hub.Attempts.Should().Be(0);
        (await DeleteAsync(mine)).Should().Be(200);

        var sent = kit.Hub.OnCall.Should().ContainSingle().Subject;
        sent.Group.Should().Be("oncall-1");
        sent.Event.Should().Be(new CalendarOnCallChangedEvent(mine, W.UserA, null, D, Hakam, "Hakam", "unassigned"));
    }

    [Fact]
    public async Task PublicOnDuty_Create_TheHandler_SendsOneEvent()
    {
        using var kit = new OnCallBroadcastKit();
        var http = Http(W.AreaEditor);
        var busy = new Mock<IBusyUserService>();
        busy.Setup(b => b.GetBusyUsersAsync(It.IsAny<DateOnly>(), It.IsAny<TimeOnly>(), It.IsAny<TimeOnly>(), It.IsAny<int?>()))
            .ReturnsAsync(new Dictionary<int, BusyStatus>());
        var model = new PublicOnDutyModel(kit.OnDuty(http), Mock.Of<INotificationService>(), Mock.Of<IAuditLogService>(), busy.Object,
            NullLogger<PublicOnDutyModel>.Instance, kit.World.Db, Localizer())
        { PageContext = new PageContext { HttpContext = http } };
        model.AssigneeId = W.UserA;
        model.OnDutyDate = D;
        model.OnDutyType = OnDutyType.Hakam;

        await model.OnPostCreateOnDutyAsync();

        kit.Hub.OnCall.Should().ContainSingle().Which.Group.Should().Be("oncall-1");
    }

    // =========================================================================================================
    // Writer 3: REST OnDutyApiService create / update / delete
    // =========================================================================================================

    private static CreateOnDutyDto CreateDto(int userId, int dayOffset = 0) => new()
    {
        UserId = userId,
        Date = D.AddDays(dayOffset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Type = "Hakam",
        Notes = SecretNote
    };

    [Fact]
    public async Task Rest_Create_SwitchOn_SendsOneEvent_WithoutNotes()
    {
        using var kit = new OnCallBroadcastKit();

        var (dto, error) = await kit.Api().CreateOnDutyAsync(W.AreaEditor, CreateDto(W.UserA));

        error.Should().BeNull();
        ShouldBeOneEvent(kit, "oncall-1", "assigned", dto!.Id, W.UserA, D);
    }

    [Fact]
    public async Task Rest_Update_SwitchOn_SendsOneEvent_WithoutNotes()
    {
        using var kit = new OnCallBroadcastKit();
        var id = await kit.World.AddLiveDutyAsync(W.UserC, D);

        var (dto, error) = await kit.Api().UpdateOnDutyAsync(W.Admin, id, new UpdateOnDutyDto { Notes = SecretNote });

        error.Should().BeNull();
        dto!.Notes.Should().Be(SecretNote, "the REST response is unchanged: it still returns the stored notes");
        ShouldBeOneEvent(kit, "oncall-2", "updated", id, W.UserC, D);
    }

    [Fact]
    public async Task Rest_Delete_SwitchOn_SendsOneEvent()
    {
        using var kit = new OnCallBroadcastKit();
        var id = await kit.World.AddLiveDutyAsync(W.UserA, D);

        (await kit.Api().DeleteOnDutyAsync(id, W.AreaEditor)).Should().Be(OnDutyDeleteResult.Deleted);

        ShouldBeOneEvent(kit, "oncall-1", "unassigned", id, W.UserA, D);
    }

    [Fact]
    public async Task Rest_SwitchOff_SendsNothing_AndEveryWriteStillWorks()
    {
        using var kit = new OnCallBroadcastKit(switchOn: false);

        var (created, createError) = await kit.Api().CreateOnDutyAsync(W.AreaEditor, CreateDto(W.UserA));
        var (updated, updateError) = await kit.Api().UpdateOnDutyAsync(W.AreaEditor, created!.Id, new UpdateOnDutyDto { Notes = "n2" });
        var deleted = await kit.Api().DeleteOnDutyAsync(created.Id, W.AreaEditor);

        createError.Should().BeNull();
        updateError.Should().BeNull();
        updated!.Notes.Should().Be("n2");
        deleted.Should().Be(OnDutyDeleteResult.Deleted);
        kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Rest_AFailedSend_DoesNotFailAnyWrite()
    {
        using var kit = new OnCallBroadcastKit(hubFails: true);

        var (created, createError) = await kit.Api().CreateOnDutyAsync(W.AreaEditor, CreateDto(W.UserA));
        var (_, updateError) = await kit.Api().UpdateOnDutyAsync(W.AreaEditor, created!.Id, new UpdateOnDutyDto { Notes = "n2" });
        var deleted = await kit.Api().DeleteOnDutyAsync(created.Id, W.AreaEditor);

        createError.Should().BeNull();
        updateError.Should().BeNull();
        deleted.Should().Be(OnDutyDeleteResult.Deleted);
        kit.Hub.Attempts.Should().Be(3, "each write attempted its one send");
    }

    [Fact]
    public async Task Rest_RefusedOrFailedWrites_SendNothing()
    {
        using var kit = new OnCallBroadcastKit();
        var outOfScope = await kit.World.AddLiveDutyAsync(W.UserC, D);
        var canceled = await kit.World.AddLiveDutyAsync(W.UserA, D2);
        (await kit.OnDuty().CancelForActorAsync(W.AreaEditor, canceled)).Success.Should().BeTrue();
        kit.Hub.OnCall.Clear();

        (await kit.Api().CreateOnDutyAsync(W.AreaEditor, CreateDto(W.UserC))).Error.Should().Be(OnDutyApiService.ScopeForbiddenError);
        (await kit.Api().CreateOnDutyAsync(W.AreaEditor, CreateDto(W.DeletedUser))).Error.Should().Be("User not found");
        (await kit.Api().UpdateOnDutyAsync(W.AreaEditor, outOfScope, new UpdateOnDutyDto { Notes = "x" })).Error.Should().Be(OnDutyApiService.ScopeForbiddenError);
        (await kit.Api().UpdateOnDutyAsync(W.AreaEditor, canceled, new UpdateOnDutyDto { Notes = "x" })).Error.Should().Be("Cannot update a canceled on-duty assignment");
        (await kit.Api().DeleteOnDutyAsync(outOfScope, W.AreaEditor)).Should().Be(OnDutyDeleteResult.Forbidden);
        (await kit.Api().DeleteOnDutyAsync(canceled, W.AreaEditor)).Should().Be(OnDutyDeleteResult.NotFound);

        kit.Hub.Attempts.Should().Be(1, "only the setup cancel above sent one");
        kit.Hub.OnCall.Should().BeEmpty();
    }

    // =========================================================================================================
    // Writer 4: DutyRotationService
    // =========================================================================================================

    private static async Task<int> RotationAsync(OnCallBroadcastKit kit, params int[] queue)
    {
        var rotation = new DutyRotation
        {
            CompanyId = W.DeskA, DutyType = OnDutyType.Hakam, Frequency = RotationFrequency.Daily,
            Name = "od02", IncludeWeekends = true, CreatedBy = W.Admin
        };
        kit.World.Db.DutyRotations.Add(rotation);
        await kit.World.Db.SaveChangesAsync();
        for (var i = 0; i < queue.Length; i++)
            kit.World.Db.DutyRotationEntries.Add(new DutyRotationEntry { DutyRotationId = rotation.Id, UserId = queue[i], Position = i });
        await kit.World.Db.SaveChangesAsync();
        kit.World.Db.ChangeTracker.Clear();
        return rotation.Id;
    }

    [Fact]
    public async Task Rotation_SwitchOn_SendsOneEvent_PerDutyCreated_AfterItsTransaction()
    {
        using var kit = new OnCallBroadcastKit();
        var rotationId = await RotationAsync(kit, W.UserA);

        var (success, _, onDuty) = await kit.Rotation().AssignNextAsync(rotationId, D, assignedBy: W.AreaEditor);

        success.Should().BeTrue();
        ShouldBeOneEvent(kit, "oncall-1", "assigned", onDuty!.Id, W.UserA, D);
    }

    [Fact]
    public async Task Rotation_ARunCreatingManyDuties_SendsOneEventEach_ToTheirAreas()
    {
        using var kit = new OnCallBroadcastKit();
        var rotationId = await RotationAsync(kit, W.UserA, W.UserB);

        var count = await kit.Rotation().GenerateAssignmentsAsync(rotationId, D, D.AddDays(3), generatedBy: W.AreaEditor);

        count.Should().Be(4);
        kit.Hub.OnCall.Should().HaveCount(4, "one event per duty created; the client coalesces them into one in-flight plus one trailing refresh");
        kit.Hub.OnCall.Should().OnlyContain(e => e.Group == "oncall-1" && e.Event.ChangeType == "assigned" && !e.InTransaction);
        kit.Hub.OnCall.Select(e => e.Event.Date).Should().BeEquivalentTo(new[] { D, D.AddDays(1), D.AddDays(2), D.AddDays(3) });
        Json(kit.Hub.OnCall.Select(e => e.Event)).Should().NotContain("Auto-assigned", "the rotation's note text is never broadcast");
    }

    [Fact]
    public async Task Rotation_SwitchOff_SendsNothing_AndStillAssigns()
    {
        using var kit = new OnCallBroadcastKit(switchOn: false);
        var rotationId = await RotationAsync(kit, W.UserA);

        (await kit.Rotation().AssignNextAsync(rotationId, D, assignedBy: W.AreaEditor)).Success.Should().BeTrue();

        kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Rotation_AFailedSend_DoesNotFailTheAssignment()
    {
        using var kit = new OnCallBroadcastKit(hubFails: true);
        var rotationId = await RotationAsync(kit, W.UserA);

        var (success, _, onDuty) = await kit.Rotation().AssignNextAsync(rotationId, D, assignedBy: W.AreaEditor);

        success.Should().BeTrue();
        onDuty.Should().NotBeNull();
        (await kit.World.HasActiveDutyAsync(W.UserA, D)).Should().BeTrue();
        (await kit.World.Db.DutyRotationLogs.AsNoTracking().AnyAsync(l => l.OnDutyId == onDuty!.Id)).Should().BeTrue("the transaction committed");
        kit.Hub.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task Rotation_WhenNobodyIsAssigned_SendsNothing()
    {
        using var kit = new OnCallBroadcastKit();
        var rotationId = await RotationAsync(kit, W.UserC, W.UserP2); // both out of the runner's scope

        (await kit.Rotation().AssignNextAsync(rotationId, D, assignedBy: W.AreaEditor)).Success.Should().BeFalse();

        kit.Hub.Attempts.Should().Be(0);
    }

    // =========================================================================================================
    // Writer 5: the draft-duty reconciler (NotifyGroupsFor / BroadcastAsync)
    // =========================================================================================================

    private static DraftScope Scope(int areaId = W.Area1) =>
        new(DraftSurface.OnCall, MoleculeId: null, JobTypeId: null, AreaId: areaId, WeekStart: D, WeekEnd: D2);

    [Fact]
    public async Task DraftCommit_SwitchOn_SendsOneEventPerArea_AfterTheCommit_NotOnePerWrite()
    {
        using var kit = new OnCallBroadcastKit();
        var (svc, life) = kit.Draft();
        var draft = await life.EnterAsync(W.Admin, Scope());
        // Two cells, four people in three areas: 4 duties are written inside the commit's transaction.
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserC)).Should().BeTrue();
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D2, W.UserB)).Should().BeTrue();
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D2, W.UserP2)).Should().BeTrue();

        var result = await life.CommitAsync(draft.Id, W.Admin);

        result.Committed.Should().BeTrue();
        result.Applied.Should().HaveCount(2);
        (await kit.World.CountDutiesAsync()).Should().Be(4);
        kit.Hub.OnCall.Select(e => e.Group).Should().Equal("oncall-1", "oncall-2", "oncall-3");
        kit.Hub.OnCall.Should().OnlyContain(e => !e.InTransaction, "the lifecycle broadcasts after its transaction committed");
        kit.Hub.OnCall.Select(e => e.Event).Should().Equal(
            new CalendarOnCallChangedEvent(0, null, null, D, 0, string.Empty, "updated"),
            new CalendarOnCallChangedEvent(0, null, null, D, 0, string.Empty, "updated"),
            new CalendarOnCallChangedEvent(0, null, null, D2, 0, string.Empty, "updated"));
        kit.Hub.Other.Should().Be(0);
        result.NotifiedGroups.Should().BeEquivalentTo(ThreeAreaGroups);
    }

    [Fact]
    public async Task DraftCommit_AClear_SendsOneEvent_ToThePersonsArea()
    {
        using var kit = new OnCallBroadcastKit();
        await kit.World.AddLiveDutyAsync(W.UserA, D);
        var (svc, life) = kit.Draft();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        (await svc.StageDutyClearAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();

        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Applied.Should().ContainSingle();
        (await kit.World.HasActiveDutyAsync(W.UserA, D)).Should().BeFalse();
        kit.Hub.OnCall.Should().ContainSingle().Which.Group.Should().Be("oncall-1");
        kit.Hub.OnCall[0].InTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task DraftCommit_SwitchOff_SendsNothing_AndReportsNoGroups_ExactlyAsToday()
    {
        using var kit = new OnCallBroadcastKit(switchOn: false);
        var (svc, life) = kit.Draft();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();

        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Applied.Should().ContainSingle();
        (await kit.World.HasActiveDutyAsync(W.UserA, D)).Should().BeTrue();
        kit.Hub.Attempts.Should().Be(0);
        result.NotifiedGroups.Should().BeEmpty("the commit response is today's: no group is reported with the switch off");
    }

    [Fact]
    public async Task DraftCommit_AFailedSend_DoesNotFailTheCommit()
    {
        using var kit = new OnCallBroadcastKit(hubFails: true);
        var (svc, life) = kit.Draft();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        (await svc.StageDutyAssignAsync(draft.Id, Hakam, D, W.UserA)).Should().BeTrue();

        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Committed.Should().BeTrue();
        result.Applied.Should().ContainSingle();
        (await kit.World.HasActiveDutyAsync(W.UserA, D)).Should().BeTrue();
        kit.Hub.Attempts.Should().Be(1, "one send for the one area, attempted after the commit");
    }

    [Fact]
    public async Task DraftCommit_ThatAppliesNothing_SendsNothing()
    {
        using var kit = new OnCallBroadcastKit();
        var (_, life) = kit.Draft();
        var draft = await life.EnterAsync(W.AreaEditor, Scope());
        // A cell as a pre-P0-07 draft could have staged it: it adds an out-of-scope person, so the commit refuses the cell.
        kit.World.Db.DraftDutyCells.Add(new DraftDutyCell
        {
            DraftSessionId = draft.Id, DutyTypeValue = Hakam, WorkDate = D,
            BaselineUserIds = DraftCell.Encode(new List<int>()), StagedUserIds = DraftCell.Encode(new List<int> { W.UserC })
        });
        await kit.World.Db.SaveChangesAsync();
        kit.World.Db.ChangeTracker.Clear();

        var result = await life.CommitAsync(draft.Id, W.AreaEditor);

        result.Unauthorized.Should().ContainSingle();
        kit.Hub.Attempts.Should().Be(0, "nothing was written, so nobody has anything to refresh");
        result.NotifiedGroups.Should().BeEmpty();
    }
}
