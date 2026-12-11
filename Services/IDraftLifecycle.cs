using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// The shared, surface-agnostic Draft Mode orchestrator (Spec F §4). Owns entering (idempotent, one Active
/// session per scope), discarding, and the hardened commit engine (§5) — per-cell drift detection + per-cell
/// re-authorization inside one transaction, per-cell skip (never an all-or-nothing abort), and per-surface
/// SignalR after commit. Everything surface-specific is delegated to the matching <see cref="IDraftReconciler"/>.
/// </summary>
public interface IDraftLifecycle
{
    /// <summary>Return the caller's Active session for this scope, or null.</summary>
    Task<DraftSession?> GetActiveAsync(int ownerUserId, DraftScope scope);

    /// <summary>Enter a draft for this scope — idempotent (returns the existing Active session if one exists).</summary>
    Task<DraftSession> EnterAsync(int ownerUserId, DraftScope scope);

    /// <summary>Throw the sandbox away (cells cascade). Owner-checked by the caller.</summary>
    Task DiscardAsync(int draftSessionId, int ownerUserId);

    /// <summary>Reconcile the session's touched cells into live with per-cell drift/skip + re-auth, then notify.
    /// FND-07: with the annotation switch on, the session's staged annotations are applied in the same transaction
    /// using <paramref name="annotationResolutions"/> for their clashes — an unresolved clash throws
    /// <see cref="ShiftManager.Services.Annotations.AnnotationClashException"/> and a resolution naming a change outside
    /// the session throws <see cref="ShiftManager.Services.Annotations.AnnotationResolutionException"/>, both with
    /// NOTHING applied (scheduling cells included). With the switch off they are dropped and counted
    /// (<see cref="DraftCommitResult.Annotations"/>), never blocking the commit.</summary>
    Task<DraftCommitResult> CommitAsync(int draftSessionId, int actingUserId,
        IReadOnlyList<ShiftManager.Services.Annotations.AnnotationResolution>? annotationResolutions = null);
}
