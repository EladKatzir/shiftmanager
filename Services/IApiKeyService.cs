using ShiftManager.Models.Api;

namespace ShiftManager.Services;

/// <summary>
/// Service for managing API keys and approval workflow
/// </summary>
public interface IApiKeyService
{
    /// <summary>
    /// User requests a new API key
    /// </summary>
    Task<(ApiKeyRequest? request, string? error)> RequestApiKeyAsync(
        int companyId,
        int userId,
        string name,
        string description,
        string requestedScopes);

    /// <summary>
    /// List all pending API key requests for a company (admin view)
    /// </summary>
    Task<List<ApiKeyRequest>> ListPendingRequestsAsync(int companyId);

    /// <summary>
    /// List all API key requests (all statuses) for a company (admin view)
    /// </summary>
    Task<List<ApiKeyRequest>> ListAllRequestsAsync(int companyId, int page = 1, int pageSize = 50);

    /// <summary>
    /// List API key requests for a specific user
    /// </summary>
    Task<List<ApiKeyRequest>> ListUserRequestsAsync(int companyId, int userId);

    /// <summary>
    /// Approve an API key request. Creates the key for the REQUESTER (<see cref="ApiKey.CreatedBy"/> = owner,
    /// <see cref="ApiKey.ApprovedByUserId"/> = reviewer), unrevealed: its stored hash belongs to a random secret
    /// that is never shown — no key is returned to the approver or anyone else. Only the owner can then reveal it,
    /// once (<see cref="RevealApiKeyAsync"/>).
    /// </summary>
    Task<(ApiKeyRequest? request, string? error)> ApproveRequestAsync(
        int requestId,
        int reviewerId,
        string? reviewNotes = null,
        string? approvedScopes = null,
        int? rateLimitPerMinute = null,
        DateTime? expiresAt = null);

    /// <summary>
    /// Reject an API key request
    /// </summary>
    Task<(ApiKeyRequest? request, string? error)> RejectRequestAsync(
        int requestId,
        int reviewerId,
        string reviewNotes);

    /// <summary>
    /// Revoke an active API key
    /// </summary>
    /// <param name="callerIsAdmin">
    /// Set by callers that have ALREADY verified administrative rights (the admin revoke handler).
    /// Defaults to false so the check fails closed: a self-service caller must own the key, i.e. be its
    /// <see cref="ApiKey.CreatedBy"/> (the requester since P0-08; keys created without a request row are owned by
    /// their creator, RD-08).
    /// </param>
    Task<(ApiKey? key, string? error)> RevokeApiKeyAsync(int keyId, int revokedBy, string? reason = null, bool callerIsAdmin = false);

    /// <summary>
    /// List the active API keys the user owns (<see cref="ApiKey.CreatedBy"/> == <paramref name="userId"/>)
    /// </summary>
    Task<List<ApiKey>> ListUserKeysAsync(int companyId, int userId);

    /// <summary>
    /// List all API keys for a company (admin view)
    /// </summary>
    Task<List<ApiKey>> ListAllKeysAsync(int companyId, bool includeInactive = false);

    /// <summary>
    /// Get an API key request by ID
    /// </summary>
    Task<ApiKeyRequest?> GetRequestByIdAsync(int requestId);

    /// <summary>
    /// Get an API key by ID
    /// </summary>
    Task<ApiKey?> GetKeyByIdAsync(int keyId);

    /// <summary>
    /// Regenerate an existing API key, keeping its id: the old key stops working at once. Like approval, the new
    /// hash belongs to a secret that is never shown and the key becomes unrevealed — no key is returned, to the
    /// owner or to an admin; the owner reveals the new key once with <see cref="RevealApiKeyAsync"/>. The new hash
    /// and <c>RevealedAt = null</c> are written by one conditional update, so a reveal racing this call can never
    /// leave the key marked revealed over a hash nobody saw.
    /// </summary>
    /// <param name="keyId">The key to regenerate (its id is kept).</param>
    /// <param name="regeneratedBy">The calling user; must own the key unless <paramref name="callerIsAdmin"/>.</param>
    /// <param name="callerIsAdmin">See <see cref="RevokeApiKeyAsync"/>. Defaults to false (fail closed). An admin
    /// may regenerate any key of the company as a security action, but never sees a key.</param>
    Task<(bool ok, string? error)> RegenerateApiKeyAsync(int keyId, int regeneratedBy, bool callerIsAdmin = false);

    /// <summary>
    /// The OWNER's one-time view of a key: generates a new secret, stores only its hash and sets
    /// <see cref="ApiKey.RevealedAt"/>, in one conditional update that succeeds only for an active, unexpired,
    /// unrevealed key the caller owns (<c>WHERE Id AND CreatedBy = caller AND RevealedAt IS NULL AND IsActive AND NOT
    /// expired</c>, exactly one row). A second or parallel reveal therefore gets "already revealed"; nobody else — the approver included —
    /// can ever reveal it. The returned key is never stored and cannot be shown again.
    /// </summary>
    /// <returns>The key on success; otherwise null and a SharedResources key naming the refusal
    /// (<see cref="ApiKeyRevealErrors"/>).</returns>
    Task<(string? apiKey, string? error)> RevealApiKeyAsync(int keyId, int requesterUserId);
}

/// <summary>
/// Refusals of <see cref="IApiKeyService.RevealApiKeyAsync"/>. Each value is a SharedResources key, localized by the
/// page that shows it.
/// </summary>
public static class ApiKeyRevealErrors
{
    public const string NotFound = "ApiKey_Error_NotFound";
    public const string NotOwner = "ApiKey_Error_NotOwner";
    public const string Inactive = "ApiKey_Error_RevealInactive";
    public const string Expired = "ApiKey_Error_RevealExpired";
    public const string AlreadyRevealed = "ApiKey_Error_AlreadyRevealed";
}
