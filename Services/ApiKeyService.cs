using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Api;

namespace ShiftManager.Services;

/// <summary>
/// Service for managing API keys with approval workflow.
///
/// <para><b>Hash only, revealed once to the owner (P0-08, DEF-APIKEY).</b> A key exists only as its HMAC hash. Approval
/// creates the key for the requester (<see cref="ApiKey.CreatedBy"/> = owner) with the hash of a random secret that is
/// never shown; the owner then reveals it once (<see cref="RevealApiKeyAsync"/>), which stores the hash of a NEW secret
/// and returns that secret a single time. Regeneration goes back to the unrevealed state. No path returns a key to an
/// approver or an admin, and the plaintext is never stored.</para>
/// </summary>
public partial class ApiKeyService : IApiKeyService
{
    private readonly AppDbContext _context;
    private readonly IAuditLogService _auditLogService;
    private readonly ITenantResolver _tenantResolver;
    private readonly ILogger<ApiKeyService> _logger;

    public ApiKeyService(
        AppDbContext context,
        IAuditLogService auditLogService,
        ITenantResolver tenantResolver,
        ILogger<ApiKeyService> logger)
    {
        _context = context;
        _auditLogService = auditLogService;
        _tenantResolver = tenantResolver;
        _logger = logger;
    }

    public async Task<(ApiKeyRequest? request, string? error)> RequestApiKeyAsync(
        int companyId,
        int userId,
        string name,
        string description,
        string requestedScopes)
    {
        // Validate inputs
        if (string.IsNullOrWhiteSpace(name))
            return (null, "API key name is required");

        if (string.IsNullOrWhiteSpace(description))
            return (null, "Description is required");

        if (string.IsNullOrWhiteSpace(requestedScopes))
            return (null, "At least one scope must be requested");

        // Check for duplicate pending requests with same name
        var existingPending = await _context.ApiKeyRequests
            .Where(r => r.CompanyId == companyId &&
                       r.RequestedBy == userId &&
                       r.Name == name &&
                       r.Status == ApiKeyRequestStatus.Pending)
            .AnyAsync();

        if (existingPending)
            return (null, "You already have a pending request with this name");

        // Create the request
        var request = new ApiKeyRequest
        {
            CompanyId = companyId,
            RequestedBy = userId,
            Name = name,
            Description = description,
            RequestedScopes = requestedScopes,
            Status = ApiKeyRequestStatus.Pending,
            RequestedAt = DateTime.UtcNow
        };

        _context.ApiKeyRequests.Add(request);
        await _context.SaveChangesAsync();

        // Audit log
        await _auditLogService.LogAsync(
            "ApiKeyRequest.Created",
            "ApiKeyRequest",
            request.Id,
            $"Requested API key: {name}",
            System.Text.Json.JsonSerializer.Serialize(new { name, requestedScopes }));

        _logger.LogInformation("API key request created: {RequestId} by user {UserId} in company {CompanyId}",
            request.Id, userId, companyId);

        return (request, null);
    }

    public async Task<List<ApiKeyRequest>> ListPendingRequestsAsync(int companyId)
    {
        return await _context.ApiKeyRequests
            .Include(r => r.RequestedByUser)
            .Where(r => r.CompanyId == companyId && r.Status == ApiKeyRequestStatus.Pending)
            .OrderBy(r => r.RequestedAt)
            .ToListAsync();
    }

    public async Task<List<ApiKeyRequest>> ListAllRequestsAsync(int companyId, int page = 1, int pageSize = 50)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 50;
        if (pageSize > 100) pageSize = 100;

        return await _context.ApiKeyRequests
            .Include(r => r.RequestedByUser)
            .Include(r => r.ReviewedByUser)
            .Where(r => r.CompanyId == companyId)
            .OrderByDescending(r => r.RequestedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();
    }

    public async Task<List<ApiKeyRequest>> ListUserRequestsAsync(int companyId, int userId)
    {
        return await _context.ApiKeyRequests
            .Include(r => r.ReviewedByUser)
            .Include(r => r.GeneratedApiKey)
            .Where(r => r.CompanyId == companyId && r.RequestedBy == userId)
            .OrderByDescending(r => r.RequestedAt)
            .ToListAsync();
    }

    public async Task<(ApiKeyRequest? request, string? error)> ApproveRequestAsync(
        int requestId,
        int reviewerId,
        string? reviewNotes = null,
        string? approvedScopes = null,
        int? rateLimitPerMinute = null,
        DateTime? expiresAt = null)
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        var request = await _context.ApiKeyRequests
            .Include(r => r.Company)
            .FirstOrDefaultAsync(r => r.Id == requestId && r.CompanyId == companyId);

        if (request == null)
            return (null, "Request not found");

