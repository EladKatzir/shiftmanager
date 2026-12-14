using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.ViewComponents;

namespace ShiftManager.Services.Annotations;

/// <inheritdoc cref="ICalendarModeConfigBuilder"/>
/// <remarks>
/// Order per page: switch → caller → the calendar the page names → the resolver (not viewable: no storable key, no Free
/// Text, no stored mode is read, no draft) → the stored mode (FND-06) → the authorizer's permissions → Free Text
/// availability → the caller's own draft. Nothing here writes.
/// </remarks>
public sealed class CalendarModeConfigBuilder : ICalendarModeConfigBuilder
{
    private readonly IAnnotationFeature _feature;
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly ICalendarAnchorValidator _validator;
    private readonly ICalendarModePreferenceService _preferences;
    private readonly AppDbContext _db;
    private readonly TimeProvider _time;
    private readonly IDraftSessionRequestCache? _sessions;
    private readonly ICalendarRenderAccessCache? _access;

    /// <param name="feature">The annotation switch (<c>FF_CALENDAR_ANNOTATIONS</c>).</param>
    /// <param name="resolver">Resolves the calendar a page shows into the scope the permissions are computed for.</param>
    /// <param name="authorizer">What the caller may do on the calendar (Free Text, notes, moderation).</param>
    /// <param name="validator">Validates the anchors the configuration names.</param>
    /// <param name="preferences">The caller's stored mode per calendar.</param>
    /// <param name="db">The scoped database context.</param>
    /// <param name="time">The clock (today's date for the anchors).</param>
    /// <param name="sessions">FX-5 (R143): the request's draft-session cache (registered scoped). The page's own lookup of its
    /// draft has already put the session there, so the check of the caller's own draft needs no read; without it (a caller that
    /// builds this class by hand) the session is read here, as before.</param>
    /// <param name="access">ANN-PERF (R162): the request's scope-and-permission cache (registered scoped), shared with the grid
    /// builder, so the page render resolves the calendar and evaluates the viewer's permissions once. Without it (a caller that
    /// builds this class by hand) the resolver and the authorizer are asked directly, as before.</param>
    public CalendarModeConfigBuilder(
        IAnnotationFeature feature,
        ICalendarScopeResolver resolver,
        ICalendarAnnotationAuthorizer authorizer,
        ICalendarAnchorValidator validator,
        ICalendarModePreferenceService preferences,
        AppDbContext db,
        TimeProvider time,
        IDraftSessionRequestCache? sessions = null,
        ICalendarRenderAccessCache? access = null)
    {
        _feature = feature;
        _resolver = resolver;
        _authorizer = authorizer;
        _validator = validator;
        _preferences = preferences;
        _db = db;
        _time = time;
        _sessions = sessions;
        _access = access;
    }

    /// <inheritdoc/>
    public Task<AnnotationConfig?> ForShiftsAsync(ClaimsPrincipal user, int? moleculeId, int? jobTypeId, int? tabId,
        bool quickEntryToggleRendered, bool canAssign, int? activeDraftId)
    {
        var calendar = moleculeId is > 0 && jobTypeId is null or > 0 && tabId is null or > 0
            ? CalendarRef.Shifts(moleculeId.Value, jobTypeId, tabId)
            : null;
        return BuildCalendarAsync(user, calendar, quickEntryToggleRendered, canAssign, activeDraftId);
    }

    /// <inheritdoc/>
    public Task<AnnotationConfig?> ForChoresAsync(ClaimsPrincipal user, int? moleculeId, bool quickEntryToggleRendered,
        bool canAssign, int? activeDraftId)
    {
        var calendar = moleculeId is > 0 ? CalendarRef.Chores(moleculeId.Value) : null;
        // R112: with modes on, Chores offers Quick Entry only to a CanEdit (assign) user. A note writer without CanEdit
        // writes through Free Text; the legacy note mode (their only use of today's toggle) exists only with the switch off.
        return BuildCalendarAsync(user, calendar, quickEntryToggleRendered && canAssign, canAssign, activeDraftId);
    }

