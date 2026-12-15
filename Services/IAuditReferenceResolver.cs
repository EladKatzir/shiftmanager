using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PT-24 (O9a, display time): rows written before the audit text named its subjects say "Assigned user 662 to shift instance
/// 126". This turns those bare references into "name (id)" when a page of rows is DISPLAYED; the stored rows are never rewritten.
/// </summary>
public interface IAuditReferenceResolver
{
    /// <summary>
    /// The description of every row of <paramref name="page"/>, in the same order, with each bare reference (<c>user N</c>,
    /// <c>trainee N</c>, <c>shift type N</c>, <c>shift instance N</c>; case-insensitive, whole token, not already followed by
    /// <c>" ("</c>) replaced by <c>"{name} (N)"</c>, or <c>"#N (deleted)"</c> when nothing by that id exists. A reference kind is
    /// looked up with ONE batched query however many rows mention it. The result is plain text: the caller encodes it for its
    /// medium (Razor HTML-encodes; a CSV writer quotes). It never throws: when the lookup fails the stored text is returned.
    /// <para><paramref name="crossDesk"/> says WHOSE names the viewer may be shown. A description can carry text a user typed
    /// ("Created chore 'user 400'"), so the ids in it are not ids the viewer is entitled to see. <c>false</c> (the desk audit page and
    /// its CSV): names are read THROUGH the tenant filter, so only the viewed desk's people and shifts are named, and a reference
    /// the filter hides stays exactly as stored (never "(deleted)": the page must not reveal whether the id exists elsewhere).
    /// <c>true</c> (the Owner's cross-desk search, whose viewer sees every desk): any desk's names.</para>
    /// </summary>
    Task<IReadOnlyList<string>> RenderAsync(IReadOnlyList<AuditLog> page, bool crossDesk);
}
