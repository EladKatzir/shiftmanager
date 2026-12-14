using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using System.Globalization;

namespace ShiftManager.Hubs;

/// <summary>
/// SignalR hub for real-time calendar updates.
/// Clients join groups based on calendar scope (molecule+jobtype, area, company).
/// <para>Join rules (FND-05, DEF-HUB): with the annotation switch OFF the legacy claim-desk rules below apply unchanged.
/// With the switch ON a join follows the VIEW rules of the calendar the group belongs to — the same rules the page and
/// the annotation endpoints use — so switched members, Assigners on area-wide Chores and AreaAdmins on sibling
/// molecules receive the events of what they can see, and nobody else does (<see cref="ValidateViewAccessAsync"/>).</para>
/// </summary>
[Authorize]
public class CalendarHub : Hub
{
    private readonly ILogger<CalendarHub> _logger;
    private readonly AppDbContext _db;
    private readonly IRateLimitingService _rateLimiter;
    private readonly IGrantService _grantService;
    private readonly IAnnotationFeature _annotationFeature;
    private readonly ICalendarScopeResolver _scopeResolver;
    private readonly ITenantResolver _tenantResolver;
    private readonly IHttpContextAccessor _httpContextAccessor;

    private const int HubRateLimitMaxAttempts = 30;
    private const int HubRateLimitWindowMinutes = 1;

