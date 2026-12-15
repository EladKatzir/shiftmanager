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
    /// </summary>
    Task<IReadOnlyList<string>> RenderAsync(IReadOnlyList<AuditLog> page);
}