    /// <inheritdoc/>
    public Task<AnnotationConfig?> ForOnDutyAsync(ClaimsPrincipal user, int? areaId, bool quickEntryToggleRendered,
        bool canAssign, int? activeDraftId)
    {
        var calendar = areaId is > 0 ? CalendarRef.OnDuty(areaId.Value) : null;
        return BuildCalendarAsync(user, calendar, quickEntryToggleRendered, canAssign, activeDraftId);
    }

    /// <inheritdoc/>
    public Task<AnnotationConfig?> ForOverviewAsync(ClaimsPrincipal user, int deskCompanyId, bool quickEntryToggleRendered)
    {
        var calendar = deskCompanyId > 0 ? CalendarRef.Overview(deskCompanyId) : null;
        // Today's Overview toggle carries data-can-assign="false"; Overview has no Draft Mode.
        return BuildCalendarAsync(user, calendar, quickEntryToggleRendered, canAssign: false, activeDraftId: null);
    }

    /// <inheritdoc/>
    public async Task<AnnotationConfig?> ForTeamAsync(ClaimsPrincipal user, int? deskCompanyId, bool quickEntryToggleRendered)
    {
        if (!await _feature.IsEnabledAsync() || !TryGetUserId(user, out var userId))
            return null;

        var key = deskCompanyId is > 0
            ? string.Create(CultureInfo.InvariantCulture, $"team:{deskCompanyId.Value}")
            : string.Empty;
        return new AnnotationConfig
        {
            ScopeKey = key,
            CalendarKey = key,
            Enabled = true,
            UserId = userId,
            Mode = key.Length > 0 ? await _preferences.GetAsync(userId, key) : CalendarInteractionMode.Regular,
            FreeTextModeAvailable = false, // Team has no annotation scope: Regular and Quick Entry only
            QuickEntryAvailable = quickEntryToggleRendered,
            CanAssign = false,             // today's Team toggle carries data-can-assign="false"
            LegacyChoreNoteMode = false
        };
    }

    private async Task<AnnotationConfig?> BuildCalendarAsync(ClaimsPrincipal user, CalendarRef? calendar,
        bool quickEntryToggleRendered, bool canAssign, int? activeDraftId)
    {
        if (!await _feature.IsEnabledAsync() || !TryGetUserId(user, out var userId))
            return null;

        var context = calendar is null ? null
            : _access is not null ? await _access.ResolveAsync(calendar.ScopeKey, userId)
            : await _resolver.ResolveAsync(calendar.ScopeKey, userId);
        if (calendar is null || context is not { CanView: true })
        {
            // No calendar the caller may view: nothing can be stored for it (the Mode endpoint would answer 404) and no
            // annotation is writable. The selector still offers Regular / Quick Entry for this page.
            return new AnnotationConfig
            {
                Enabled = true,
                UserId = userId,
                Mode = CalendarInteractionMode.Regular,
                QuickEntryAvailable = quickEntryToggleRendered,
                CanAssign = canAssign,
                LegacyChoreNoteMode = false
            };
        }

        var permissions = _access is not null
            ? await _access.GetPermissionsAsync(context, userId)
            : await _authorizer.GetPermissionsAsync(context, userId);
        return new AnnotationConfig
        {
            ScopeKey = calendar.ScopeKey,
            CalendarKey = calendar.CalendarKey,
            TabId = calendar.TabId,
            Enabled = true,
            UserId = userId,
            Mode = await _preferences.GetAsync(userId, calendar.CalendarKey),
            FreeTextModeAvailable = await HasWritableFreeTextAnchorAsync(permissions, calendar, userId),
            QuickEntryAvailable = quickEntryToggleRendered,
            CanAssign = canAssign,
            LegacyChoreNoteMode = false,
            DraftSessionId = await OwnActiveDraftAsync(activeDraftId, userId, calendar)
        };
    }

