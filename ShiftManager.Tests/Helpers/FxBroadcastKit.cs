using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// FX-2: a hub notifier that RECORDS every calendar event the writers send, per kind: <see cref="Chore"/>, <see cref="Assignment"/>
/// (the Shifts event), <see cref="OnCall"/>; each with its group and whether the writer's database transaction was still open when it
/// was sent. <see cref="Other"/> counts every other kind (capacity, notes, annotations): a writer under test must send none.
/// <see cref="Fail"/> makes every send throw, as a dead hub does.
/// </summary>
internal sealed class RecordingCalendarHub : ICalendarNotificationService
{
    public List<(string Group, CalendarChoreChangedEvent Event, bool InTransaction)> Chore { get; } = new();

    public List<(string Group, CalendarAssignmentChangedEvent Event, bool InTransaction)> Assignment { get; } = new();

    public List<(string Group, CalendarOnCallChangedEvent Event, bool InTransaction)> OnCall { get; } = new();

    public List<(string Group, CalendarTabsChangedEvent Event, bool InTransaction)> Tabs { get; } = new();

    /// <summary>The Chores calendar's own <c>ChoreChanged</c> sends (group <c>chores-*</c>): the chore announcements proper. The F1 overlay
    /// sends of the same write (to the person's Shifts calendars and desk Overview) are in <see cref="Chore"/> only.</summary>
    public List<(string Group, CalendarChoreChangedEvent Event, bool InTransaction)> ChoreCalendars
        => Chore.Where(c => c.Group.StartsWith("chores-", StringComparison.Ordinal)).ToList();

    /// <summary>The Shifts calendars' own <c>AssignmentChanged</c> sends (group <c>shifts-*</c>). The F1 overlay sends of the same write
    /// (to the person's Chores calendar and desk Overview) are in <see cref="Assignment"/> only.</summary>
    public List<(string Group, CalendarAssignmentChangedEvent Event, bool InTransaction)> ShiftCalendars
        => Assignment.Where(a => a.Group.StartsWith("shifts-", StringComparison.Ordinal)).ToList();

    public int Other { get; private set; }

    /// <summary>How many sends were attempted (a failing send counts).</summary>
    public int Attempts { get; private set; }

    public bool Fail { get; set; }

    /// <summary>Answers "is a transaction open right now?" at the moment of each send.</summary>
    public Func<bool>? InTransaction { get; set; }

    public IEnumerable<string> Groups =>
        Chore.Select(c => c.Group).Concat(Assignment.Select(a => a.Group)).Concat(OnCall.Select(o => o.Group)).Concat(Tabs.Select(t => t.Group));

    /// <summary>The sends to the calendars a writer's own data lives on (Chores' own group, Shifts' own groups, On-Call, tabs, other kinds):
    /// <see cref="Total"/> without the F1 overlay sends (a chore to the person's Shifts calendars and desk Overview, a shift or leave to
    /// the Chores calendar and desk Overview).</summary>
    public int PrimarySends => ChoreCalendars.Count + ShiftCalendars.Count + OnCall.Count + Tabs.Count + Other;

    public int Total => Chore.Count + Assignment.Count + OnCall.Count + Tabs.Count + Other;

    private void Begin()
    {
        Attempts++;
        if (Fail)
            throw new InvalidOperationException("the hub is down");
    }

    private bool Open() => InTransaction?.Invoke() ?? false;

    public Task NotifyChoreChangedAsync(string groupName, CalendarChoreChangedEvent evt)
    {
        Begin();
        Chore.Add((groupName, evt, Open()));
        return Task.CompletedTask;
    }

    public Task NotifyAssignmentChangedAsync(string groupName, CalendarAssignmentChangedEvent evt)
    {
        Begin();
        Assignment.Add((groupName, evt, Open()));
        return Task.CompletedTask;
    }

    public Task NotifyOnCallChangedAsync(string groupName, CalendarOnCallChangedEvent evt)
    {
        Begin();
        OnCall.Add((groupName, evt, Open()));
        return Task.CompletedTask;
    }

    public Task NotifyTabsChangedAsync(string groupName, CalendarTabsChangedEvent evt)
    {
        Begin();
        Tabs.Add((groupName, evt, Open()));
        return Task.CompletedTask;
    }

    private Task Count()
    {
        Begin();
        Other++;
        return Task.CompletedTask;
    }

    public Task NotifyCapacityChangedAsync(string groupName, CalendarCapacityChangedEvent evt) => Count();
    public Task NotifyNoteChangedAsync(string groupName, CalendarNoteChangedEvent evt) => Count();
    public Task NotifyTextEntryChangedAsync(string groupName, CalendarTextEntryChangedEvent evt) => Count();
    public Task NotifyDayNoteChangedAsync(string groupName, CalendarDayNoteChangedEvent evt) => Count();
    public Task NotifyAnnotationChangedAsync(string groupName, CalendarAnnotationChangedEvent evt) => Count();
    public Task NotifyAnnotationsBulkChangedAsync(string groupName, AnnotationsBulkChangedEvent evt) => Count();
}

