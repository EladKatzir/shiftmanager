using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// The qualification chip of a By User row: the first qualification as typed, "+" after it when there are more
/// (<see cref="Text"/>), and the complete list for the tooltip (<see cref="All"/>).
/// </summary>
public sealed record QualificationChip(string First, int Extra, string All)
{
    public string Text => Extra > 0 ? First + "+" : First;
}

/// <summary>What a By User row shows next to a person's name: the hometype under it, the qualification chip beside it.</summary>
public sealed record UserRowExtras(string? HomeTypeLabel, QualificationChip? Qualification)
{
    public static readonly UserRowExtras None = new(null, null);
}

/// <summary>
/// Reads <see cref="AppUser.Certifications"/>, which holds either a JSON array of strings (the profile editor) or a legacy comma list.
/// Never throws and never returns a fragment of broken JSON: a value it cannot read as a list is "no qualifications".
/// </summary>
public static class QualificationsParser
{
    // A double quote is NOT here: it is the gershayim of a Hebrew acronym (מ"כ, מפ"צ), which legacy comma lists do contain.
    private static readonly char[] JsonStructure = { '[', ']', '{', '}' };

    public static IReadOnlyList<string> Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return Array.Empty<string>();

        var trimmed = stored.Trim();
        IEnumerable<string> candidates;
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return Array.Empty<string>();
                candidates = doc.RootElement.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString() ?? string.Empty)
                    .ToList();
            }
            catch (JsonException)
            {
                return Array.Empty<string>();
            }
        }
        else
        {
            // legacy: "Pilot, Medic"; an item that still carries JSON brackets is a damaged value, not a qualification
            candidates = trimmed.Split(',').Where(item => item.IndexOfAny(JsonStructure) < 0);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var candidate in candidates)
        {
            var item = candidate.Trim();
            if (item.Length > 0 && seen.Add(item))
                result.Add(item);
        }
        return result;
    }

    /// <summary>The longest text a form accepts for the field (the profile editors use the same limit).</summary>
    public const int MaxTypedLength = 5000;

    /// <summary>
    /// The free text a person types on a form ("Pilot, Medic") in the shape the profile editor stores: a JSON array of the trimmed,
    /// de-duplicated items, or null when nothing is left (an empty optional field stores nothing, not "[]").
    /// It goes through <see cref="Parse"/>, so what is stored is exactly what the calendar chip reads back.
    /// </summary>
    public static string? ToStoredValue(string? typed)
    {
        var items = Parse(typed);
        return items.Count == 0 ? null : JsonSerializer.Serialize(items);
    }
}

/// <summary>
/// Builds <see cref="UserRowExtras"/> for the users of a calendar in one query (the hometypes), so a By User grid never loops one query
/// per person. Static on purpose: the five row builders (Shifts, Chores, Overview, Team) call it without a new constructor dependency.
/// </summary>
public static class UserRowExtrasBuilder
{
    /// <param name="moleculeId">When given, only a hometype of that molecule labels a user (a rotation of another molecule is not theirs).</param>
    public static async Task<IReadOnlyDictionary<int, UserRowExtras>> BuildAsync(AppDbContext db, IEnumerable<AppUser> users, int? moleculeId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(users);

        var list = users.ToList();
        var typeIds = list.Where(u => u.HomeTypeId.HasValue).Select(u => u.HomeTypeId!.Value).Distinct().ToList();

        var labels = new Dictionary<int, string>();
        var labelMolecule = new Dictionary<int, int>();
        Dictionary<int, int?>? deskMolecule = null;
        if (typeIds.Count > 0)
        {
            var hebrew = CultureInfo.CurrentUICulture.Name.StartsWith("he", StringComparison.OrdinalIgnoreCase);
            // SECURITY-AUDITED: SAFE - reads only the display name of the hometypes the listed users carry (explicit ids), and only
            // active ones of the calendar's own molecule; the grid has already decided which users the viewer may see.
            var rows = await db.HomeTypes
                .IgnoreQueryFilters()
                .Where(h => typeIds.Contains(h.Id) && h.IsActive && (moleculeId == null || h.MoleculeId == moleculeId))
                .Select(h => new { h.Id, h.Name, h.NameHe, h.MoleculeId })
                .ToListAsync();
            foreach (var row in rows)
            {
                labels[row.Id] = hebrew && !string.IsNullOrWhiteSpace(row.NameHe) ? row.NameHe! : row.Name;
                labelMolecule[row.Id] = row.MoleculeId;
            }

            // No molecule given (Overview, Team): each person's OWN desk decides whether the rotation is theirs. A user whose primary
            // desk moved to another molecule keeps their old HomeTypeId; it must not be shown (the sync gives them no rows either).
            if (moleculeId == null && rows.Count > 0)
            {
                var companyIds = list.Where(u => u.HomeTypeId.HasValue).Select(u => u.CompanyId).Distinct().ToList();
                // SECURITY-AUDITED: SAFE - reads only the molecule id of the desks the listed users belong to (explicit ids).
                deskMolecule = await db.Companies
                    .IgnoreQueryFilters()
                    .Where(c => companyIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, c => c.MoleculeId);
            }
        }

        var map = new Dictionary<int, UserRowExtras>();
        foreach (var user in list)
        {
            if (map.ContainsKey(user.Id))
                continue;

            string? label = user.HomeTypeId.HasValue && labels.TryGetValue(user.HomeTypeId.Value, out var l) && !string.IsNullOrWhiteSpace(l) ? l : null;
            // a desk that is known to sit in another molecule than the rotation's: not their rotation (an unknown desk is given the benefit of the doubt)
            if (label != null && deskMolecule != null && deskMolecule.TryGetValue(user.CompanyId, out var deskMol) && deskMol != labelMolecule[user.HomeTypeId!.Value])
                label = null;

            QualificationChip? chip = null;
            var qualifications = QualificationsParser.Parse(user.Certifications);
            if (qualifications.Count > 0)
                chip = new QualificationChip(qualifications[0], qualifications.Count - 1, string.Join(", ", qualifications));

            map[user.Id] = label is null && chip is null ? UserRowExtras.None : new UserRowExtras(label, chip);
        }
        return map;
    }

    /// <summary>The extras of one user; an id that is not in the map (or a null map) yields <see cref="UserRowExtras.None"/>.</summary>
    public static UserRowExtras For(IReadOnlyDictionary<int, UserRowExtras>? map, int userId)
        => map is not null && map.TryGetValue(userId, out var extras) ? extras : UserRowExtras.None;
}
