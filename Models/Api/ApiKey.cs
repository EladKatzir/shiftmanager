using ShiftManager.Models;

namespace ShiftManager.Models.Api;

/// <summary>
/// Represents an API key for external integrations.
/// Sidecar table - does not modify existing authentication.
/// </summary>
public class ApiKey : IBelongsToCompany
{
    public int Id { get; set; }

    /// <summary>
    /// HMAC-SHA256 hash of the key (<see cref="Middleware.ApiAuthenticationMiddleware.HashApiKey"/>). The key
    /// itself is never stored. Until the owner reveals the key (<see cref="RevealedAt"/> is null), this is the hash
    /// of a random secret that was never shown to anyone: it satisfies NOT NULL + UNIQUE, and nobody can
    /// authenticate with it.
    /// </summary>
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>
    /// Former plaintext copy of the key. Never written or read since P0-08 (DEF-APIKEY): migration
    /// ApiKeyOwnerHashOnly nulled every stored value and ApiKeyVacuum erased the freed pages. The column stays
    /// mapped only until a later cleanup migration drops it.
    /// </summary>
    [Obsolete("API keys exist only as a hash (P0-08). Never write or read this column; it is dropped by a later cleanup migration.")]
    public string? PlainTextKey { get; set; }

    /// <summary>
    /// Company this API key belongs to (multi-tenant isolation)
    /// </summary>
    public int CompanyId { get; set; }

    /// <summary>
    /// Human-readable name for this API key
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated list of scopes (e.g., "user:read,shift:read,timeoff:write")
    /// </summary>
    public string Scopes { get; set; } = string.Empty;

    /// <summary>
    /// Whether this API key is currently active
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Rate limit in requests per minute (default: 100)
    /// </summary>
    public int RateLimitPerMinute { get; set; } = 100;

    /// <summary>
    /// The key's OWNER: the user whose request it was approved for (keys created before P0-08 without a request
    /// row keep the user who created them, RD-08). REST calls made with the key run as this user (the
    /// middleware's <c>UserId</c> claim); only this user can list, reveal, revoke and regenerate it on
    /// /My/ApiKeys; company transfer and user deletion remove the user's own keys through this column.
    /// </summary>
    public int CreatedBy { get; set; }

    /// <summary>
    /// The administrator who approved the request. Null when that user was deleted (FK ON DELETE SET NULL — the
    /// owner's key survives) and for keys approved before this column existed whose approver was deleted.
    /// </summary>
    public int? ApprovedByUserId { get; set; }

    /// <summary>
    /// When the owner revealed the key — once. Null means not revealed yet: <see cref="KeyHash"/> belongs to a
    /// secret nobody has seen and the middleware rejects the key. Approval and regeneration set it to null.
    /// </summary>
    public DateTime? RevealedAt { get; set; }

    /// <summary>
    /// When this API key was created
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When this API key expires (null = never expires)
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// Last time this API key was used
    /// </summary>
    public DateTime? LastUsedAt { get; set; }

    // Navigation properties
    public Company? Company { get; set; }
    public AppUser? CreatedByUser { get; set; }
    public AppUser? ApprovedByUser { get; set; }

    /// <summary>
    /// Check if this API key has a specific scope
    /// </summary>
    public bool HasScope(string scope)
    {
        var scopes = Scopes.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return scopes.Contains(scope) || scopes.Contains("*");
    }

    /// <summary>
    /// THE expiry rule. A key is expired once its expiry is earlier than <paramref name="nowUtc"/>; no expiry (null)
    /// never expires, and at the exact instant of expiry the key is still valid. <see cref="IsExpired"/>,
    /// <see cref="IsValid"/>, the API middleware's rejection reason, the reveal refusal's classification
    /// (<see cref="Services.ApiKeyService.RevealApiKeyAsync"/>) and /My/ApiKeys all decide through this one method.
    /// The reveal's conditional UPDATE needs the same comparison as SQL (an <c>ExecuteUpdate</c> predicate cannot call
    /// C#), so it is written out there once; <c>ApiKeyExpiryTests</c> pins that the two agree.
    /// </summary>
    public static bool IsExpiredAt(DateTime? expiresAt, DateTime nowUtc) =>
        expiresAt.HasValue && expiresAt.Value < nowUtc;

    /// <summary>
    /// Whether this key has expired at <paramref name="nowUtc"/> (<see cref="IsExpiredAt"/>). An expired key never
    /// authenticates, so it cannot be revealed either.
    /// </summary>
    public bool IsExpired(DateTime nowUtc) => IsExpiredAt(ExpiresAt, nowUtc);

    /// <summary>
    /// Check if this API key is valid (active, not expired)
    /// </summary>
    public bool IsValid() => IsActive && !IsExpired(DateTime.UtcNow);
}