    public CalendarHub(ILogger<CalendarHub> logger, AppDbContext db, IRateLimitingService rateLimiter, IGrantService grantService,
        IAnnotationFeature annotationFeature, ICalendarScopeResolver scopeResolver, ITenantResolver tenantResolver,
        IHttpContextAccessor httpContextAccessor)
    {
        _logger = logger;
        _db = db;
        _rateLimiter = rateLimiter;
        _grantService = grantService;
        _annotationFeature = annotationFeature;
        _scopeResolver = scopeResolver;
        _tenantResolver = tenantResolver;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Join a calendar group to receive updates for that scope.
    /// Group names follow pattern: "{calendarType}-{scope}"
    /// Examples: "shifts-5-3" (moleculeId=5, jobTypeId=3), "oncall-2" (areaId=2), "overview-7" (companyId=7)
    /// </summary>
    public async Task JoinCalendarGroup(string groupName)
    {
        var userId = GetUserId();
        if (userId == "unknown")
        {
            _logger.LogError("JoinCalendarGroup called without NameIdentifier claim (Connection: {ConnectionId})", Context.ConnectionId);
            return;
        }

        var rateLimitKey = $"hub:{userId}:join";
        if (!_rateLimiter.IsAllowed(rateLimitKey, HubRateLimitMaxAttempts, HubRateLimitWindowMinutes))
        {
            _logger.LogWarning("Rate limit exceeded for JoinCalendarGroup by user {UserId} (Connection: {ConnectionId})", userId, Context.ConnectionId);
            return;
        }

        if (!await ValidateGroupAccessAsync(groupName))
        {
            _logger.LogWarning("Connection {ConnectionId} denied access to group {GroupName}", Context.ConnectionId, groupName);
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        _logger.LogDebug("Connection {ConnectionId} joined group {GroupName}", Context.ConnectionId, groupName);
    }

    /// <summary>
    /// Leave a calendar group (e.g., when switching filters or leaving page).
    /// </summary>
    public async Task LeaveCalendarGroup(string groupName)
    {
        var userId = GetUserId();
        if (userId == "unknown")
        {
            _logger.LogError("LeaveCalendarGroup called without NameIdentifier claim (Connection: {ConnectionId})", Context.ConnectionId);
            return;
        }

        var rateLimitKey = $"hub:{userId}:leave";
        if (!_rateLimiter.IsAllowed(rateLimitKey, HubRateLimitMaxAttempts, HubRateLimitWindowMinutes))
        {
            _logger.LogWarning("Rate limit exceeded for LeaveCalendarGroup by user {UserId} (Connection: {ConnectionId})", userId, Context.ConnectionId);
            return;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
        _logger.LogDebug("Connection {ConnectionId} left group {GroupName}", Context.ConnectionId, groupName);
    }

    /// <summary>
    /// Called when client disconnects - cleanup is automatic.
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (exception != null)
        {
            _logger.LogWarning(exception, "Connection {ConnectionId} disconnected with error", Context.ConnectionId);
        }
        else
        {
            _logger.LogDebug("Connection {ConnectionId} disconnected", Context.ConnectionId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Called when client connects - log for debugging.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId();
        _logger.LogDebug("Connection {ConnectionId} connected (User: {UserId})", Context.ConnectionId, userId);
        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Extracts the user ID from claims for rate limiting keying.
    /// Returns "unknown" if the claim is not present (should not happen for [Authorize] hub).
    /// </summary>
    private string GetUserId()
    {
        return Context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "unknown";
    }

    /// <summary>
    /// Validates that the current user is authorized to join the requested group.
    /// Prevents cross-tenant real-time data leaks by checking group scope against user's company.
    /// </summary>
    private async Task<bool> ValidateGroupAccessAsync(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName))
            return false;

        // FND-05: the switch decides which rule set applies; the legacy branch below is untouched.
        if (await _annotationFeature.IsEnabledAsync())
            return await ValidateViewAccessAsync(groupName);

        var companyIdClaim = Context.User?.FindFirst("CompanyId")?.Value;
        if (string.IsNullOrEmpty(companyIdClaim) || !int.TryParse(companyIdClaim, out var userCompanyId))
            return false;

        var parts = groupName.Split('-');
        if (parts.Length < 2)
            return false;

        var groupType = parts[0];

        switch (groupType)
        {
            case "overview":
                // overview-{companyId} — direct company match
                if (int.TryParse(parts[1], out var overviewCompanyId))
                    return overviewCompanyId == userCompanyId;
                return false;

            case "shifts":
                // shifts-{moleculeId}-{jobTypeId} — validate molecule belongs to user's company
                if (parts.Length >= 3 && int.TryParse(parts[1], out var shiftsMoleculeId))
                {
                    if (await MoleculeBelongsToCompanyAsync(shiftsMoleculeId, userCompanyId))
                        return true;
                    return await DirectorHasMoleculeAccessAsync(shiftsMoleculeId);
                }
                return false;

            case "chores":
                // chores-{moleculeId} — validate molecule belongs to user's company
                if (int.TryParse(parts[1], out var choresMoleculeId))
                {
                    if (await MoleculeBelongsToCompanyAsync(choresMoleculeId, userCompanyId))
                        return true;
                    // FX-1 (C35): since R93 the Chores page shows a switched member the ACTIVE desk's molecule, so its live
                    // updates must reach them too. The tenant resolver validates the switch (Owner selector; member cookie
                    // against the MemberCompanyIds claim). The claim desk stays accepted above (nobody loses a join) and
                    // when no active desk can be established the rule is exactly the legacy one.
                    var activeDeskId = ActiveDeskIdOrZero();
                    if (activeDeskId > 0 && activeDeskId != userCompanyId
                        && await MoleculeBelongsToCompanyAsync(choresMoleculeId, activeDeskId))
                        return true;
                    return await DirectorHasMoleculeAccessAsync(choresMoleculeId);
                }
                return false;

            case "oncall":
                // oncall-{areaId} — validate area is accessible to user's company
                if (int.TryParse(parts[1], out var oncallAreaId))
                {
                    if (await AreaBelongsToCompanyAsync(oncallAreaId, userCompanyId))
                        return true;
                    return await DirectorHasAreaAccessAsync(oncallAreaId);
                }
                return false;

            case "team":
                // FX-2 round 3: the Team page's live channel exists with the switch on only; the legacy rule set has no such group.
                return false;

            default:
                _logger.LogWarning("Unknown group type '{GroupType}' in group name '{GroupName}'", groupType, groupName);
                return false;
        }
    }

    /// <summary>
    /// FND-05 (switch ON): a join follows the view rules of the group's calendar (05 §10), evaluated server-side for the
    /// caller of THIS connection — the group name is only parsed, never trusted:
    /// <list type="bullet">
    /// <item><c>overview-{c}</c>: <c>c</c> is the caller's ACTIVE desk (switcher-aware — Owner selector, or the member
    /// cookie validated against the MemberCompanyIds claim), through <see cref="ICalendarScopeResolver"/>. A desk the
    /// caller only sees as a Team projection is refused: the Overview page renders the active desk only.</item>
    /// <item><c>team-{c}</c> (FX-2 round 3): the same resolver scope as the Overview, but the Team projection's read-only state is
    /// ALLOWED - the active desk or a desk in <c>GetShiftVisibleCompanyIdsAsync</c>, inside the active desk's Project, which is
    /// the Team page's own picker rule.</item>
    /// <item><c>shifts-{m}-{jt}</c>: molecule <c>m</c> is active, in the active desk's Project, and viewable by
    /// <see cref="ShiftCalendarAccess"/> (ViewShifts reach plus the active desk's molecule) — the Shifts page's rule.
    /// Decided per molecule (the job type part may be 0 for shared rows and Tech), as every event of the group concerns
    /// molecule <c>m</c>.</item>
    /// <item><c>chores-{m}</c>: the resolver's Chores rule (ViewChores ∪ AssignChores ∪ the active desk's molecule,
    /// Project-bounded).</item>
    /// <item><c>oncall-{a}</c>: the resolver's On-Duty rule (Project-bounded areas).</item>
    /// </list>
    /// Anything else — another spelling, an unknown prefix, no caller — is refused.
    /// </summary>
    private async Task<bool> ValidateViewAccessAsync(string groupName)
    {
        if (!int.TryParse(GetUserId(), NumberStyles.None, CultureInfo.InvariantCulture, out var userId) || userId <= 0)
            return false;

        if (!TryParseCanonicalGroup(groupName, out var group))
        {
            _logger.LogWarning("Non-canonical group name '{GroupName}' refused", groupName);
            return false;
        }

        // Without an HttpContext anywhere the active desk is 0 and the join is refused (fail closed).
        EnsureHttpContextForTenantResolver();

        if (group.Kind == ShiftsGroupKind)
        {
            var moleculeId = int.Parse(group.Id, NumberStyles.None, CultureInfo.InvariantCulture);
            return await CanViewShiftsMoleculeAsync(userId, moleculeId);
        }

        var id = group.Id;
        var scopeKey = group.Kind switch
        {
            "overview" => "overview:" + id,
            // Team (FX-2 round 3): the same desk scope - the Team page's own rule, evaluated by the one resolver.
            TeamGroupKind => "overview:" + id,
            "chores" => "chores:" + id,
            _ => "onduty:" + id
        };
        var context = await _scopeResolver.ResolveAsync(scopeKey, userId);
        if (!context.CanView)
            return false;
        // Team: the active desk or a desk the caller can open on Team - the projection's read-only state is exactly what Team shows.
        if (group.Kind == TeamGroupKind)
            return true;
        // Overview: the active desk only (a Team projection is read-only and has no live Overview page).
        return context.Ref.Kind != AnnotationCalendarKind.Overview || context.ReadOnlyReason is null;
    }

    /// <summary>The tenant resolver reads the switcher state from the HttpContext. A WebSocket or SSE connection still
    /// runs in its request's flow; a long-polling one may not, so the connection's own HttpContext is supplied here — inside
    /// this invocation only (an async method's AsyncLocal writes do not flow back to its caller).</summary>
    private void EnsureHttpContextForTenantResolver()
    {
        if (_httpContextAccessor.HttpContext is null && Context.GetHttpContext() is { } connectionHttp)
            _httpContextAccessor.HttpContext = connectionHttp;
    }

    /// <summary>The caller's ACTIVE (switcher-aware) desk; 0 when it cannot be established.</summary>
    private int ActiveDeskIdOrZero()
    {
        EnsureHttpContextForTenantResolver();
        return _tenantResolver.GetCurrentTenantId();
    }

    private const string ShiftsGroupKind = "shifts";

    /// <summary>FX-2 round 3: the Team page's group kind (<c>team-{companyId}</c>).</summary>
    private const string TeamGroupKind = "team";

    /// <summary>A canonical group name's parts: <see cref="Kind"/> "shifts" | "overview" | "chores" | "oncall" | "team";
    /// <see cref="Id"/> the molecule (shifts) or the single id, as written (1-10 ASCII digits, no leading zero, not
    /// range-checked); <see cref="JobType"/> the Shifts job-type part ("0" or digits), null for the other kinds.</summary>
    internal readonly record struct CanonicalGroupName(string Kind, string Id, string? JobType);

    /// <summary>The longest canonical name: <c>shifts-{10 digits}-{10 digits}</c>.</summary>
    private const int MaxGroupNameLength = 28;

    /// <summary>FND-05 (switch ON): parses a group name in its canonical spelling (<see cref="CalendarGroups"/>) — ASCII
    /// digits, no leading zero, the whole string; only a Shifts job type may be 0. False for anything else.
    /// <para>FLK-1: one bounded, ordinal pass — a pure function of the input. It replaces a Regex with a 100 ms match
    /// timeout whose timeout (wall time: a stalled thread) silently refused a canonical join. The accepted names and
    /// their parts are exactly the original pattern's (pinned by <c>CalendarHubGroupNameParseTests</c> against a copy of
    /// it): <c>(overview|chores|oncall)-{id}</c> | <c>shifts-{id}-(0|{id})</c>, id = <c>[1-9][0-9]{0,9}</c>.</para>
    /// </summary>
    internal static bool TryParseCanonicalGroup(string? groupName, out CanonicalGroupName group)
    {
        group = default;
        if (string.IsNullOrEmpty(groupName) || groupName.Length > MaxGroupNameLength)
            return false;

        var rest = groupName.AsSpan();
        if (TrySkip(ref rest, "shifts-"))
        {
            if (!TryReadId(ref rest, out var moleculeId) || !TrySkip(ref rest, "-"))
                return false;
            string jobType;
            if (TrySkip(ref rest, "0"))
                jobType = "0";
            else if (!TryReadId(ref rest, out jobType))
                return false;
            if (!rest.IsEmpty)
                return false;
            group = new CanonicalGroupName(ShiftsGroupKind, moleculeId, jobType);
            return true;
        }

        string kind;
        if (TrySkip(ref rest, "overview-"))
            kind = "overview";
        else if (TrySkip(ref rest, "chores-"))
            kind = "chores";
        else if (TrySkip(ref rest, "oncall-"))
            kind = "oncall";
        else if (TrySkip(ref rest, TeamGroupKind + "-"))
            kind = TeamGroupKind;
        else
            return false;
        if (!TryReadId(ref rest, out var id) || !rest.IsEmpty)
            return false;
        group = new CanonicalGroupName(kind, id, null);
        return true;
    }

    private static bool TrySkip(ref ReadOnlySpan<char> rest, string literal)
    {
        if (!rest.StartsWith(literal, StringComparison.Ordinal))
            return false;
        rest = rest[literal.Length..];
        return true;
    }

    /// <summary><c>[1-9][0-9]{0,9}</c> as the whole run of ASCII digits at the start (a longer run cannot be followed
    /// by the "-" or end the grammar needs, so the pattern refused it too); the digits as written, not range-checked.</summary>
    private static bool TryReadId(ref ReadOnlySpan<char> rest, out string id)
    {
        id = string.Empty;
        var length = 0;
        while (length < rest.Length && rest[length] is >= '0' and <= '9')
            length++;
        if (length is 0 or > 10 || rest[0] == '0')
            return false;
        id = rest[..length].ToString();
        rest = rest[length..];
        return true;
    }

    /// <summary>The Shifts page's molecule rule, Project-bounded like every annotation read (PDR-09).</summary>
    private async Task<bool> CanViewShiftsMoleculeAsync(int userId, int moleculeId)
    {
        var activeDesk = await CalendarActiveDesk.ResolveAsync(_db, _tenantResolver);
        if (activeDesk is null)
            return false;

        var moleculeProjectId = await _db.Molecules
            .Where(m => m.Id == moleculeId && m.IsActive)
            .Select(m => (int?)m.Area.ProjectId)
            .FirstOrDefaultAsync();
        if (moleculeProjectId != activeDesk.ProjectId)
            return false;

        var viewable = await ShiftCalendarAccess.GetViewableMoleculeIdsAsync(_db, _grantService, userId, activeDesk.MoleculeId);
        return viewable.Contains(moleculeId);
    }

    /// <summary>
    /// Checks if the given molecule is associated with the user's company.
    /// </summary>
    private async Task<bool> MoleculeBelongsToCompanyAsync(int moleculeId, int companyId)
    {
        // SECURITY-AUDITED: SAFE — validates tenant scope; IgnoreQueryFilters needed to check cross-tenant molecule ownership
        return await _db.Companies.IgnoreQueryFilters()
            .AnyAsync(c => c.Id == companyId && c.MoleculeId == moleculeId);
    }

    /// <summary>
    /// Checks if the given area is associated with the user's company (via molecule).
    /// </summary>
    private async Task<bool> AreaBelongsToCompanyAsync(int areaId, int companyId)
    {
        // SECURITY-AUDITED: SAFE — validates tenant scope; IgnoreQueryFilters needed to check cross-tenant area ownership
        return await _db.Companies.IgnoreQueryFilters()
            .AnyAsync(c => c.Id == companyId && c.Molecule != null && c.Molecule.AreaId == areaId);
    }

    /// <summary>
    /// Fallback: checks if the current user has DirectorHubAccess grant for any company in the given molecule.
    /// Only called when the direct company check fails (most users pass the direct check).
    /// </summary>
    private async Task<bool> DirectorHasMoleculeAccessAsync(int moleculeId)
    {
        var userIdStr = GetUserId();
        if (!int.TryParse(userIdStr, out var userId))
            return false;

        var accessibleCompanyIds = await _grantService.GetAccessibleCompanyIdsForGrantAsync(userId, "DirectorHubAccess");
        if (accessibleCompanyIds.Count == 0)
            return false;

        // SECURITY-AUDITED: SAFE — Directors need cross-company molecule lookup to validate SignalR group access
        var moleculeCompanyIds = await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.MoleculeId == moleculeId)
            .Select(c => c.Id)
            .ToListAsync();

        return accessibleCompanyIds.Intersect(moleculeCompanyIds).Any();
    }

    /// <summary>
    /// Fallback: checks if the current user has DirectorHubAccess grant for any company in the given area.
    /// Only called when the direct company check fails.
    /// </summary>
    private async Task<bool> DirectorHasAreaAccessAsync(int areaId)
    {
        var userIdStr = GetUserId();
        if (!int.TryParse(userIdStr, out var userId))
            return false;

        var accessibleCompanyIds = await _grantService.GetAccessibleCompanyIdsForGrantAsync(userId, "DirectorHubAccess");
        if (accessibleCompanyIds.Count == 0)
            return false;

        // SECURITY-AUDITED: SAFE — Directors need cross-company area lookup to validate SignalR group access
        var areaCompanyIds = await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.Molecule != null && c.Molecule.AreaId == areaId)
            .Select(c => c.Id)
            .ToListAsync();

        return accessibleCompanyIds.Intersect(areaCompanyIds).Any();
    }
}

/// <summary>
/// DTOs for calendar events sent via SignalR.
/// </summary>
public record CalendarAssignmentChangedEvent(
    int ShiftInstanceId,
    int? UserId,
    string? UserDisplayName,
    DateOnly Date,
    int ShiftTypeId,
    string ShiftTypeName,
    string ChangeType // "assigned" | "unassigned"
);

public record CalendarCapacityChangedEvent(
    int ShiftTypeId,
    DateOnly Date,
    int NewCapacity,
    int AssignedCount
);

public record CalendarNoteChangedEvent(
    int UserId,
    DateOnly Date,
    string? Note,
    string ChangeType // "created" | "updated" | "deleted"
);

public record CalendarTextEntryChangedEvent(
    int TextEntryId,
    int UserId,
    DateOnly Date,
    string? Text,
    string ChangeType // "created" | "deleted"
);

/// <summary>
/// A day note was added or removed on a Shifts calendar. Carries TabId so a viewer standing on a
/// different tab of the same (molecule, jobType) calendar can ignore an event that does not affect
/// what they are looking at — the hub group is keyed to (molecule, jobType) only.
/// </summary>
public record CalendarDayNoteChangedEvent(
    int DayNoteId,
    int MoleculeId,
    int? JobTypeId,
    int? TabId,
    DateOnly Date,
    string ChangeType // "created" | "deleted"
);

/// <summary>
/// FX-2 round 2: the calendar tabs of one Shifts calendar (molecule + job type) changed - a tab was created, renamed, deleted, or its
/// desks / shift types were re-chosen. Ids and the change type only (never a tab name). Sent as <c>TabsChanged</c> to that
/// calendar's own group; the Shifts page answers with a (guarded) reload, because the tab strip sits outside the swapped grid.
/// </summary>
public record CalendarTabsChangedEvent(
    int MoleculeId,
    int? JobTypeId,
    int? TabId,
    string ChangeType // "created" | "updated" | "deleted"
);

public record CalendarChoreChangedEvent(
    int ChoreId,
    int? UserId,
    DateOnly Date,
    int ChoreTypeId,
    string ChoreTypeName,
    string ChangeType // "assigned" | "unassigned" | "updated"
);

/// <summary>
/// FND-05 (05 §10): a Free Text or Cell Note of one calendar level changed. CONTENT-FREE by design — no text, no
/// author, no editor (NT-27): a client that cares refetches the cell through the authorized endpoints. Sent to the
/// calendar's existing group and never filtered by tab on the server (the client filters by <see cref="TabId"/>).
/// <see cref="AnchorKind"/> is the wire name ("header" | "person" | "slot" | "duty"), <see cref="Kind"/> is
/// "freeText" | "note", <see cref="Version"/> the version the change produced (own-echo filter), and
/// <see cref="ChangeType"/> "saved" | "cleared" | "restored" (Free Text) or "created" | "edited" | "deleted" |
/// "restored" (note).
/// </summary>
public record CalendarAnnotationChangedEvent(
    string ScopeKey,
    string CalendarKey,
    int? TabId,
    string AnchorKind,
    DateOnly Date,
    int TargetId,
    string Kind,
    int Version,
    string ChangeType
);

/// <summary>FND-05 (05 §10): many annotations of one calendar changed at once (a large draft commit) — the client does
/// one guarded grid refresh for [<see cref="From"/>, <see cref="To"/>]. Content-free.</summary>
public record AnnotationsBulkChangedEvent(
    string CalendarKey,
    DateOnly From,
    DateOnly To
);

public record CalendarOnCallChangedEvent(
    int OnDutyId,
    int? PrimaryUserId,
    int? BackupUserId,
    DateOnly Date,
    int OnDutyTypeId,
    string OnDutyTypeName,
    string ChangeType // "assigned" | "unassigned" | "updated"
);

/// <summary>
/// Service for sending calendar updates to connected clients.
/// Inject this into services/controllers that modify calendar data.
/// </summary>
public interface ICalendarNotificationService
{
    Task NotifyAssignmentChangedAsync(string groupName, CalendarAssignmentChangedEvent evt);
    Task NotifyCapacityChangedAsync(string groupName, CalendarCapacityChangedEvent evt);
    Task NotifyNoteChangedAsync(string groupName, CalendarNoteChangedEvent evt);
    Task NotifyTextEntryChangedAsync(string groupName, CalendarTextEntryChangedEvent evt);
    Task NotifyDayNoteChangedAsync(string groupName, CalendarDayNoteChangedEvent evt);
    Task NotifyChoreChangedAsync(string groupName, CalendarChoreChangedEvent evt);
    Task NotifyOnCallChangedAsync(string groupName, CalendarOnCallChangedEvent evt);
    /// <summary>FX-2 round 2: sends the <c>TabsChanged</c> event (the calendar tabs of a Shifts calendar changed) to <paramref name="groupName"/>.</summary>
    Task NotifyTabsChangedAsync(string groupName, CalendarTabsChangedEvent evt);
    /// <summary>FND-05: sends the content-free <c>AnnotationChanged</c> event to <paramref name="groupName"/>.</summary>
    Task NotifyAnnotationChangedAsync(string groupName, CalendarAnnotationChangedEvent evt);
    /// <summary>FND-05: sends the content-free <c>AnnotationsBulkChanged</c> event to <paramref name="groupName"/>.</summary>
    Task NotifyAnnotationsBulkChangedAsync(string groupName, AnnotationsBulkChangedEvent evt);
}

public class CalendarNotificationService : ICalendarNotificationService
{
    private readonly IHubContext<CalendarHub> _hubContext;
    private readonly ILogger<CalendarNotificationService> _logger;
    private readonly IAnnotationFeature? _annotationFeature;

