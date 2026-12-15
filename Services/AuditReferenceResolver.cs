using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PT-24: <see cref="IAuditReferenceResolver"/> over the application database. Names are read at the moment a page is shown
/// (no cache that outlives the request), so a renamed person shows under the name he has now and a deleted one reads "#N (deleted)".
/// <para><b>Whose names it may read.</b> A description can carry text a user typed ("Created chore 'user 400'"), so the ids in it
/// are NOT ids the viewer is entitled to see. The caller says which scope applies (<c>crossDesk</c>). <b>Desk scope</b>
/// (<c>false</c>: the desk audit page and its CSV): the names are read THROUGH the tenant filter, so only the viewed desk's people
/// and shifts are named (a shift type only when the viewed desk has shifts of it); a reference the filter hides stays exactly as
/// stored and is never turned into "(deleted)", so the page cannot be used to probe other desks. <b>Cross-desk scope</b>
/// (<c>true</c>: the Owner's search, whose viewer sees every desk anyway): the tenant filter is ignored, because an Owner's audit
/// row lists people and shifts of every desk and the filter would make a live person read "(deleted)". Either way only the display
/// name (plus, for a shift instance, its date and shift name) comes back: no row, e-mail or other column is read.</para>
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

            var people = userIds.Count == 0 ? new Dictionary<int, string?>() : await LoadPeopleAsync(userIds, crossDesk);
            var types = typeIds.Count == 0 ? new Dictionary<int, string?>() : await LoadShiftTypesAsync(typeIds, crossDesk);
            var instances = instanceIds.Count == 0 ? new Dictionary<int, (string? Name, DateOnly Date)>() : await LoadInstancesAsync(instanceIds, crossDesk);

            var result = new List<string>(stored.Count);
            foreach (var text in stored)
            {
                result.Add(Reference.Replace(text, m =>
                {
                    if (!int.TryParse(m.Groups["id"].Value, out var id))
                        return m.Value;
                    // Desk scope: what the tenant filter hid is not in the dictionaries, and the reference stays as stored (it must
                    // not read "(deleted)": that would tell the viewer the id is unknown to this desk, or does not exist at all).
                    // Cross-desk scope: an id nobody has is a deleted person or shift.
                    return KindOf(m) switch
                    {
                        RefKind.Person => people.TryGetValue(id, out var person) ? AuditText.Person(id, person)
                            : crossDesk ? AuditText.Person(id, null) : m.Value,
                        RefKind.ShiftType => types.TryGetValue(id, out var type) ? AuditText.ShiftType(id, type)
                            : crossDesk ? AuditText.ShiftType(id, null) : m.Value,
                        _ => instances.TryGetValue(id, out var inst) ? AuditText.Instance(id, inst.Name, inst.Date)
                            : crossDesk ? AuditText.Instance(id, null, null) : m.Value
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

    private async Task<Dictionary<int, string?>> LoadPeopleAsync(HashSet<int> ids, bool crossDesk)
    {
        var idList = ids.ToList();
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here ONLY in cross-desk scope, which only the Owner search asks for (its
        // page is Grant:AdminAccess and already reads every desk's audit rows): ONE batched read of DisplayName only. In desk
        // scope the query is NOT filter-free: the tenant filter applies, so a typed "user 400" never names another desk's person.
        var users = crossDesk ? _db.Users.IgnoreQueryFilters() : _db.Users;
        var rows = await users.AsNoTracking()
            .Where(u => idList.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName })
            .ToListAsync();
        return rows.ToDictionary(r => r.Id, r => (string?)r.DisplayName);
    }

    private async Task<Dictionary<int, string?>> LoadShiftTypesAsync(HashSet<int> ids, bool crossDesk)
    {
        var idList = ids.ToList();
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here ONLY in cross-desk scope (the Owner search): ONE batched read of the
        // shift type's key and English name only. A shift type has no tenant filter of its own, so in desk scope it is named only
        // when the viewed desk has shifts of it - the existence test reads the shift instances THROUGH their tenant filter.
        var types = crossDesk ? _db.ShiftTypes.IgnoreQueryFilters() : _db.ShiftTypes.Where(t => _db.ShiftInstances.Any(i => i.ShiftTypeId == t.Id));
        var rows = await types.AsNoTracking()
            .Where(t => idList.Contains(t.Id))
            .Select(t => new { t.Id, t.Key, t.NameEn })
            .ToListAsync();
        return rows.ToDictionary(r => r.Id, r => (string?)new ShiftType { Key = r.Key, NameEn = r.NameEn }.Name);
    }

    private async Task<Dictionary<int, (string? Name, DateOnly Date)>> LoadInstancesAsync(HashSet<int> ids, bool crossDesk)
    {
        var idList = ids.ToList();
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here ONLY in cross-desk scope (the Owner search): ONE batched read of each
        // shift instance's name, date and its shift type's name only. In desk scope the tenant filter applies, so a typed
        // "shift instance 9000" never names another desk's shift.
        var instances = crossDesk ? _db.ShiftInstances.IgnoreQueryFilters() : _db.ShiftInstances;
        var rows = await instances.AsNoTracking()
            .Where(i => idList.Contains(i.Id))
            .Select(i => new { i.Id, i.Name, i.WorkDate, TypeKey = i.ShiftType.Key, TypeNameEn = i.ShiftType.NameEn })
            .ToListAsync();
        return rows.ToDictionary(
            r => r.Id,
            r => ((string?)(!string.IsNullOrWhiteSpace(r.Name) ? r.Name : new ShiftType { Key = r.TypeKey, NameEn = r.TypeNameEn }.Name), r.WorkDate));
    }
}
