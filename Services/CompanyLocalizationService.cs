using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShiftManager.Services;

/// <summary>
/// Service for managing company-scoped localization overrides with caching and validation.
/// </summary>
public class CompanyLocalizationService : ICompanyLocalizationService
{
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly ILogger<CompanyLocalizationService> _logger;
    private readonly IAuditLogService _auditLogService;
    private readonly IStringLocalizer<SharedResources> _baseLocalizer;

    public CompanyLocalizationService(
        AppDbContext db,
        IMemoryCache cache,
        ILogger<CompanyLocalizationService> logger,
        IAuditLogService auditLogService,
        IStringLocalizer<SharedResources> baseLocalizer)
    {
        _db = db;
        _cache = cache;
        _logger = logger;
        _auditLogService = auditLogService;
        _baseLocalizer = baseLocalizer;
    }

    /// <summary>
    /// Get cache key for a company and culture
    /// </summary>
    private string GetCacheKey(int companyId, string culture) => $"localization:{companyId}:{culture}";

    // Q-OWNER-2: the STORAGE format of OverrideValue is the text HTML-encoded exactly once - every row ever written went through
    // ToStored (it was the write path long before this note), so no migration is needed and no row is in another format. Every
    // READ goes through FromStored, which decodes exactly once: callers always get the PLAIN text, and each sink applies its own
    // encoding once (Razor @, the <loc> tag helper's SetContent, attribute values, the JSON serializer, HtmlEncode in the e-mail
    // bodies; PDF / Excel / CSV / e-mail subjects are plain text). Returning the stored text made every sink encode a second time
    // ("Fish &amp;amp; Chips"). Because the stored text is always encoded once, the decode is exact: a user who types a literal
    // "&amp;" gets "&amp;" back. The encoding is NOT the XSS defence (the sinks are); it is only the storage format.
    private static string ToStored(string plain) => WebUtility.HtmlEncode(plain);

    private static string FromStored(string stored) => WebUtility.HtmlDecode(stored);

    /// <summary>A detached copy of <paramref name="row"/> carrying the plain text (never the tracked entity: a later
    /// SaveChanges in the same request would write the decoded text back over the stored format).</summary>
    private static CompanyLocalizationOverride Plain(CompanyLocalizationOverride row) => new()
    {
        Id = row.Id,
        CompanyId = row.CompanyId,
        Culture = row.Culture,
        ResourceKey = row.ResourceKey,
        OverrideValue = FromStored(row.OverrideValue),
        IsActive = row.IsActive,
        CreatedAt = row.CreatedAt,
        CreatedBy = row.CreatedBy,
        UpdatedAt = row.UpdatedAt,
        UpdatedBy = row.UpdatedBy
    };

    public async Task<Dictionary<string, string>> GetOverridesAsync(int companyId, string culture)
    {
        var cacheKey = GetCacheKey(companyId, culture);

        // Try cache first
        if (_cache.TryGetValue(cacheKey, out Dictionary<string, string>? cached))
        {
            _logger.LogDebug("Cache HIT for {CacheKey}", cacheKey);
            return cached!;
        }

        // Load from DB. PT-12b review I-3: the desk is named EXPLICITLY. The table carries the tenant filter, and this result is
        // cached for an hour under the key of the REQUESTED desk: read through the filter, a caller asking for desk X while the
        // tenant was another desk cached an empty set for X, so X's own users lost every override (the <loc> tag helper reads the
        // same cache). Bounded to that one desk, active rows only; only display strings of the named desk are returned.
        // SECURITY-AUDITED: IgnoreQueryFilters SAFE - bounded by o.CompanyId == companyId (the desk the caller names).
        var rows = await _db.CompanyLocalizationOverrides
            .IgnoreQueryFilters()
            .Where(o => o.CompanyId == companyId && o.Culture == culture && o.IsActive)
            .Select(o => new { o.ResourceKey, o.OverrideValue })
            .ToListAsync();
        var overrides = rows.ToDictionary(o => o.ResourceKey, o => FromStored(o.OverrideValue)); // Q-OWNER-2: plain text

        // Cache for 1 hour (long-lived, invalidated on updates)
        _cache.Set(cacheKey, overrides, TimeSpan.FromHours(1));

        _logger.LogInformation("Loaded {Count} overrides for CompanyId={CompanyId}, Culture={Culture}",
            overrides.Count, companyId, culture);

        return overrides;
    }

