using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// FND-07: Draft Mode annotation staging over the REAL SQLite <see cref="CalendarAnnotationWorld"/> with its FND-04
/// personas (via <see cref="AnnotationEndpointHarness"/>). Per request the real tenant resolver, grant service, scope
/// resolver, authorizer, validator, annotation service and audit service run; the switch and the realtime publisher
/// are fakes (every event recorded). Draft weeks are <see cref="WeekStart"/> … <see cref="WeekEnd"/> (D … D+6).
/// </summary>
public sealed class DraftAnnotationTestKit : IDisposable
{
    public static readonly DateOnly WeekStart = W.D;
    public static readonly DateOnly WeekEnd = W.D.AddDays(6);
    public static readonly CalendarRef ShiftsM1 = AnnotationEndpointHarness.ShiftsM1;
    public static readonly CalendarRef GeoTab = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);

    private DraftAnnotationTestKit(AnnotationEndpointHarness harness)
    {
        H = harness;
        H.Notifications
            .Setup(n => n.NotifyAnnotationsBulkChangedAsync(It.IsAny<string>(), It.IsAny<AnnotationsBulkChangedEvent>()))
            .Callback<string, AnnotationsBulkChangedEvent>((group, evt) => BulkEvents.Add((group, evt)))
            .Returns(Task.CompletedTask);
    }

    public AnnotationEndpointHarness H { get; }
    public W World => H.World;

    /// <summary>FF_CALENDAR_ANNOTATIONS as the endpoints, the lifecycle and the commit handlers read it.</summary>
    public bool SwitchOn
    {
        get => H.SwitchOn;
        set => H.SwitchOn = value;
    }

    public List<(string Group, AnnotationsBulkChangedEvent Event)> BulkEvents { get; } = new();

    public static async Task<DraftAnnotationTestKit> CreateAsync() => new(await AnnotationEndpointHarness.CreateAsync());

    public void Dispose() => H.Dispose();

    public IAnnotationFeature Feature()
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(() => SwitchOn);
        return feature.Object;
    }

    // ---- sessions ------------------------------------------------------------------------------------------------------

    public async Task<int> AddSessionAsync(int ownerUserId, DraftSurface surface = DraftSurface.Shifts,
        int? moleculeId = W.Molecule1, int? jobTypeId = W.Alhut, int? areaId = null,
        DraftSessionStatus status = DraftSessionStatus.Active)
    {
        var session = new DraftSession
        {
            OwnerUserId = ownerUserId,
            Surface = surface,
            MoleculeId = surface == DraftSurface.OnCall ? null : moleculeId,
            JobTypeId = surface == DraftSurface.Shifts ? jobTypeId : null,
            AreaId = surface == DraftSurface.OnCall ? areaId : null,
            WeekStart = WeekStart,
            WeekEnd = WeekEnd,
            Status = status
        };
        World.Db.DraftSessions.Add(session);
        await World.Db.SaveChangesAsync();
        World.Db.ChangeTracker.Clear();
        return session.Id;
    }

    public async Task<DraftSession> SessionAsync(int id)
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.DraftSessions.AsNoTracking().SingleAsync(d => d.Id == id);
    }

    // ---- services per request -------------------------------------------------------------------------------------------

    /// <summary>The staging service for one request (the caller's context, resolver, authorizer, audit).</summary>
    public DraftAnnotationStaging Staging(W.Caller caller)
    {
        var accessor = new HttpContextAccessor { HttpContext = caller.Http };
        return new DraftAnnotationStaging(caller.Db, W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), H.Notifications.Object,
            new AuditLogService(caller.Db, caller.Tenant, accessor, NullLogger<AuditLogService>.Instance),
            new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)),
            new W.FixedTime(W.D), NullLogger<DraftAnnotationStaging>.Instance);
    }

    /// <summary>The staging service built from an endpoint's services bundle (same request objects).</summary>
    public static DraftAnnotationStaging Staging(AnnotationEndpointServices s) =>
        new(s.Db, s.Resolver, s.Authorizer, s.Annotations, s.Notifications, s.Audit, s.TeamRoster, new W.FixedTime(W.D),
            NullLogger<DraftAnnotationStaging>.Instance);

    /// <summary>Runs one staging request as <paramref name="userId"/>.</summary>
    public async Task<T> AsAsync<T>(int userId, Func<DraftAnnotationStaging, Task<T>> call)
    {
        using var caller = World.As(userId);
        var result = await call(Staging(caller));
        World.Db.ChangeTracker.Clear();
        return result;
    }

    /// <summary>Stages as an editor that has seen whatever is live (see <see cref="DraftStagingTestExtensions"/>).</summary>
    public async Task<int> StageFreeTextAsync(int sessionId, CellAnchor a, string text, int userId) =>
        ChangeIdOf(await AsAsync(userId, s => s.StageFreeTextAsync(sessionId, a, text, userId)));

    public async Task<int> StageNoteAddAsync(int sessionId, CellAnchor a, string text, int userId) =>
        ChangeIdOf(await AsAsync(userId, s => s.StageNoteAddAsync(sessionId, a, text, userId)));

    public async Task<int> StageNoteEditAsync(int sessionId, int noteId, string text, int userId) =>
        ChangeIdOf(await AsAsync(userId, s => s.StageNoteEditAsync(sessionId, noteId, text, userId)));

    public async Task<int> StageNoteDeleteAsync(int sessionId, int noteId, int userId) =>
        ChangeIdOf(await AsAsync(userId, s => s.StageNoteDeleteAsync(sessionId, noteId, userId)));

    public static int ChangeIdOf(StageResult result) =>
        result.Should().BeOfType<StageResult.Staged>().Subject.ChangeId;

    /// <summary>The lifecycle for one commit request, with the real staging service and the fake switch.</summary>
    public DraftLifecycle Lifecycle(W.Caller caller, params IDraftReconciler[] reconcilers) =>
        new(caller.Db, reconcilers, Staging(caller), Feature());

    // ---- state ---------------------------------------------------------------------------------------------------------

    public async Task<List<DraftAnnotationChange>> ChangesAsync(int? sessionId = null)
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.DraftAnnotationChanges.AsNoTracking()
            .Where(c => sessionId == null || c.DraftSessionId == sessionId)
            .OrderBy(c => c.Id)
            .ToListAsync();
    }

    public async Task<CalendarFreeText?> LiveFreeTextAsync(CellAnchor a)
    {
        World.Db.ChangeTracker.Clear();
        var scope = a.Calendar.ScopeKey;
        return await World.Db.CalendarFreeTexts.AsNoTracking().SingleOrDefaultAsync(f =>
            f.ScopeKey == scope && f.AnchorKind == a.Kind && f.Date == a.Date && f.TargetId == a.TargetId);
    }

    public async Task<List<CalendarFreeTextRevision>> FreeTextRevisionsAsync(CellAnchor a)
    {
        var row = await LiveFreeTextAsync(a);
        if (row is null)
            return new List<CalendarFreeTextRevision>();
        return await World.Db.CalendarFreeTextRevisions.AsNoTracking()
            .Where(r => r.FreeTextId == row.Id).OrderBy(r => r.Version).ToListAsync();
    }

    public async Task<List<CalendarCellNote>> NotesAsync(CellAnchor a)
    {
        World.Db.ChangeTracker.Clear();
        var scope = a.Calendar.ScopeKey;
        return await World.Db.CalendarCellNotes.AsNoTracking()
            .Where(n => n.ScopeKey == scope && n.AnchorKind == a.Kind && n.Date == a.Date && n.TargetId == a.TargetId)
            .OrderBy(n => n.Id).ToListAsync();
    }

    public async Task<CalendarCellNote> NoteAsync(int noteId)
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.CalendarCellNotes.AsNoTracking().SingleAsync(n => n.Id == noteId);
    }

    public async Task<List<CalendarCellNoteRevision>> NoteRevisionsAsync(int noteId)
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.CalendarCellNoteRevisions.AsNoTracking()
            .Where(r => r.CellNoteId == noteId).OrderBy(r => r.Version).ToListAsync();
    }

    public async Task SetTabActiveAsync(int tabId, bool active)
    {
        World.Db.ChangeTracker.Clear();
        var tab = await World.Db.ShiftTabs.IgnoreQueryFilters().SingleAsync(t => t.Id == tabId);
        tab.IsActive = active;
        await World.Db.SaveChangesAsync();
        World.Db.ChangeTracker.Clear();
    }

    /// <summary>A Free Text of <paramref name="a"/>'s level written live by <paramref name="editor"/> (base = the
    /// stored version), as a colleague's live edit.</summary>
    public async Task<int> LiveEditFreeTextAsync(CellAnchor a, string text, int editor)
    {
        var current = (await LiveFreeTextAsync(a))?.Version ?? 0;
        return await H.SaveFreeTextAsync(a, text, current, editor);
    }

    // ---- a scheduling surface whose effect is visible ----------------------------------------------------------------------

    /// <summary>
    /// A Shifts reconciler with one touched cell (Baseline "a", Staged "b", live "a" — so it applies): applying it
    /// inserts a marker <see cref="ShiftInstance"/> named <see cref="MarkerName"/> through the commit's context, so a test
    /// sees whether the scheduling part of a commit was rolled back.
    /// </summary>
    public sealed class MarkerReconciler : IDraftReconciler
    {
        public const string MarkerName = "FND07-marker";
        private readonly AppDbContext _db;

        public MarkerReconciler(AppDbContext db) => _db = db;

        public DraftSurface Surface { get; init; } = DraftSurface.Shifts;
        public List<IEnumerable<string>> Broadcasts { get; } = new();

        public Task<string> CaptureBaselineAsync(DraftScope scope, CellKey cell) => Task.FromResult("a");

        public Task<IReadOnlyList<DraftCellState>> LoadTouchedCellsAsync(int draftSessionId) =>
            Task.FromResult<IReadOnlyList<DraftCellState>>(new[]
            {
                new DraftCellState(new CellKey(W.AlhutMorning, W.D), "a", "b")
            });

        public Task<string> ReadLiveAsync(DraftScope scope, CellKey cell) => Task.FromResult("a");

        public Task<bool> AuthorizeCellAsync(int actingUserId, DraftScope scope, CellKey cell) => Task.FromResult(true);

        public async Task<IReadOnlyList<DraftValidationIssue>> ReconcileCellAsync(int actingUserId, DraftScope scope,
            DraftCellState staged)
        {
            _db.ShiftInstances.Add(new ShiftInstance
            {
                CompanyId = W.Desk1,
                ShiftTypeId = W.AlhutMorning,
                WorkDate = W.D,
                Name = MarkerName,
                StaffingRequired = 1
            });
            await _db.SaveChangesAsync();
            return Array.Empty<DraftValidationIssue>();
        }

        public IEnumerable<string> NotifyGroupsFor(DraftScope scope, CellKey cell) => new[] { "shifts-1-1" };

        public Task BroadcastAsync(IEnumerable<string> groups)
        {
            Broadcasts.Add(groups.ToList());
            return Task.CompletedTask;
        }
    }

    public async Task<int> MarkerCountAsync()
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.ShiftInstances.IgnoreQueryFilters().CountAsync(i => i.Name == MarkerReconciler.MarkerName);
    }
}

/// <summary>R139: staging takes the version the editor was opened on. Tests that are not about that version stage as an
/// editor that has seen whatever is live (<see cref="Current"/> is never lower than a live or a recorded version).</summary>
public static class DraftStagingTestExtensions
{
    public const int Current = int.MaxValue;

    public static Task<StageResult> StageFreeTextAsync(this IDraftAnnotationStaging staging, int draftSessionId,
        CellAnchor a, string text, int userId) =>
        staging.StageFreeTextAsync(draftSessionId, a, text, userId, Current);

    public static Task<StageResult> StageNoteEditAsync(this IDraftAnnotationStaging staging, int draftSessionId,
        int cellNoteId, string text, int userId) =>
        staging.StageNoteEditAsync(draftSessionId, cellNoteId, text, userId, Current);
}