    public CalendarNotificationService(
        IHubContext<CalendarHub> hubContext,
        ILogger<CalendarNotificationService> logger,
        IAnnotationFeature? annotationFeature = null)
    {
        _hubContext = hubContext;
        _logger = logger;
        _annotationFeature = annotationFeature;
    }

    public async Task NotifyAssignmentChangedAsync(string groupName, CalendarAssignmentChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of assignment change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("AssignmentChanged", evt);
        await MirrorToTeamAsync(groupName, "AssignmentChanged", _ => evt with { UserId = null, UserDisplayName = null });
    }

    public async Task NotifyCapacityChangedAsync(string groupName, CalendarCapacityChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of capacity change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("CapacityChanged", evt);
        await MirrorToTeamAsync(groupName, "CapacityChanged", _ => evt);
    }

    public async Task NotifyNoteChangedAsync(string groupName, CalendarNoteChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of note change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("NoteChanged", evt);
        await MirrorToTeamAsync(groupName, "NoteChanged", _ => evt with { UserId = 0, Note = null });
    }

    public async Task NotifyTextEntryChangedAsync(string groupName, CalendarTextEntryChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of text entry change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("TextEntryChanged", evt);
        await MirrorToTeamAsync(groupName, "TextEntryChanged", _ => evt with { UserId = 0, Text = null });
    }