/// <summary>
/// FX-2: the P0-07 <see cref="OnDutyScopeWorld"/> (real SQLite; Project 1: Area 1 = Molecule 1 = {DeskA, DeskB}, Area 2 = Molecule 2 =
/// {DeskC}; Project 2: Area 3 = Molecule 3 = {DeskP2}) with the REAL <see cref="ChoreBroadcaster"/>, <see cref="ShiftBroadcaster"/> and
/// <see cref="OnCallBroadcaster"/> over one <see cref="RecordingCalendarHub"/>, one context for all of them as in one scoped request.
/// <c>switchOn</c> reaches the On-Call broadcaster (OD-02's own gate: every send) and, since round 3 (R159), the OVERLAY sends of the chore and
/// shift broadcasters (the Chores / Overview / Team / Shifts calendars that merely draw the data); their own-calendar sends are always on.
/// </summary>
internal sealed class FxBroadcastKit : IDisposable
{
    public FxBroadcastKit(bool switchOn = true, bool hubFails = false)
    {
        SwitchOn = switchOn;
        World = OnDutyScopeWorld.Create();
        Hub = new RecordingCalendarHub
        {
            Fail = hubFails,
            InTransaction = () => World.Db.Database.CurrentTransaction is not null
        };
        var feature = new ChoresPageHarness.FixedSwitch(switchOn);
        Chores = new ChoreBroadcaster(Hub, feature, World.Db, NullLogger<ChoreBroadcaster>.Instance);
        Shifts = new ShiftBroadcaster(Hub, feature, World.Db, NullLogger<ShiftBroadcaster>.Instance);
        OnCall = new OnCallBroadcaster(Hub, feature, World.Db, NullLogger<OnCallBroadcaster>.Instance);
    }

    public bool SwitchOn { get; }

    public OnDutyScopeWorld World { get; }

    public AppDbContext Db => World.Db;

    public RecordingCalendarHub Hub { get; }

    public ChoreBroadcaster Chores { get; }

    public ShiftBroadcaster Shifts { get; }

    public OnCallBroadcaster OnCall { get; }

    public void Dispose() => World.Dispose();

    /// <summary>A shift type of <paramref name="moleculeId"/> (<paramref name="jobTypeId"/> null = shared: HOME, OFFLINE, ...).</summary>
    public async Task<int> AddShiftTypeAsync(int moleculeId, int? jobTypeId, string key = "MORNING")
    {
        var st = new ShiftType
        {
            Scope = ShiftScope.Molecule,
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            Key = key,
            Start = new TimeOnly(8, 0),
            End = new TimeOnly(16, 0)
        };
        Db.ShiftTypes.Add(st);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return st.Id;
    }

    /// <summary>One instance of the shift type with one slot per user (<c>null</c> = an empty slot); returns (instance id, assignment ids).</summary>
    public async Task<(int InstanceId, int[] AssignmentIds)> AddInstanceAsync(int shiftTypeId, DateOnly date, params int?[] slotUsers)
    {
        var instance = new ShiftInstance { CompanyId = OnDutyScopeWorld.DeskA, ShiftTypeId = shiftTypeId, WorkDate = date, Name = "x", StaffingRequired = Math.Max(1, slotUsers.Length) };
        Db.ShiftInstances.Add(instance);
        await Db.SaveChangesAsync();
        var slots = slotUsers.Select(u => new ShiftAssignment { CompanyId = OnDutyScopeWorld.DeskA, ShiftInstanceId = instance.Id, UserId = u }).ToList();
        Db.ShiftAssignments.AddRange(slots);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return (instance.Id, slots.Select(s => s.Id).ToArray());
    }

    /// <summary>Sets the job type of a user (the roster rule of a Shifts calendar).</summary>
    public async Task SetJobTypeAsync(int userId, int? jobTypeId)
    {
        await Db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.JobTypeId, jobTypeId));
        Db.ChangeTracker.Clear();
    }

    /// <summary>A live (not canceled) chore row.</summary>
    public async Task<Chore> AddChoreAsync(int userId, int? moleculeId, DateOnly date, string title = "Guard", int companyId = OnDutyScopeWorld.DeskA)
    {
        var chore = new Chore
        {
            CompanyId = companyId,
            MoleculeId = moleculeId,
            UserId = userId,
            Date = date,
            Title = title,
            WeightMinutes = 480,
            CreatedBy = OnDutyScopeWorld.Admin,
            CreatedAt = DateTime.UtcNow
        };
        Db.Chores.Add(chore);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return chore;
    }

    /// <summary>A concurrency service that just runs the save, as the real one does when nothing conflicts.</summary>
    public static IConcurrencyService PassThroughConcurrency()
    {
        var mock = new Mock<IConcurrencyService>();
        mock.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) =>
            {
                await save();
                return new ConcurrencySaveResult(true);
            });
        return mock.Object;
    }
}
