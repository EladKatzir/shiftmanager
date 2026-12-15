using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PT-24: <see cref="IAuditReferenceResolver"/> over the application database. Names are read at the moment a page is shown
/// (no cache that outlives the request), so a renamed person shows under the name he has now and a deleted one reads "#N (deleted)".
/// <para><b>What it may read.</b> An audit row lists ids of people and shifts of other desks as well (an Owner assigns across
/// desks, a person is moved between desks), and the tenant query filter would hide those names and make a live person read
/// "(deleted)". So the lookups ignore that filter, but only for the ids printed in the descriptions of the rows the caller
/// ALREADY shows its viewer, and only the display name (plus, for a shift instance, its date and shift name) comes back. No row,
/// e-mail or other column is read, and nothing is returned for an id that no shown row printed.</para>
/// </summary>
public sealed class AuditReferenceResolver : IAuditReferenceResolver
{
    // "user 662", "trainee #12", "shift type 5", "shift instance 126": the keyword is a whole word (not "superuser 5"), the id a
    // whole number, and a token that is already followed by " (" (a name was attached) is left as it is.
    private static readonly Regex Reference = new(
        @"(?<![\w#])(?<kind>shift\s+instance|shift\s+type|trainee|user)\s+#?(?<id>\d{1,9})(?![\w])(?! \()",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private readonly AppDbContext _db;
    private readonly ILogger<AuditReferenceResolver>? _logger;

    public AuditReferenceResolver(AppDbContext db, ILogger<AuditReferenceResolver>? logger = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> RenderAsync(IReadOnlyList<AuditLog> page, bool crossDesk)
    {
        if (page == null || page.Count == 0)
            return Array.Empty<string>();

        var stored = page.Select(r => r.Description ?? string.Empty).ToList();
        try
        {
            var userIds = new HashSet<int>();
            var typeIds = new HashSet<int>();
            var instanceIds = new HashSet<int>();
            foreach (var text in stored)
            {
                foreach (Match m in Reference.Matches(text))
                {
                    if (!int.TryParse(m.Groups["id"].Value, out var id))
                        continue;
                    switch (KindOf(m))
                    {
                        case RefKind.Person: userIds.Add(id); break;
                        case RefKind.ShiftType: typeIds.Add(id); break;
                        default: instanceIds.Add(id); break;
                    }
                }
            }

            if (userIds.Count == 0 && typeIds.Count == 0 && instanceIds.Count == 0)
                return stored;

            var people = userIds.Count == 0 ? new Dictionary<int, string?>() : await LoadPeopleAsync(userIds);
            var types = typeIds.Count == 0 ? new Dictionary<int, string?>() : await LoadShiftTypesAsync(typeIds);
            var instances = instanceIds.Count == 0 ? new Dictionary<int, (string? Name, DateOnly Date)>() : await LoadInstancesAsync(instanceIds);

            var result = new List<string>(stored.Count);
            foreach (var text in stored)
            {
                result.Add(Reference.Replace(text, m =>
                {
                    if (!int.TryParse(m.Groups["id"].Value, out var id))
                        return m.Value;
                    return KindOf(m) switch
                    {
                        RefKind.Person => AuditText.Person(id, people.GetValueOrDefault(id)),
                        RefKind.ShiftType => AuditText.ShiftType(id, types.GetValueOrDefault(id)),
                        _ => instances.TryGetValue(id, out var inst)
                                ? AuditText.Instance(id, inst.Name, inst.Date)
                                : AuditText.Instance(id, null, null)
                    };
                }));
            }
            return result;
        }
        catch (Exception ex)
        {
            // A display courtesy: the page must still show the stored text.
            _logger?.LogWarning(ex, "Resolving audit references failed; showing the stored descriptions");
            return stored;
        }
    }

    private enum RefKind { Person, ShiftType, ShiftInstance }

    private static RefKind KindOf(Match m)
    {
        var kind = m.Groups["kind"].Value;
        if (kind.StartsWith("shift", StringComparison.OrdinalIgnoreCase))
            return kind.EndsWith("instance", StringComparison.OrdinalIgnoreCase) ? RefKind.ShiftInstance : RefKind.ShiftType;
        return RefKind.Person; // "user" and "trainee" are both people
    }

    private async Task<Dictionary<int, string?>> LoadPeopleAsync(HashSet<int> ids)
    {
        var idList = ids.ToList();
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - ONE batched read of DisplayName only, bounded by the user ids
        // printed in the descriptions of the audit rows the caller already shows its viewer. The tenant filter would hide a
        // person of another desk (cross-desk assignments, moves) and name him "(deleted)"; no other column is read.
        var rows = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => idList.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName })
            .ToListAsync();
        return rows.ToDictionary(r => r.Id, r => (string?)r.DisplayName);
    }

    private async Task<Dictionary<int, string?>> LoadShiftTypesAsync(HashSet<int> ids)
    {
        var idList = ids.ToList();
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - ONE batched read of the shift type's key and English name only,
        // bounded by the shift type ids printed in the descriptions of audit rows the viewer already sees; a shift type of
        // another desk's scope must be named too.
        var rows = await _db.ShiftTypes.IgnoreQueryFilters().AsNoTracking()
            .Where(t => idList.Contains(t.Id))
            .Select(t => new { t.Id, t.Key, t.NameEn })
            .ToListAsync();
        return rows.ToDictionary(r => r.Id, r => (string?)new ShiftType { Key = r.Key, NameEn = r.NameEn }.Name);
    }

    private async Task<Dictionary<int, (string? Name, DateOnly Date)>> LoadInstancesAsync(HashSet<int> ids)
    {
        var idList = ids.ToList();
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - ONE batched read of each shift instance's name, date and its
        // shift type's name only, bounded by the shift instance ids printed in the descriptions of audit rows the viewer
        // already sees; a shared (molecule-wide) shift of another desk must be named too.
        var rows = await _db.ShiftInstances.IgnoreQueryFilters().AsNoTracking()
            .Where(i => idList.Contains(i.Id))
            .Select(i => new { i.Id, i.Name, i.WorkDate, TypeKey = i.ShiftType.Key, TypeNameEn = i.ShiftType.NameEn })
            .ToListAsync();
        return rows.ToDictionary(
            r => r.Id,
            r => ((string?)(!string.IsNullOrWhiteSpace(r.Name) ? r.Name : new ShiftType { Key = r.TypeKey, NameEn = r.TypeNameEn }.Name), r.WorkDate));
    }
}