    public async Task<string?> GetOverrideValueAsync(int companyId, string culture, string resourceKey)
    {
        var overrides = await GetOverridesAsync(companyId, culture);
        return overrides.TryGetValue(resourceKey, out var value) ? value : null;
    }

    public async Task<CompanyLocalizationOverride?> GetOverrideAsync(int companyId, string culture, string resourceKey)
    {
        var row = await _db.CompanyLocalizationOverrides
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.CompanyId == companyId && o.Culture == culture && o.ResourceKey == resourceKey && o.IsActive);
        return row is null ? null : Plain(row); // Q-OWNER-2: plain text, detached
    }

    public async Task<List<CompanyLocalizationOverride>> SearchOverridesAsync(int companyId, string? culture = null, string? searchTerm = null)
    {
        var query = _db.CompanyLocalizationOverrides
            .Where(o => o.CompanyId == companyId && o.IsActive);

        if (!string.IsNullOrWhiteSpace(culture))
        {
            query = query.Where(o => o.Culture == culture);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            // EF Core cannot translate Contains(s, StringComparison.X). Pre-lower client-side.
            var searchLower = searchTerm.ToLowerInvariant();
            // Q-OWNER-2: the column holds the stored (encoded) text; match the term as typed and in its stored form.
            var storedLower = ToStored(searchLower);
            query = query.Where(o => o.ResourceKey.ToLower().Contains(searchLower)
                || o.OverrideValue.ToLower().Contains(searchLower)
                || o.OverrideValue.ToLower().Contains(storedLower));
        }

        var rows = await query
            .AsNoTracking()
            .OrderBy(o => o.Culture)
            .ThenBy(o => o.ResourceKey)
            .ToListAsync();
        return rows.Select(Plain).ToList(); // Q-OWNER-2: plain text, detached
    }

    public async Task UpsertOverrideAsync(int companyId, string culture, string resourceKey, string overrideValue, int userId)
    {
        // Validate inputs
        ValidateCulture(culture);
        ValidateResourceKey(resourceKey);
        ValidateOverrideValue(overrideValue, resourceKey);

        var existing = await _db.CompanyLocalizationOverrides
            .FirstOrDefaultAsync(o => o.CompanyId == companyId && o.Culture == culture && o.ResourceKey == resourceKey);

        if (existing != null)
        {
            // Update existing
            var oldValue = FromStored(existing.OverrideValue);
            existing.OverrideValue = ToStored(overrideValue); // storage format (Q-OWNER-2), not the XSS defence
            existing.UpdatedAt = DateTime.UtcNow;
            existing.UpdatedBy = userId;
            existing.IsActive = true;

            await _db.SaveChangesAsync();

            // Audit log
            await _auditLogService.LogUserActionAsync(
                userId, "LocalizationOverrideUpdated", "CompanyLocalizationOverride", existing.Id,
                $"Updated override for key '{resourceKey}'",
                JsonSerializer.Serialize(new { culture, resourceKey, oldValue, newValue = overrideValue }));

            _logger.LogInformation("Updated override: CompanyId={CompanyId}, Culture={Culture}, Key={Key}",
                companyId, culture, resourceKey);
        }
        else
        {
            // Create new
            var newOverride = new CompanyLocalizationOverride
            {
                CompanyId = companyId,
                Culture = culture,
                ResourceKey = resourceKey,
                OverrideValue = ToStored(overrideValue),
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = userId,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = userId
            };

            _db.CompanyLocalizationOverrides.Add(newOverride);
            await _db.SaveChangesAsync();

            // Audit log
            await _auditLogService.LogUserActionAsync(
                userId, "LocalizationOverrideCreated", "CompanyLocalizationOverride", newOverride.Id,
                $"Created override for key '{resourceKey}'",
                JsonSerializer.Serialize(new { culture, resourceKey, value = overrideValue }));

            _logger.LogInformation("Created override: CompanyId={CompanyId}, Culture={Culture}, Key={Key}",
                companyId, culture, resourceKey);
        }

        // CRITICAL: Invalidate cache
        InvalidateCache(companyId, culture);
    }

    public async Task UpsertOverridesBulkAsync(int companyId, string culture, Dictionary<string, string> overrides, int userId)
    {
        _logger.LogInformation("Bulk upserting {Count} overrides for CompanyId={CompanyId}, Culture={Culture}",
            overrides.Count, companyId, culture);

        // Validate all overrides first (fail fast if any are invalid)
        ValidateCulture(culture);
        foreach (var kvp in overrides)
        {
            ValidateResourceKey(kvp.Key);
            ValidateOverrideValue(kvp.Value, kvp.Key);
        }

        // Load all existing overrides for this company/culture
        var existingOverrides = await _db.CompanyLocalizationOverrides
            .Where(o => o.CompanyId == companyId && o.Culture == culture)
            .ToDictionaryAsync(o => o.ResourceKey, o => o);

        int updatedCount = 0;
        int createdCount = 0;

        foreach (var kvp in overrides)
        {
            var resourceKey = kvp.Key;
            var overrideValue = ToStored(kvp.Value);

            if (existingOverrides.TryGetValue(resourceKey, out var existing))
            {
                // Update existing
                existing.OverrideValue = overrideValue;
                existing.UpdatedAt = DateTime.UtcNow;
                existing.UpdatedBy = userId;
                existing.IsActive = true;
                updatedCount++;
            }
            else
            {
                // Create new
                var newOverride = new CompanyLocalizationOverride
                {
                    CompanyId = companyId,
                    Culture = culture,
                    ResourceKey = resourceKey,
                    OverrideValue = overrideValue,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = userId,
                    UpdatedAt = DateTime.UtcNow,
                    UpdatedBy = userId
                };
                _db.CompanyLocalizationOverrides.Add(newOverride);
                createdCount++;
            }
        }

        await _db.SaveChangesAsync();

        // Audit log
        await _auditLogService.LogUserActionAsync(
            userId, "LocalizationOverridesBulkUpsert", "CompanyLocalizationOverride", null,
            $"Bulk upserted {overrides.Count} overrides ({createdCount} created, {updatedCount} updated)",
            JsonSerializer.Serialize(new { companyId, culture, count = overrides.Count, created = createdCount, updated = updatedCount }));

        _logger.LogInformation("Bulk upsert complete: {Created} created, {Updated} updated",
            createdCount, updatedCount);

        // Invalidate cache
        InvalidateCache(companyId, culture);
    }

    public async Task DeleteOverrideAsync(int companyId, string culture, string resourceKey, int userId)
    {
        var existing = await _db.CompanyLocalizationOverrides
            .FirstOrDefaultAsync(o => o.CompanyId == companyId && o.Culture == culture && o.ResourceKey == resourceKey && o.IsActive);

        if (existing == null)
        {
            _logger.LogWarning("Attempted to delete non-existent override: CompanyId={CompanyId}, Culture={Culture}, Key={Key}",
                companyId, culture, resourceKey);
            return;
        }

        // Soft delete
        existing.IsActive = false;
        existing.UpdatedAt = DateTime.UtcNow;
        existing.UpdatedBy = userId;

        await _db.SaveChangesAsync();

        // Audit log
        await _auditLogService.LogUserActionAsync(
            userId, "LocalizationOverrideDeleted", "CompanyLocalizationOverride", existing.Id,
            $"Deleted override for key '{resourceKey}'",
            JsonSerializer.Serialize(new { culture, resourceKey, value = FromStored(existing.OverrideValue) }));

        _logger.LogInformation("Deleted override: CompanyId={CompanyId}, Culture={Culture}, Key={Key}",
            companyId, culture, resourceKey);

        // Invalidate cache
        InvalidateCache(companyId, culture);
    }

    public void InvalidateCache(int companyId, string culture)
    {
        var cacheKey = GetCacheKey(companyId, culture);
        _cache.Remove(cacheKey);
        _logger.LogInformation("Cache invalidated for {CacheKey}", cacheKey);
    }

    public void InvalidateCacheForCompany(int companyId)
    {
        // Invalidate both cultures
        InvalidateCache(companyId, "en-US");
        InvalidateCache(companyId, "he-IL");
    }

    public async Task<string> ResolveShiftTypeNameAsync(ShiftType shiftType, int companyId, string culture)
    {
        // 1. Company override for NameKey (Blueprints-created custom names)
        if (!string.IsNullOrWhiteSpace(shiftType.NameKey) && companyId > 0)
        {
            var val = await GetOverrideValueAsync(companyId, culture, shiftType.NameKey);
            if (!string.IsNullOrEmpty(val)) return val;
        }

        // 2. Company override for raw Key
        if (companyId > 0)
        {
            var val = await GetOverrideValueAsync(companyId, culture, shiftType.Key);
            if (!string.IsNullOrEmpty(val)) return val;
        }

        // 3. .resx for NameKey
        if (!string.IsNullOrWhiteSpace(shiftType.NameKey))
        {
            var loc = _baseLocalizer[shiftType.NameKey];
            if (!loc.ResourceNotFound) return loc.Value;
        }

        // 4. .resx for "ShiftType_{Key}" pattern
        {
            var stKey = $"ShiftType_{shiftType.Key}";
            var loc = _baseLocalizer[stKey];
            if (!loc.ResourceNotFound) return loc.Value;
        }

        // 5. .resx for raw Key (e.g., "MORNING" → "בוקר")
        {
            var loc = _baseLocalizer[shiftType.Key];
            if (!loc.ResourceNotFound) return loc.Value;
        }

        // 6. Direct bilingual name on ShiftType (molecule/area-scoped shifts)
        if (culture == "he-IL" && !string.IsNullOrWhiteSpace(shiftType.NameHe))
            return shiftType.NameHe;
        if (!string.IsNullOrWhiteSpace(shiftType.NameEn))
            return shiftType.NameEn;

        // 7. Computed Name from ShiftType model
        return shiftType.Name;
    }

    // Validation methods

    private void ValidateCulture(string culture)
    {
        if (culture != "en-US" && culture != "he-IL")
        {
            throw new ArgumentException($"Invalid culture '{culture}'. Must be 'en-US' or 'he-IL'.");
        }
    }

    private void ValidateResourceKey(string resourceKey)
    {
        if (string.IsNullOrWhiteSpace(resourceKey))
        {
            throw new ArgumentException("ResourceKey cannot be empty.");
        }

        if (resourceKey.Length > 200)
        {
            throw new ArgumentException("ResourceKey must be 200 characters or less.");
        }

        if (!Regex.IsMatch(resourceKey, @"^[A-Za-z0-9_]+$"))
        {
            throw new ArgumentException("ResourceKey must contain only alphanumeric characters and underscores.");
        }
    }

    private void ValidateOverrideValue(string value, string resourceKey)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("OverrideValue cannot be empty.");
        }

        if (value.Length > 2000)
        {
            throw new ArgumentException("OverrideValue must be 2000 characters or less.");
        }

        // Check for control characters (security)
        if (value.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
        {
            throw new ArgumentException("OverrideValue contains invalid control characters.");
        }

        // Validate parameterized strings preserve placeholders
        try
        {
            var baseValue = _baseLocalizer[resourceKey].Value;
            if (!string.IsNullOrEmpty(baseValue) && baseValue != resourceKey) // resourceKey means not found
            {
                var basePlaceholders = ExtractPlaceholders(baseValue);
                var overridePlaceholders = ExtractPlaceholders(value);

                if (!basePlaceholders.SetEquals(overridePlaceholders))
                {
                    throw new ArgumentException(
                        $"Override must preserve placeholders. Expected: {{{string.Join(", ", basePlaceholders.Order())}}}, " +
                        $"Got: {{{string.Join(", ", overridePlaceholders.Order())}}}");
                }
            }
        }
        catch (Exception ex) when (ex is not ArgumentException)
        {
            // Log but don't fail if we can't validate placeholders
            _logger.LogWarning(ex, "Failed to validate placeholders for key {Key}", resourceKey);
        }
    }

    private HashSet<string> ExtractPlaceholders(string text)
    {
        var matches = Regex.Matches(text, @"\{(\d+)\}");
        return matches.Select(m => m.Value).ToHashSet();
    }
}
