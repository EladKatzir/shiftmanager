using System.Globalization;
using Microsoft.Extensions.Localization;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Extensions;

/// <summary>
/// Display helpers for <see cref="ShiftType"/>.
/// </summary>
public static class ShiftTypeExtensions
{
    /// <summary>
    /// Returns the correct display name for a ShiftType, in the current UI language. Since the PT-12b follow-up this is the SAME
    /// chain as <see cref="ICompanyLocalizationService.ResolveShiftTypeNameAsync"/> (used by the calendars, Home, the timeline...),
    /// so the owner's Programs pages and the calendars name a type identically (they used to differ: this method skipped the
    /// <c>ShiftType_{Key}</c> and raw-key resx lookups, so HOME_AM/HOME_PM showed "After" instead of "After (AM)" / "After (PM)").
    ///
    /// Lookup order (with a resolver and a desk id):
    ///   1. Company override for <c>NameKey</c>, then for the raw <c>Key</c>
    ///   2. Base <c>.resx</c>: <c>NameKey</c>, then <c>ShiftType_{Key}</c>, then the raw <c>Key</c>
    ///   3. DB <c>NameHe</c> / <c>NameEn</c> selected by the UI culture (so runtime-generated custom keys never leak as raw text)
    ///   4. Computed <see cref="ShiftType.Name"/> (predefined English names from <c>Key</c>)
    /// Without a resolver or a desk id (<paramref name="overrideService"/> null or <paramref name="companyId"/> 0) the same chain
    /// runs from step 2 (<see cref="ShiftTypeNames.FromResources"/>): no company override can be read.
    /// </summary>
    public static async Task<string> GetDisplayNameAsync(
        this ShiftType st,
        IStringLocalizer<SharedResources> localizer,
        ICompanyLocalizationService? overrideService = null,
        int companyId = 0)
    {
        if (st == null) return string.Empty;

        var culture = CultureInfo.CurrentUICulture;
        var isHebrew = culture.TwoLetterISOLanguageName
            .Equals("he", StringComparison.OrdinalIgnoreCase);
        // The override table and the resolver's Hebrew test are keyed on the full culture name.
        var cultureName = isHebrew ? "he-IL" : culture.Name;

        // With a resolver and a desk: the resolver's own chain (company override for NameKey and for the raw Key, then the resx
        // chain, then NameHe / NameEn, then the computed name) - exactly what the calendars use.
        if (overrideService != null && companyId > 0)
            return await overrideService.ResolveShiftTypeNameAsync(st, companyId, cultureName);

        // No resolver / no desk (nothing to read overrides from): the resolver's resource-only part.
        return ShiftTypeNames.FromResources(localizer, st, cultureName);
    }
}
