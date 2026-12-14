using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// FX-5 (R143): ONE <c>DraftSessions</c> read per request, shared by everything that renders around the caller's own
/// draft.
///
/// Before this, a render inside the caller's own active draft read the session again for each consumer: the page's own
/// lookup of its draft (by scope), the calendar mode configuration (<see cref="Annotations.ICalendarModeConfigBuilder"/>
/// re-checks that the draft is the caller's own, active, and of this calendar), the grid builder (asks the staging service
/// the same before it overlays staged annotations) and, with the annotation switch off, the Draft-commit hook (asks the same
/// before it looks for leftover staged notes). Switch on that was 3 reads, switch off 2, for the same row.
///
/// Now the page's lookup (<see cref="IDraftModeService.GetActiveDraftAsync"/>, <see cref="IDraftChoreService.GetActiveChoreDraftAsync"/>,
/// <see cref="IDraftDutyService.GetActiveDraftAsync"/>) <see cref="Remember"/>s the session it found, and every consumer asks
/// <see cref="GetAsync"/> by id: the answer comes from memory, and an id nobody has read yet is read once (read-only, untracked)
/// and kept. The cache is scoped like the request's <see cref="AppDbContext"/> and holds no authority of its own: a consumer
/// still checks owner, status and calendar on the session it gets, exactly as it did on the row it read.
///
/// <para><b>What it is for, and what it is not.</b> It serves the READ side of a render and the session gate at the start of
/// an annotation endpoint. The WRITE paths (staging a change, committing, discarding) keep reading the row themselves, inside
/// their own transaction, so a session that changed meanwhile is seen there. A session the request itself changes is the same
/// object the cache holds when the page's tracked lookup put it there; a read-only snapshot is never refreshed within a request.</para>
/// </summary>
public interface IDraftSessionRequestCache
{
    /// <summary>The session <paramref name="draftSessionId"/>, or null if there is none (no tenant filter applies to
    /// <c>DraftSessions</c>: sandboxes are keyed by owner, and every consumer checks the owner). At most one database read
    /// per id per request, unless <see cref="Remember"/> already knows it.</summary>
    Task<DraftSession?> GetAsync(int draftSessionId);

    /// <summary>Records a session the request has already read (the page's lookup of the caller's active draft), so its
    /// consumers need no read. A null session records nothing.</summary>
    void Remember(DraftSession? session);
}

/// <inheritdoc cref="IDraftSessionRequestCache"/>
public sealed class DraftSessionRequestCache : IDraftSessionRequestCache
{
    private readonly AppDbContext _db;
    private readonly Dictionary<int, DraftSession?> _byId = new();

    public DraftSessionRequestCache(AppDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    /// <inheritdoc/>
    public async Task<DraftSession?> GetAsync(int draftSessionId)
    {
        if (draftSessionId <= 0)
            return null;

        if (_byId.TryGetValue(draftSessionId, out var known))
            return known;

        // DraftSessions carry no tenant query filter (sandboxes keyed by OwnerUserId); every consumer checks the owner.
        var session = await _db.DraftSessions.AsNoTracking().FirstOrDefaultAsync(d => d.Id == draftSessionId);
        _byId[draftSessionId] = session;
        return session;
    }

    /// <inheritdoc/>
    public void Remember(DraftSession? session)
    {
        if (session is { Id: > 0 })
            _byId[session.Id] = session;
    }
}