        if (request.Status != ApiKeyRequestStatus.Pending)
            return (null, $"Request is not pending (current status: {request.Status})");

        // Use requested scopes if no custom scopes provided
        var scopes = approvedScopes ?? request.RequestedScopes;

        // Validate scopes
        if (string.IsNullOrWhiteSpace(scopes))
            return (null, "Approved scopes cannot be empty");

        // The key is created for its OWNER, the requester, and unrevealed: the stored hash belongs to a random
        // secret that is never shown — not to the approver, not to anyone. Only the owner can replace it with a key
        // they see once (RevealApiKeyAsync).
        var apiKey = new ApiKey
        {
            KeyHash = NewNeverShownKeyHash(),
            CompanyId = request.CompanyId,
            Name = request.Name,
            Scopes = scopes,
            IsActive = true,
            RateLimitPerMinute = rateLimitPerMinute ?? 100,
            CreatedBy = request.RequestedBy,
            ApprovedByUserId = reviewerId,
            RevealedAt = null,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = expiresAt
        };

        _context.ApiKeys.Add(apiKey);
        await _context.SaveChangesAsync();

        // Update the request
        request.Status = ApiKeyRequestStatus.Approved;
        request.ReviewedBy = reviewerId;
        request.ReviewedAt = DateTime.UtcNow;
        request.ReviewNotes = reviewNotes;
        request.GeneratedApiKeyId = apiKey.Id;
        request.ApprovedScopes = scopes;
        request.ApprovedRateLimit = apiKey.RateLimitPerMinute;
        request.ApprovedExpiresAt = expiresAt;

        await _context.SaveChangesAsync();

        // Audit log
        await _auditLogService.LogAsync(
            "ApiKeyRequest.Approved",
            "ApiKeyRequest",
            request.Id,
            $"Approved API key request: {request.Name}",
            System.Text.Json.JsonSerializer.Serialize(new { requestId, apiKeyId = apiKey.Id, scopes, requestedBy = request.RequestedBy }));

        _logger.LogInformation("API key request approved: {RequestId} by reviewer {ReviewerId}, generated key {KeyId}",
            requestId, reviewerId, apiKey.Id);

