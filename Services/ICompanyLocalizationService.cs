using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// Service for managing company-scoped localization overrides.
/// Provides caching and validation for custom translations.
/// </summary>
public interface ICompanyLocalizationService
{
    /// <summary>
    /// Get all active overrides for a company and culture (values are PLAIN text: encode them at the sink).
    /// Results are cached for performance.
    /// </summary>
    Task<Dictionary<string, string>> GetOverridesAsync(int companyId, string culture);

    /// <summary>
    /// Get a specific override value for a company, culture, and resource key.
    /// Returns null if no override exists.
    /// </summary>
    Task<string?> GetOverrideValueAsync(int companyId, string culture, string resourceKey);

    /// <summary>
    /// Get a specific override entity (for editing/viewing details)
    /// </summary>
    Task<CompanyLocalizationOverride?> GetOverrideAsync(int companyId, string culture, string resourceKey);

    /// <summary>
    /// Search overrides by culture and/or search term (searches key and value)
    /// </summary>
    Task<List<CompanyLocalizationOverride>> SearchOverridesAsync(int companyId, string? culture = null, string? searchTerm = null);

    /// <summary>
    /// Create or update a single override.
    /// Pass the PLAIN text. It is stored HTML-encoded once (the storage format) and every read method of this service returns it
    /// decoded (plain text again), so each display sink encodes it exactly once (Q-OWNER-2).
    /// Validates placeholder preservation for parameterized strings.
    /// </summary>
    Task UpsertOverrideAsync(int companyId, string culture, string resourceKey, string overrideValue, int userId);

    /// <summary>
    /// Bulk upsert overrides (used for "Save and Exit" in edit mode).
    /// Validates all overrides before committing.
    /// </summary>
    Task UpsertOverridesBulkAsync(int companyId, string culture, Dictionary<string, string> overrides, int userId);

    /// <summary>
    /// Delete an override (soft delete by setting IsActive = false)
    /// </summary>
    Task DeleteOverrideAsync(int companyId, string culture, string resourceKey, int userId);

    /// <summary>
    /// Invalidate cache for a specific company and culture
    /// </summary>
    void InvalidateCache(int companyId, string culture);

    /// <summary>
    /// Invalidate all cached overrides for a company
    /// </summary>
    void InvalidateCacheForCompany(int companyId);

    /// <summary>
    /// Resolve the localized display name for a shift type using the full fallback chain:
    /// 1. Company override for NameKey (Blueprints-created custom names)
    /// 2. Company override for raw Key
    /// 3. .resx for NameKey
    /// 4. .resx for "ShiftType_{Key}" pattern
    /// 5. .resx for raw Key (e.g., "MORNING" → "בוקר")
    /// 6. NameHe/NameEn (direct bilingual name on ShiftType for molecule/area-scoped shifts)
    /// 7. Computed Name from ShiftType model
    /// </summary>
    Task<string> ResolveShiftTypeNameAsync(ShiftType shiftType, int companyId, string culture);
}
