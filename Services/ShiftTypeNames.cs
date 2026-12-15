using Microsoft.Extensions.Localization;
using ShiftManager.Models;
using ShiftManager.Resources;

namespace ShiftManager.Services;

/// <summary>
/// PT-12b: resolves the display names of a set of shift types once each (the resolver may read the company's overrides from the
/// database), for ONE desk and culture. The desk is the VIEWED desk (<see cref="ITenantResolver.GetCurrentTenantId"/>): the
/// overrides are read through the tenant-filtered context, so asking with an instance's stamp (provenance: the desk of
/// whoever created the row) finds nothing.
/// </summary>
public static class ShiftTypeNames
{
    /// <summary>
    /// The resource-only part of the name chain (no company override, no database): <c>NameKey</c> resx, <c>ShiftType_{Key}</c> resx,
    /// the raw key's resx, then <c>NameHe</c> (Hebrew UI) / <c>NameEn</c>, then the computed <see cref="ShiftType.Name"/> - the same
    /// order as <c>CompanyLocalizationService.ResolveShiftTypeNameAsync</c> from its step 3 on. For services that already hold the
    /// localizer and must not take on the resolver (the busy detector's conflict text); a desk's own rename is not honoured.
    /// </summary>
    public static string FromResources(IStringLocalizer<SharedResources> localizer, ShiftType type, string culture)
    {
        if (!string.IsNullOrWhiteSpace(type.NameKey))
        {
            var byNameKey = localizer[type.NameKey];
            if (!byNameKey.ResourceNotFound) return byNameKey.Value;
        }

        var byTypeKey = localizer[$"ShiftType_{type.Key}"];
        if (!byTypeKey.ResourceNotFound) return byTypeKey.Value;

        var byRawKey = localizer[type.Key];
        if (!byRawKey.ResourceNotFound) return byRawKey.Value;

        if (culture.StartsWith("he", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(type.NameHe))
            return type.NameHe;
        if (!string.IsNullOrWhiteSpace(type.NameEn))
            return type.NameEn;
        return type.Name;
    }

    /// <summary>Shift type id to its name, in <paramref name="culture"/>, for <paramref name="viewerDesk"/>; one resolver call per distinct type.</summary>
    public static async Task<Dictionary<int, string>> ResolveAsync(
        ICompanyLocalizationService names, IEnumerable<ShiftType> types, int viewerDesk, string culture)
    {
        var map = new Dictionary<int, string>();
        foreach (var type in types)
        {
            if (!map.ContainsKey(type.Id))
                map[type.Id] = await names.ResolveShiftTypeNameAsync(type, viewerDesk, culture);
        }
        return map;
    }
}
