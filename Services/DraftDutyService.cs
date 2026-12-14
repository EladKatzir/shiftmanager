using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

// SECURITY-AUDITED: IgnoreQueryFilters() here is SAFE and, for OnDuty, a no-op — OnDuty is a GLOBAL table
// with no query filter (cross-company by design). Draft sandboxes are keyed by explicit OwnerUserId; callers
// gate ENTRY by the On-Call page rule (IOnDutyService.CanEditOnCallAreaAsync), STAGING refuses a person the owner
// may not manage, and COMMIT re-authorizes every cell against the people it changes (AuthorizeCellAsync →
// IOnDutyService per-target rule, P0-07) before any live write, inside the shared lifecycle's transaction. This class is
// BOTH the on-call staging/overlay surface (IDraftDutyService) and the on-call commit reconciler
// (IDraftReconciler) plugged into the shared IDraftLifecycle.
//
// SCOPE LANDMINE (Spec D §3): baseline / staged-target / live-now are computed over the GLOBAL active OnDuty
// set for (dutyTypeValue, date). The area filter is NEVER applied here — it is a UI convenience only. Two
// owners "drafting different areas" for the same (type, date) edit the SAME global cell and legitimately
// conflict at commit; that is correct, not a bug.
public class DraftDutyService : IDraftDutyService, IDraftReconciler
{
    private readonly AppDbContext _db;
    private readonly IOnDutyService _onDutyService;
    private readonly IOnCallBroadcaster? _onCallBroadcaster;
    private readonly IDraftSessionRequestCache? _sessionCache;

    // OD-02: what the cells applied by THIS commit changed, for the one broadcast after it commits. One scoped instance serves
    // one request, so this is the state of one commit: ReconcileCellAsync records the area of every person it really wrote,
    // NotifyGroupsFor reports the groups of a cell, BroadcastAsync sends once per area and forgets.
    private readonly Dictionary<CellKey, SortedSet<int>> _areasOfCell = new();
    private readonly SortedDictionary<int, DateOnly> _firstDateOfArea = new();

    public DraftDutyService(AppDbContext db, IOnDutyService onDutyService, IOnCallBroadcaster? onCallBroadcaster = null,
        IDraftSessionRequestCache? sessionCache = null)
    {
        _db = db;
        _onDutyService = onDutyService;
        _onCallBroadcaster = onCallBroadcaster;
        _sessionCache = sessionCache;
    }

    // ===================== IDraftDutyService — on-call staging + overlay =====================

    public async Task<DraftSession?> GetActiveDraftAsync(int ownerUserId, int? areaId, DateOnly weekStart)
    {
        var session = await _db.DraftSessions.FirstOrDefaultAsync(d =>
            d.OwnerUserId == ownerUserId && d.Surface == DraftSurface.OnCall
            && d.AreaId == areaId
            && d.WeekStart == weekStart && d.Status == DraftSessionStatus.Active);
        // FX-5 (R143): the render's other consumers of this session (mode configuration, grid builder, commit hook) read it from here.
        _sessionCache?.Remember(session);
        return session;
    }

    /// <summary>
    /// GLOBAL live user set for (dutyTypeValue, date) — the active (non-canceled) OnDuty rows. IgnoreQueryFilters
    /// is a documented no-op (OnDuty is un-filtered); the area filter is deliberately NOT applied (Spec D §3).
    /// </summary>
    private Task<List<int>> GetLiveCellUsersAsync(int dutyTypeValue, DateOnly date)
    {
        var type = (OnDutyType)dutyTypeValue;
        return _db.OnDuties.IgnoreQueryFilters()
            .Where(o => o.Type == type && o.Date == date && o.CanceledAt == null)
            .Select(o => o.UserId)
            .ToListAsync();
    }

    private async Task<DraftDutyCell> GetOrCreateCellAsync(int draftSessionId, int dutyTypeValue, DateOnly date)
    {
        var cell = await _db.DraftDutyCells.FirstOrDefaultAsync(c =>
            c.DraftSessionId == draftSessionId && c.DutyTypeValue == dutyTypeValue && c.WorkDate == date);
        if (cell != null) return cell;

        var baseline = DraftCell.Encode(await GetLiveCellUsersAsync(dutyTypeValue, date));
        cell = new DraftDutyCell
        {
            DraftSessionId = draftSessionId,
            DutyTypeValue = dutyTypeValue,
            WorkDate = date,
            BaselineUserIds = baseline,
            StagedUserIds = baseline
        };
        _db.DraftDutyCells.Add(cell);
        return cell;
    }