    public async Task NotifyDayNoteChangedAsync(string groupName, CalendarDayNoteChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of day note change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("DayNoteChanged", evt);
        await MirrorToTeamAsync(groupName, "DayNoteChanged", _ => evt);
    }

    public async Task NotifyChoreChangedAsync(string groupName, CalendarChoreChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of chore change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("ChoreChanged", evt);
        await MirrorToTeamAsync(groupName, "ChoreChanged", _ => evt with { UserId = null });
    }

    public async Task NotifyOnCallChangedAsync(string groupName, CalendarOnCallChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of on-call change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("OnCallChanged", evt);
        await MirrorToTeamAsync(groupName, "OnCallChanged", _ => evt with { PrimaryUserId = null, BackupUserId = null });
    }

    public async Task NotifyTabsChangedAsync(string groupName, CalendarTabsChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of calendar tabs change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("TabsChanged", evt);
        await MirrorToTeamAsync(groupName, "TabsChanged", _ => evt);
    }

    public async Task NotifyAnnotationChangedAsync(string groupName, CalendarAnnotationChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of annotation change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("AnnotationChanged", evt);
        if (string.Equals(evt.AnchorKind, "person", StringComparison.OrdinalIgnoreCase))
        {
            // A person cell of the Overview (its TargetId is a person id): the Overview roster is wider than the Team roster (inactive
            // people, Group users, people with no job type of the molecule), so naming the person would tell a Team viewer about someone
            // the page does not list. The copy is the content-free "this day changed": one guarded grid refresh, which then reads through
            // the endpoints that apply the Team page's own roster gate.
            await MirrorToTeamAsync(groupName, "AnnotationsBulkChanged", desk => new AnnotationsBulkChangedEvent(TeamCalendarKey(desk), evt.Date, evt.Date));
            return;
        }
        await MirrorToTeamAsync(groupName, "AnnotationChanged", desk => evt with { CalendarKey = TeamCalendarKey(desk) });
    }