    /// <summary>
    /// "Free Text iff the caller has ≥1 writable anchor" (05 §9), asked of the authorizer's pure rule
    /// <see cref="CalendarAnnotationPermissions.CanWriteFreeText"/> — the rule the endpoints apply — on the anchors
    /// that can make a difference: the date header (covers the calendar-wide assigner rules: Shifts / Chores / On-Duty
    /// A_cal and Overview's D21; On-Duty's duty slots follow the same rule), every shift type the caller assigns (a
    /// slot-only assigner, RD-03) and the caller's own person-day (Self, PDR-03 / R102). Slot and person-day anchors go
    /// through the anchor validator first, exactly as a write would (a type not on the level, a caller not on the
    /// roster). The date is today: the header and the roster do not depend on it.
    /// </summary>
    private async Task<bool> HasWritableFreeTextAnchorAsync(CalendarAnnotationPermissions permissions, CalendarRef calendar,
        int userId)
    {
        // R101: N gates every write; a read-only level (inactive tab, Team projection) takes none.
        if (!permissions.CanView || permissions.IsReadOnly || !permissions.HasNotePermission)
            return false;

        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

        var header = new CellAnchor(calendar, AnnotationAnchorKind.DateHeader, today, 0);
        if (permissions.CanWriteFreeText(header, SubjectFacts.None))
            return true;

        if (calendar.Kind == AnnotationCalendarKind.Shifts)
        {
            foreach (var shiftTypeId in permissions.AssignableShiftTypeIds.Order())
            {
                var slot = new CellAnchor(calendar, AnnotationAnchorKind.ShiftSlot, today, shiftTypeId);
                if (permissions.CanWriteFreeText(slot, SubjectFacts.None) && (await _validator.ValidateAsync(slot)).Ok)
                    return true;
            }
        }

        if (calendar.Kind is AnnotationCalendarKind.Shifts or AnnotationCalendarKind.Chores or AnnotationCalendarKind.Overview)
        {
            var ownDay = new CellAnchor(calendar, AnnotationAnchorKind.PersonDay, today, userId);
            var validation = await _validator.ValidateAsync(ownDay);
            if (validation.Ok && permissions.CanWriteFreeText(ownDay, validation.SubjectFacts))
                return true;
        }

        return false;
    }

    /// <summary>The page's active draft id, kept only if it is the caller's own ACTIVE draft of this very calendar
    /// (surface, molecule and job type, or area). Overview has no Draft Mode.</summary>
    private async Task<int?> OwnActiveDraftAsync(int? draftId, int userId, CalendarRef calendar)
    {
        if (draftId is not > 0)
            return null;

        // FX-5 (R143): the session the page already read (one read per request, shared with the grid builder and the
        // Draft-commit hook), checked in memory; read here only when this builder has no request cache or the page did not
        // read this session.
        var session = _sessions is not null
            ? await _sessions.GetAsync(draftId.Value)
            : await _db.DraftSessions.AsNoTracking().FirstOrDefaultAsync(d => d.Id == draftId.Value);
        if (session is null || session.OwnerUserId != userId || session.Status != DraftSessionStatus.Active)
            return null;

        var ofThisCalendar = calendar.Kind switch
        {
            AnnotationCalendarKind.Shifts => session.Surface == DraftSurface.Shifts
                && session.MoleculeId == calendar.MoleculeId && session.JobTypeId == calendar.JobTypeId,
            AnnotationCalendarKind.Chores => session.Surface == DraftSurface.Chores
                && session.MoleculeId == calendar.MoleculeId,
            AnnotationCalendarKind.OnDuty => session.Surface == DraftSurface.OnCall
                && session.AreaId == calendar.AreaId,
            _ => false
        };
        return ofThisCalendar ? draftId : null;
    }

    private static bool TryGetUserId(ClaimsPrincipal? user, out int userId) =>
        int.TryParse(user?.FindFirst(ClaimTypes.NameIdentifier)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
            out userId) && userId > 0;
}
