using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PT-12b: resolves the display names of a set of shift types once each (the resolver may read the company's overrides from the
/// database), for ONE desk and culture. The desk is the VIEWED desk (<see cref="ITenantResolver.GetCurrentTenantId"/>): the
/// overrides are read through the tenant-filtered context, so asking with an instance's stamp (provenance: the desk of
/// whoever created the row) finds nothing.
/// </summary>
public static class ShiftTypeNames
{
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