    public async Task NotifyAnnotationsBulkChangedAsync(string groupName, AnnotationsBulkChangedEvent evt)
    {
        _logger.LogDebug("Notifying group {GroupName} of bulk annotation change: {Event}", groupName, evt);
        await _hubContext.Clients.Group(groupName).SendAsync("AnnotationsBulkChanged", evt);
        await MirrorToTeamAsync(groupName, "AnnotationsBulkChanged", desk => evt with { CalendarKey = TeamCalendarKey(desk) });
    }

    /// <summary>
    /// FX-2 round 3 (Team realtime): what a desk's <c>overview-{c}</c> group receives is copied to <c>team-{c}</c> - the group of the Team
    /// page, which shows the same desk's data read-only. Only while FF_CALENDAR_ANNOTATIONS is on (the hub refuses a Team join
    /// otherwise, so nobody could be listening); only for an Overview group; free text is already stripped by the caller. Best effort
    /// after the primary send: a failing copy (or a failing switch read) is logged and never fails the send that already happened.
    /// Round 4 (re-review I-A, SEC-1): the Overview roster is wider than the Team roster, so a copy never names a person - every person id
    /// and display name is blanked by the callers above (the Team page reads none of them: every event is a guarded refresh), and a
    /// person-cell annotation event becomes a content-free <c>AnnotationsBulkChanged</c> of its day.
    /// </summary>
    private async Task MirrorToTeamAsync<T>(string groupName, string method, Func<int, T> copyFor)
    {
        if (_annotationFeature is null || !TryGetOverviewDesk(groupName, out var companyId))
            return;
        try
        {
            if (!await _annotationFeature.IsEnabledAsync())
                return;
            await _hubContext.Clients.Group(CalendarGroups.Team(companyId)).SendAsync(method, copyFor(companyId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Mirroring {Method} from {GroupName} to the Team group failed", method, groupName);
        }
    }

    /// <summary>
    /// The calendar key the Team page's grid carries for a desk (<c>team:{desk}</c>, <c>CalendarModeConfigBuilder</c>): the client's
    /// annotation level filter compares an event's calendar key with the page's, so the annotation copies are addressed to it (their
    /// scope - the level - stays the Overview's, which is what that grid reads).
    /// </summary>
    private static string TeamCalendarKey(int companyId) => string.Create(CultureInfo.InvariantCulture, $"team:{companyId}");

    /// <summary>The desk of a canonical <c>overview-{companyId}</c> group name (digits only, no leading zero).</summary>
    private static bool TryGetOverviewDesk(string groupName, out int companyId)
    {
        companyId = 0;
        if (!CalendarHub.TryParseCanonicalGroup(groupName, out var group) || group.Kind != "overview")
            return false;
        return int.TryParse(group.Id, NumberStyles.None, CultureInfo.InvariantCulture, out companyId) && companyId > 0;
    }
}

/// <summary>
/// Helper class for building calendar group names.
/// </summary>
public static class CalendarGroups
{
    public static string Shifts(int moleculeId, int? jobTypeId) => $"shifts-{moleculeId}-{jobTypeId ?? 0}";
    public static string Chores(int moleculeId) => $"chores-{moleculeId}";
    public static string OnCall(int areaId) => $"oncall-{areaId}";
    public static string Overview(int companyId) => $"overview-{companyId}";

    /// <summary>
    /// FX-2 round 3: the group of the Team page (<c>/Calendar/Team</c>) for one desk - what the desk's <see cref="Overview"/> group
    /// receives is copied to it (<see cref="CalendarNotificationService"/>). Joinable with the switch on only (<c>ValidateViewAccessAsync</c>).
    /// </summary>
    public static string Team(int companyId) => $"team-{companyId}";

    /// <summary>FND-05: the existing group of an annotation calendar — a tab level shares its calendar's group.</summary>
    public static string For(CalendarRef calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return calendar.Kind switch
        {
            AnnotationCalendarKind.Shifts => Shifts(calendar.MoleculeId!.Value, calendar.JobTypeId),
            AnnotationCalendarKind.Chores => Chores(calendar.MoleculeId!.Value),
            AnnotationCalendarKind.OnDuty => OnCall(calendar.AreaId!.Value),
            AnnotationCalendarKind.Overview => Overview(calendar.DeskCompanyId!.Value),
            _ => throw new ArgumentOutOfRangeException(nameof(calendar), calendar.Kind, "Unknown calendar kind.")
        };
    }

    /// <summary>
    /// Get all shift group names for molecules in an area (for area-scoped shift notifications).
    /// Caller must resolve moleculeIds from the area.
    /// </summary>
    public static IEnumerable<string> ShiftsForArea(IEnumerable<int> moleculeIds, int? jobTypeId)
        => moleculeIds.Select(mid => Shifts(mid, jobTypeId));
}
