using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Services;
using ShiftManager.Services.Api;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// OD-02: a hub notifier that RECORDS what the on-call writers send. <see cref="OnCall"/> is every <c>OnCallChanged</c> in order
/// (group, event, and whether the writer's database transaction was still open when it was sent); <see cref="Other"/> counts the
/// events of any other kind (there must be none). <see cref="Fail"/> makes the send throw, as a dead hub does.
/// </summary>
internal sealed class RecordingCalendarNotifications : ICalendarNotificationService
{
    public List<(string Group, CalendarOnCallChangedEvent Event, bool InTransaction)> OnCall { get; } = new();

    public int Other { get; private set; }

    /// <summary>How many sends were attempted (a failing send counts).</summary>
    public int Attempts { get; private set; }

    public bool Fail { get; set; }

    /// <summary>Answers "is a transaction open right now?" at the moment of each send.</summary>
    public Func<bool>? InTransaction { get; set; }

    public Task NotifyOnCallChangedAsync(string groupName, CalendarOnCallChangedEvent evt)
    {
        Attempts++;
        if (Fail)
            throw new InvalidOperationException("the hub is down");
        OnCall.Add((groupName, evt, InTransaction?.Invoke() ?? false));
        return Task.CompletedTask;
    }

    private Task Count()
    {
        Other++;
        return Task.CompletedTask;
    }

    public Task NotifyAssignmentChangedAsync(string groupName, CalendarAssignmentChangedEvent evt) => Count();
    public Task NotifyCapacityChangedAsync(string groupName, CalendarCapacityChangedEvent evt) => Count();
    public Task NotifyNoteChangedAsync(string groupName, CalendarNoteChangedEvent evt) => Count();
    public Task NotifyTextEntryChangedAsync(string groupName, CalendarTextEntryChangedEvent evt) => Count();
    public Task NotifyDayNoteChangedAsync(string groupName, CalendarDayNoteChangedEvent evt) => Count();
    public Task NotifyChoreChangedAsync(string groupName, CalendarChoreChangedEvent evt) => Count();
    public Task NotifyTabsChangedAsync(string groupName, CalendarTabsChangedEvent evt) => Count();
    public Task NotifyAnnotationChangedAsync(string groupName, CalendarAnnotationChangedEvent evt) => Count();
    public Task NotifyAnnotationsBulkChangedAsync(string groupName, AnnotationsBulkChangedEvent evt) => Count();
}

/// <summary>
/// OD-02: the P0-07 <see cref="OnDutyScopeWorld"/> (real SQLite, real grants, two Projects / three Areas) with the real
/// <see cref="OnCallBroadcaster"/> over a <see cref="RecordingCalendarNotifications"/>, and every duty writer built on it.
/// One context serves the writers and the broadcaster, as one scoped request does in the application.
/// </summary>
internal sealed class OnCallBroadcastKit : IDisposable
{
    public OnCallBroadcastKit(bool switchOn = true, bool hubFails = false)
    {
        SwitchOn = switchOn;
        World = OnDutyScopeWorld.Create();
        Hub = new RecordingCalendarNotifications
        {
            Fail = hubFails,
            InTransaction = () => World.Db.Database.CurrentTransaction is not null
        };
        Broadcaster = new OnCallBroadcaster(Hub, new ChoresPageHarness.FixedSwitch(switchOn), World.Db,
            NullLogger<OnCallBroadcaster>.Instance);
    }

    public bool SwitchOn { get; }

    public OnDutyScopeWorld World { get; }

    public RecordingCalendarNotifications Hub { get; }

    public OnCallBroadcaster Broadcaster { get; }

    public void Dispose() => World.Dispose();

    /// <summary>A real <see cref="OnDutyService"/> with the broadcaster. <paramref name="http"/> feeds the claim-based overloads.</summary>
    public OnDutyService OnDuty(HttpContext? http = null)
    {
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.Setup(a => a.HttpContext).Returns(http);
        return new OnDutyService(World.Db, accessor.Object, Mock.Of<IDirectorService>(), World.Grants,
            NullLogger<OnDutyService>.Instance, Mock.Of<IFeatureFlagService>(), BusyServiceMockFactory.NoOp(), Broadcaster);
    }

    /// <summary>The REST duty service over the same world.</summary>
    public OnDutyApiService Api() => new(World.Db, NullLogger<OnDutyApiService>.Instance, OnDuty(), Broadcaster);

    /// <summary>The duty rotation over the same world (rank enforcement off, current desk = DeskA).</summary>
    public DutyRotationService Rotation()
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(OnDutyScopeWorld.DeskA);
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        return new DutyRotationService(World.Db, tenant.Object, NullLogger<DutyRotationService>.Instance, flags.Object,
            OnDuty(), Broadcaster);
    }

    /// <summary>The on-call draft surface: the staging/commit reconciler and the shared lifecycle that drives it.</summary>
    public (DraftDutyService Svc, DraftLifecycle Life) Draft()
    {
        var svc = new DraftDutyService(World.Db, OnDuty(), Broadcaster);
        return (svc, new DraftLifecycle(World.Db, new IDraftReconciler[] { svc }));
    }
}