        return (request, null);
    }

    public async Task<(ApiKeyRequest? request, string? error)> RejectRequestAsync(
        int requestId,
        int reviewerId,
        string reviewNotes)
    {
        if (string.IsNullOrWhiteSpace(reviewNotes))
            return (null, "Rejection reason is required");

        var companyId = _tenantResolver.GetCurrentTenantId();
        var request = await _context.ApiKeyRequests
            .FirstOrDefaultAsync(r => r.Id == requestId && r.CompanyId == companyId);

        if (request == null)
            return (null, "Request not found");

        if (request.Status != ApiKeyRequestStatus.Pending)
            return (null, $"Request is not pending (current status: {request.Status})");

        request.Status = ApiKeyRequestStatus.Rejected;
        request.ReviewedBy = reviewerId;
        request.ReviewedAt = DateTime.UtcNow;
        request.ReviewNotes = reviewNotes;

        await _context.SaveChangesAsync();

        // Audit log
        await _auditLogService.LogAsync(
            "ApiKeyRequest.Rejected",
            "ApiKeyRequest",
            request.Id,
            $"Rejected API key request: {request.Name}",
            System.Text.Json.JsonSerializer.Serialize(new { requestId, requestedBy = request.RequestedBy, reason = reviewNotes }));

        _logger.LogInformation("API key request rejected: {RequestId} by reviewer {ReviewerId}",
            requestId, reviewerId);

        return (request, null);
    }

    /// <summary>
    /// The single ownership rule (P0-08): the owner of a key is <see cref="ApiKey.CreatedBy"/> — the requester for
    /// every key approved since P0-08 and, after migration ApiKeyOwnerHashOnly, for every older key with a request
    /// row too. A key created without a request row is owned by its creator (RD-08), so its owner can list, reveal,
    /// revoke and regenerate it like any other key. Revoke, regenerate, reveal and the owner's key list all use it.
    /// </summary>
    private static bool IsKeyOwner(int createdBy, int userId) => createdBy == userId;

    public async Task<(ApiKey? key, string? error)> RevokeApiKeyAsync(int keyId, int revokedBy, string? reason = null, bool callerIsAdmin = false)
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        var apiKey = await _context.ApiKeys
            .FirstOrDefaultAsync(k => k.Id == keyId && k.CompanyId == companyId);

        if (apiKey == null)
            return (null, "API key not found");

        if (!callerIsAdmin && !IsKeyOwner(apiKey.CreatedBy, revokedBy))
            return (null, "You can only manage API keys you requested.");

        if (!apiKey.IsActive)
            return (null, "API key is already inactive");

        apiKey.IsActive = false;
        await _context.SaveChangesAsync();

        // Audit log
        await _auditLogService.LogAsync(
            "ApiKey.Revoked",
            "ApiKey",
            apiKey.Id,
            $"Revoked API key: {apiKey.Name}",
            System.Text.Json.JsonSerializer.Serialize(new { keyId, reason }));

        _logger.LogInformation("API key revoked: {KeyId} by user {RevokedBy}. Reason: {Reason}",
            keyId, revokedBy, reason ?? "No reason provided");

        return (apiKey, null);
    }

    public async Task<List<ApiKey>> ListUserKeysAsync(int companyId, int userId)
    {
        // The keys the user OWNS (IsKeyOwner): CreatedBy is the owner, which also covers keys without a request row.
        return await _context.ApiKeys
            .Where(k => k.CompanyId == companyId && k.CreatedBy == userId && k.IsActive)
            .OrderByDescending(k => k.CreatedAt)
            .ToListAsync();
    }

    public async Task<List<ApiKey>> ListAllKeysAsync(int companyId, bool includeInactive = false)
    {
        var query = _context.ApiKeys
            .Include(k => k.CreatedByUser)
            .Where(k => k.CompanyId == companyId);

        if (!includeInactive)
            query = query.Where(k => k.IsActive);

        return await query
            .OrderByDescending(k => k.CreatedAt)
            .ToListAsync();
    }

    public async Task<ApiKeyRequest?> GetRequestByIdAsync(int requestId)
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        return await _context.ApiKeyRequests
            .Include(r => r.RequestedByUser)
            .Include(r => r.ReviewedByUser)
            .Include(r => r.GeneratedApiKey)
            .FirstOrDefaultAsync(r => r.Id == requestId && r.CompanyId == companyId);
    }

    public async Task<ApiKey?> GetKeyByIdAsync(int keyId)
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        return await _context.ApiKeys
            .Include(k => k.CreatedByUser)
            .Include(k => k.Company)
            .FirstOrDefaultAsync(k => k.Id == keyId && k.CompanyId == companyId);
    }

    public async Task<(bool ok, string? error)> RegenerateApiKeyAsync(int keyId, int regeneratedBy, bool callerIsAdmin = false)
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        var current = await ReadKeyStateAsync(keyId, companyId);

        // The company filter alone is NOT sufficient: a key id is not a secret, and rotating someone else's key
        // breaks their integration. Only the owner — or an admin, as a security action — may regenerate.
        var refusal = RegenerateRefusal(current, regeneratedBy, callerIsAdmin);
        if (refusal != null)
            return (false, refusal);

        // ONE conditional update writes a never-shown hash AND RevealedAt = NULL together. A reveal racing this call
        // is a single conditional update too, so whichever runs last decides the whole state: either the key is
        // revealed with the hash of the key that was shown, or it is unrevealed — never marked revealed over a hash
        // nobody saw. No key is returned: the owner reveals the new key once; an admin never sees a key.
        var newHash = NewNeverShownKeyHash();
        var target = _context.ApiKeys.Where(k => k.Id == keyId && k.CompanyId == companyId && k.IsActive);
        if (!callerIsAdmin)
            target = target.Where(k => k.CreatedBy == regeneratedBy);
        var updated = await target.ExecuteUpdateAsync(setters => setters
            .SetProperty(k => k.KeyHash, newHash)
            .SetProperty(k => k.RevealedAt, (DateTime?)null)
            .SetProperty(k => k.LastUsedAt, (DateTime?)null));  // Reset usage

        if (updated != 1)
        {
            // The key changed between the read and the update (revoked or deleted by a concurrent request).
            var now = await ReadKeyStateAsync(keyId, companyId);
            return (false, RegenerateRefusal(now, regeneratedBy, callerIsAdmin)
                ?? throw new InvalidOperationException(
                    $"Regenerating API key {keyId} updated {updated} rows although the key is active and the caller may manage it."));
        }

        // Audit log
        var oldKeyPreview = current!.KeyHash.Substring(0, Math.Min(8, current.KeyHash.Length));
        await _auditLogService.LogAsync(
            "ApiKey.Regenerated",
            "ApiKey",
            keyId,
            $"Regenerated API key: {current.Name}",
            System.Text.Json.JsonSerializer.Serialize(new { keyId, oldKeyPreview, callerIsAdmin }));

        _logger.LogInformation("API key regenerated: {KeyId} by user {RegeneratedBy}",
            keyId, regeneratedBy);

        return (true, null);
    }

    public async Task<(string? apiKey, string? error)> RevealApiKeyAsync(int keyId, int requesterUserId)
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        var (shownOnce, keyHash) = GenerateApiKey();
        var now = DateTime.UtcNow;

        // ONE conditional update that must affect exactly one row: only the owner, only an active key that has not
        // expired, only while it is unrevealed. A second reveal — or the loser of two parallel reveals — matches nothing
        // and is refused, so a key is shown at most once and only to its owner. Only the hash of the shown key is stored.
        // An expired key is refused like a revoked one: it can never authenticate (ApiKey.IsValid), so revealing it
        // would only use up the reveal. "Expired" is ApiKey.IsExpiredAt (ExpiresAt earlier than now), the one rule the
        // middleware and /My/ApiKeys use too; it is spelled out as SQL here because an ExecuteUpdate predicate cannot
        // call C# (ApiKeyExpiryTests pins that the two agree).
        var updated = await _context.ApiKeys
            .Where(k => k.Id == keyId && k.CompanyId == companyId && k.CreatedBy == requesterUserId
                        && k.RevealedAt == null && k.IsActive && (k.ExpiresAt == null || k.ExpiresAt >= now))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(k => k.KeyHash, keyHash)
                .SetProperty(k => k.RevealedAt, now));

        if (updated != 1)
        {
            var state = await ReadKeyStateAsync(keyId, companyId);
            return (null, state == null ? ApiKeyRevealErrors.NotFound
                : !IsKeyOwner(state.CreatedBy, requesterUserId) ? ApiKeyRevealErrors.NotOwner
                : !state.IsActive ? ApiKeyRevealErrors.Inactive
                : ApiKey.IsExpiredAt(state.ExpiresAt, now) ? ApiKeyRevealErrors.Expired
                : ApiKeyRevealErrors.AlreadyRevealed);
        }

        // Audit log — never any key material.
        await _auditLogService.LogAsync(
            "ApiKey.Revealed",
            "ApiKey",
            keyId,
            "Revealed API key to its owner",
            System.Text.Json.JsonSerializer.Serialize(new { keyId, ownerUserId = requesterUserId }));

        LogKeyRevealed(_logger, keyId, requesterUserId);

        return (shownOnce, null);
    }

    private sealed record KeyState(string Name, int CreatedBy, bool IsActive, string KeyHash, DateTime? ExpiresAt);

    private Task<KeyState?> ReadKeyStateAsync(int keyId, int companyId) =>
        _context.ApiKeys.AsNoTracking()
            .Where(k => k.Id == keyId && k.CompanyId == companyId)
            .Select(k => new KeyState(k.Name, k.CreatedBy, k.IsActive, k.KeyHash, k.ExpiresAt))
            .FirstOrDefaultAsync();

    private static string? RegenerateRefusal(KeyState? key, int callerId, bool callerIsAdmin)
    {
        if (key == null)
            return "API key not found";
        if (!callerIsAdmin && !IsKeyOwner(key.CreatedBy, callerId))
            return "You can only manage API keys you requested.";
        if (!key.IsActive)
            return "Cannot regenerate inactive API key";
        return null;
    }

    /// <summary>
    /// The hash of a fresh random secret that is immediately discarded: what an unrevealed key stores. It satisfies
    /// KeyHash's NOT NULL + UNIQUE constraints and nobody can ever authenticate with it.
    /// </summary>
    private string NewNeverShownKeyHash() => GenerateApiKey().keyHash;

    /// <summary>
    /// Generates a cryptographically secure API key
    /// Returns (plainTextKey, keyHash)
    /// </summary>
    private (string plainTextKey, string keyHash) GenerateApiKey()
    {
        // Generate 48 bytes to ensure we have enough characters after cleanup
        var randomBytes = new byte[48];
        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(randomBytes);
        }

        // Convert to base64 and remove special characters
        var base64 = Convert.ToBase64String(randomBytes)
            .Replace("+", "")
            .Replace("/", "")
            .Replace("=", "");

        // Take first 48 characters (or all if less)
        var keyPart = base64.Length >= 48 ? base64.Substring(0, 48) : base64;
        var plainTextKey = $"sk_{keyPart}";

        // Hash the key for storage
        var keyHash = HashApiKey(plainTextKey);

        return (plainTextKey, keyHash);
    }

    /// <summary>
    /// Hashes an API key using HMAC-SHA256 with server secret (fixes D-04).
    /// </summary>
    private string HashApiKey(string apiKey)
    {
        return Middleware.ApiAuthenticationMiddleware.HashApiKey(apiKey);
    }

    // EventIds 19100-19199: Services/ApiKeyService.cs (docs/reference/LOGGING-CONVENTIONS.md).

    [LoggerMessage(EventId = 19100, Level = LogLevel.Information,
        Message = "API key {KeyId} revealed to its owner {OwnerUserId}")]
    private static partial void LogKeyRevealed(ILogger logger, int keyId, int ownerUserId);
}