    public async Task<bool> StageDutyAssignAsync(int draftSessionId, int dutyTypeValue, DateOnly date, int userId)
    {
        if (!await CanOwnerStageAsync(draftSessionId, userId)) return false;
        var cell = await GetOrCreateCellAsync(draftSessionId, dutyTypeValue, date);
        var staged = DraftCell.Decode(cell.StagedUserIds);
        if (!staged.Contains(userId)) staged.Add(userId);
        cell.StagedUserIds = DraftCell.Encode(staged);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> StageDutyClearAsync(int draftSessionId, int dutyTypeValue, DateOnly date, int userId)
    {
        if (!await CanOwnerStageAsync(draftSessionId, userId)) return false;
        var cell = await GetOrCreateCellAsync(draftSessionId, dutyTypeValue, date);
        var staged = DraftCell.Decode(cell.StagedUserIds);
        staged.Remove(userId);
        cell.StagedUserIds = DraftCell.Encode(staged);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<List<DraftDutyOverlayCell>> GetDutyOverlayAsync(int draftSessionId)
        => (await _db.DraftDutyCells.Where(c => c.DraftSessionId == draftSessionId).ToListAsync())
            .Select(c => new DraftDutyOverlayCell(c.DutyTypeValue, c.WorkDate, DraftCell.Decode(c.StagedUserIds)))
            .ToList();

    /// <summary>
    /// P0-07 (DEF-ODX): the session must be Active AND its owner must be allowed to manage <paramref name="userId"/>
    /// (the per-target rule). A refused stage writes nothing (no draft cell is created).
    /// </summary>
    private async Task<bool> CanOwnerStageAsync(int draftSessionId, int userId)
    {
        var ownerUserId = await _db.DraftSessions
            .Where(d => d.Id == draftSessionId && d.Status == DraftSessionStatus.Active)
            .Select(d => (int?)d.OwnerUserId)
            .FirstOrDefaultAsync();
        return ownerUserId is int owner && await _onDutyService.CanManageDutyForUserAsync(owner, userId);
    }

    // ===================== IDraftReconciler — on-call commit reconciler =====================

    public DraftSurface Surface => DraftSurface.OnCall;

    public async Task<string> CaptureBaselineAsync(DraftScope scope, CellKey cell)
        => DraftCell.Encode(await GetLiveCellUsersAsync(cell.RowId, cell.Date));

    public async Task<IReadOnlyList<DraftCellState>> LoadTouchedCellsAsync(int draftSessionId)
        => (await _db.DraftDutyCells.Where(c => c.DraftSessionId == draftSessionId).ToListAsync())
            .Select(c => new DraftCellState(new CellKey(c.DutyTypeValue, c.WorkDate), c.BaselineUserIds, c.StagedUserIds))
            .ToList();

    public Task<string> ReadLiveAsync(DraftScope scope, CellKey cell)
        => CaptureBaselineAsync(scope, cell);

    /// <summary>
    /// Commit-time re-authorization (Spec D §5, F §5b/§7), at commit time, never trusting the stage-time check.
    /// P0-07 (DEF-ODX): the cell is authorized iff the acting user may manage EVERY person the cell changes —
    /// staged − live (to be created) and live − staged (to be canceled) — under the same per-target rule as the
    /// live writers. The untouched rest of the GLOBAL baseline (e.g. an out-of-area person already on the same
    /// (type, date), Spec D §3) is not a change and never makes a cell unauthorized. The staged set is read from the
    /// acting user's own active draft for this scope; no such draft (a non-owner) or no such cell → unauthorized
    /// (fail closed). An unauthorized cell applies nothing (the lifecycle skips it whole).
    /// </summary>
    public async Task<bool> AuthorizeCellAsync(int actingUserId, DraftScope scope, CellKey cell)
    {
        var session = await GetActiveDraftAsync(actingUserId, scope.AreaId, scope.WeekStart);
        if (session == null) return false;

        var draftCell = await _db.DraftDutyCells.AsNoTracking().FirstOrDefaultAsync(c =>
            c.DraftSessionId == session.Id && c.DutyTypeValue == cell.RowId && c.WorkDate == cell.Date);
        if (draftCell == null) return false;

        var staged = DraftCell.Decode(draftCell.StagedUserIds).ToHashSet();
        var live = (await GetLiveCellUsersAsync(cell.RowId, cell.Date)).ToHashSet();
        var changed = staged.Except(live).Concat(live.Except(staged)).Distinct().ToList();
        if (changed.Count == 0) return true; // nothing to write

        var manageable = await _onDutyService.GetManageableUserIdsAsync(actingUserId, changed);
        return changed.All(manageable.Contains);
    }

    public async Task<IReadOnlyList<DraftValidationIssue>> ReconcileCellAsync(int actingUserId, DraftScope scope, DraftCellState cell)
    {
        var dutyTypeValue = cell.Cell.RowId;
        var date = cell.Cell.Date;
        var type = (OnDutyType)dutyTypeValue;
        var staged = DraftCell.Decode(cell.Staged).ToHashSet();
        var issues = new List<DraftValidationIssue>();

        // Current live set == baseline here (the lifecycle already drift-checked this cell inside the tx).
        var live = (await GetLiveCellUsersAsync(dutyTypeValue, date)).ToHashSet();

        // staged − live → create a global OnDuty row per newly-staged user. A hard error (rank-ineligible,
        // busy hard-block) OR an un-forced warning (BUSY_OVERRIDE_REQUIRED) skips JUST that user + reports it
        // (auto-skip-and-report — commit can't prompt for an override). forceAssign stays false by design.
        foreach (var userId in staged.Where(uid => !live.Contains(uid)))
        {
            var (success, message, _, _, _) =
                await _onDutyService.CreateForActorAsync(actingUserId, userId, date, type, notes: null, forceAssign: false);
            if (!success)
                issues.Add(new DraftValidationIssue(dutyTypeValue, date, userId, message));
            else
                await RecordChangeAsync(cell.Cell, userId, date);
        }

        // live − staged → soft-delete the active OnDuty row(s) for (user, type, date). No empty-slot reuse
        // (on-call has no fixed slots — one row per assignment).
        foreach (var userId in live.Where(uid => !staged.Contains(uid)))
        {
            var rows = await _db.OnDuties.IgnoreQueryFilters()
                .Where(o => o.UserId == userId && o.Type == type && o.Date == date && o.CanceledAt == null)
                .Select(o => o.Id)
                .ToListAsync();
            foreach (var onDutyId in rows)
            {
                var (success, message) = await _onDutyService.CancelForActorAsync(actingUserId, onDutyId);
                if (!success)
                    issues.Add(new DraftValidationIssue(dutyTypeValue, date, userId, message));
                else
                    await RecordChangeAsync(cell.Cell, userId, date);
            }
        }

        return issues;
    }

    /// <summary>
    /// OD-02: remembers the area of the On-Call calendar that lists <paramref name="userId"/> (the person's home desk) for the
    /// broadcast after the commit. Nothing is remembered with the switch off (so <c>notifiedGroups</c> stays empty, as before)
    /// or for a person without an area. Runs inside the commit's transaction and only reads.
    /// </summary>
    private async Task RecordChangeAsync(CellKey cell, int userId, DateOnly date)
    {
        if (_onCallBroadcaster is null)
            return;
        if (await _onCallBroadcaster.ResolveAreaAsync(userId) is not int areaId)
            return;
        if (!_areasOfCell.TryGetValue(cell, out var areas))
            _areasOfCell[cell] = areas = new SortedSet<int>();
        areas.Add(areaId);
        if (!_firstDateOfArea.TryGetValue(areaId, out var first) || date < first)
            _firstDateOfArea[areaId] = date;
    }

    // OD-02 (SignalR): the writers behind a draft commit (CreateForActorAsync / CancelForActorAsync) run inside the lifecycle's
    // transaction and so stay silent; the lifecycle asks here, per applied cell, which groups to tell and then calls
    // BroadcastAsync once after the commit. The groups are the On-Call calendars of the AREAS of the people the cell really
    // changed (their home desk's area - the page's own filter), not the draft's scope.AreaId: a global cell can change people of
    // several areas. With the switch off (or no broadcaster) nothing was recorded, so no group is reported - as before OD-02.
    public IEnumerable<string> NotifyGroupsFor(DraftScope scope, CellKey cell)
        => _areasOfCell.TryGetValue(cell, out var areas)
            ? areas.Select(CalendarGroups.OnCall).ToList()
            : Array.Empty<string>();

    /// <summary>
    /// OD-02: ONE bulk <c>OnCallChanged</c> per notified area (no duty id, the earliest changed date, change type "updated"; the
    /// page refreshes in place whatever the payload). Best effort and switch-gated inside <see cref="IOnCallBroadcaster"/>.
    /// </summary>
    public async Task BroadcastAsync(IEnumerable<string> groups)
    {
        var wanted = groups.ToHashSet(StringComparer.Ordinal);
        var pending = _firstDateOfArea.Where(a => wanted.Contains(CalendarGroups.OnCall(a.Key))).ToList();
        _areasOfCell.Clear();
        _firstDateOfArea.Clear();
        if (_onCallBroadcaster is null)
            return;
        foreach (var (areaId, firstDate) in pending)
            await _onCallBroadcaster.NotifyAsync(areaId,
                new CalendarOnCallChangedEvent(0, null, null, firstDate, 0, string.Empty, OnCallChange.Updated));
    }
}
