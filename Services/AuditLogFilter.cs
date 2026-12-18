using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PT-24: the ONE filter both audit pages (the desk page and the Owner search) and both of their CSV exports apply, so that the
/// screen and the file can never search or date-cut differently again (the page searched description + name + e-mail, the CSV
/// description only).
/// <para>Dates: the date inputs carry LOCAL calendar days (the page shows local times) while <c>Timestamp</c> is stored in UTC.
/// A day is therefore the local midnight-to-midnight span converted to UTC: a row written at 23:30 local time on the end date
/// belongs to that day, whatever the UTC offset.</para>
/// </summary>
public static class AuditLogFilter
{
    /// <summary>Applies the filters. The caller supplies the query (tenant-filtered or not) and the zone the dates are in.</summary>
    /// <param name="searchDetails">Also search the row's Details text (the Owner search does; the desk page never did).</param>
    /// <param name="hideAutomatic">PT-26 (B3): leave out the rows the automatic change capture wrote (action <c>Auto:...</c>). The page, the page count and the CSV
    /// all go through here, so the file never lists what the screen hides.</param>
    public static IQueryable<AuditLog> Apply(
        IQueryable<AuditLog> query,
        DateTime? startDate,
        DateTime? endDate,
        int? userId,
        string? action,
        string? entityType,
        string? searchTerm,
        bool searchDetails,
        TimeZoneInfo zone,
        bool hideAutomatic = false)
    {
        if (startDate.HasValue)
        {
            var fromUtc = LocalDayStartUtc(startDate.Value, zone);
            query = query.Where(a => a.Timestamp >= fromUtc);
        }

        if (endDate.HasValue)
        {
            // Exclusive: the start of the NEXT local day.
            var untilUtc = LocalDayStartUtc(endDate.Value.Date.AddDays(1), zone);
            query = query.Where(a => a.Timestamp < untilUtc);
        }

        if (userId.HasValue)
            query = query.Where(a => a.UserId == userId.Value);

        if (!string.IsNullOrWhiteSpace(action))
            query = query.Where(a => a.Action == action);

        if (hideAutomatic)
            query = query.Where(a => !a.Action.StartsWith("Auto:"));

        // PT-26 (B3): the entity type is compared without regard to case. The automatic capture writes the catalog names "company", "molecule" and
        // "area" in lower case while ten hand-written audit sites write "Company", "Molecule" and "Area": one choice in the list must find both.
        // The value is lower-cased here and the column by the database (LOWER(), which is exact for the ASCII type names).
        if (!string.IsNullOrWhiteSpace(entityType))
        {
            var entityLower = entityType.ToLowerInvariant();
            // The comparison is TRANSLATED to SQL (LOWER(column) = @value); it is not run by .NET, so the culture and ordinal-comparison rules these
            // analysers ask for do not apply, and string.Equals(.., OrdinalIgnoreCase) cannot be translated (the same pattern as UserApiService).
#pragma warning disable CA1304, CA1311, CA1862
            query = query.Where(a => a.EntityType.ToLower() == entityLower);
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            query = searchDetails
                ? query.Where(a => a.Description.Contains(searchTerm) ||
                                   a.UserDisplayName.Contains(searchTerm) ||
                                   a.UserEmail.Contains(searchTerm) ||
                                   (a.Details != null && a.Details.Contains(searchTerm)))
                : query.Where(a => a.Description.Contains(searchTerm) ||
                                   a.UserDisplayName.Contains(searchTerm) ||
                                   a.UserEmail.Contains(searchTerm));
        }

        return query;
    }

    /// <summary>The UTC instant at which the local calendar day of <paramref name="day"/> starts in <paramref name="zone"/>.
    /// A local midnight that does not exist (a zone whose clocks skip an hour at midnight) starts one hour later.</summary>
    internal static DateTime LocalDayStartUtc(DateTime day, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
            local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
