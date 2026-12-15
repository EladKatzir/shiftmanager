using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>
/// PT-23 (O9a): the write-time "name (id)" of a person, a desk or a shift instance that an audit call site only holds the id
/// of, so that the row reads "Assigned Talia Katz (618) to Morning Shift 2026-12-15 (121)" and not "Assigned user 618 to
/// shift instance 121". The text is built by <see cref="AuditText"/>.
///
/// One projection query per call (never a tracked entity, so the lookup cannot make the caller's context "have pending work"
/// for the audit write rule), never inside a loop. It does NOT throw: the action being described is already done, and an
/// audit text is a courtesy. A failed lookup returns the bare "#id" (the id is all that is known; it is not claimed to be
/// deleted), and logs a warning when a logger is passed.
///
/// The lookups ignore the tenant query filter on purpose: an audit call describes who or what the action touched, and the
/// person or desk may belong to another desk than the viewed one (an Owner, a multi-desk member, a cross-desk move). Only the
/// display name is read, by primary key, for an id the call site has ALREADY authorised the acting user to act on; it goes
/// into the audit row of the desk the action happened on, never to the caller.
/// </summary>
public static class AuditNameLookup
{
    /// <summary>"{display name} ({id})", "#{id} (deleted)" when there is no such user, "#{id}" when the lookup failed.</summary>
    public static async Task<string> PersonAsync(AppDbContext db, int userId, ILogger? logger = null)
    {
        try
        {
            // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - primary-key lookup, DisplayName only, for the person the
            // call site is acting on (authorised by the site); the text goes into the audit row only. The tenant filter would
            // hide a person of another desk (cross-desk actions) and the row would name him "deleted".
            var name = await db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.DisplayName)
                .FirstOrDefaultAsync();
            return AuditText.Person(userId, name);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for user {UserId}", userId);
            return Bare(userId);
        }
    }

    /// <summary>Same as <see cref="PersonAsync(AppDbContext, int, ILogger?)"/> for a call site that holds no context of its own
    /// (a handler whose constructor is pinned): it opens a short scope on the request services. No services, no context or a
    /// failure returns the bare "#{id}"; it never throws.</summary>
    public static async Task<string> PersonAsync(IServiceProvider? services, int userId, ILogger? logger = null)
    {
        try
        {
            if (services == null)
                return Bare(userId);
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            return db == null ? Bare(userId) : await PersonAsync(db, userId, logger);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for user {UserId}", userId);
            return Bare(userId);
        }
    }

    /// <summary>"{desk name} ({id})", "#{id} (deleted)" when there is no such desk, "#{id}" when the lookup failed.</summary>
    public static async Task<string> DeskAsync(AppDbContext db, int companyId, ILogger? logger = null)
    {
        try
        {
            // SECURITY-AUDITED: Company carries no tenant query filter; this is a primary-key lookup of the desk NAME only,
            // for a desk the call site is acting on or about; the text goes into the audit row only.
            var names = await db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.Id == companyId)
                .Select(c => new { c.DisplayName, c.Name })
                .FirstOrDefaultAsync();
            return AuditText.Desk(companyId, string.IsNullOrWhiteSpace(names?.DisplayName) ? names?.Name : names.DisplayName);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for desk {CompanyId}", companyId);
            return Bare(companyId);
        }
    }

    /// <summary>"{molecule name} ({id})", "#{id} (deleted)" when there is no such molecule, "#{id}" when the lookup failed.</summary>
    public static async Task<string> MoleculeAsync(AppDbContext db, int moleculeId, ILogger? logger = null)
    {
        try
        {
            // Molecule carries no tenant query filter (it sits above the desk in the hierarchy): a primary-key lookup of the
            // molecule NAME only, for a molecule the call site is acting on or about; the text goes into the audit row only.
            var names = await db.Molecules.AsNoTracking()
                .Where(m => m.Id == moleculeId)
                .Select(m => new { m.DisplayName, m.Name })
                .FirstOrDefaultAsync();
            return AuditText.Molecule(moleculeId, string.IsNullOrWhiteSpace(names?.DisplayName) ? names?.Name : names.DisplayName);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for molecule {MoleculeId}", moleculeId);
            return Bare(moleculeId);
        }
    }

    /// <summary>PT-25b: "{area name} ({id})", "#{id} (deleted)" when there is no such area, "#{id}" when the lookup failed.</summary>
    public static async Task<string> AreaAsync(AppDbContext db, int areaId, ILogger? logger = null)
    {
        try
        {
            // Area carries no tenant query filter (it sits above the desk in the hierarchy): a primary-key lookup of the area NAME
            // only, for an area the call site is acting on or about; the text goes into the audit row only.
            var names = await db.Areas.AsNoTracking()
                .Where(a => a.Id == areaId)
                .Select(a => new { a.DisplayName, a.Name })
                .FirstOrDefaultAsync();
            return AuditText.Entity(areaId, string.IsNullOrWhiteSpace(names?.DisplayName) ? names?.Name : names.DisplayName);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for area {AreaId}", areaId);
            return Bare(areaId);
        }
    }

    /// <summary>Same as <see cref="MoleculeAsync(AppDbContext, int, ILogger?)"/> for a call site that holds no context of its own.</summary>
    public static async Task<string> MoleculeAsync(IServiceProvider? services, int moleculeId, ILogger? logger = null)
    {
        try
        {
            if (services == null)
                return Bare(moleculeId);
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            return db == null ? Bare(moleculeId) : await MoleculeAsync(db, moleculeId, logger);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for molecule {MoleculeId}", moleculeId);
            return Bare(moleculeId);
        }
    }

    /// <summary>Same as <see cref="DeskAsync(AppDbContext, int, ILogger?)"/> for a call site that holds no context of its own.</summary>
    public static async Task<string> DeskAsync(IServiceProvider? services, int companyId, ILogger? logger = null)
    {
        try
        {
            if (services == null)
                return Bare(companyId);
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            return db == null ? Bare(companyId) : await DeskAsync(db, companyId, logger);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for desk {CompanyId}", companyId);
            return Bare(companyId);
        }
    }

    /// <summary>The batch form of <see cref="PersonAsync(AppDbContext, int, ILogger?)"/>, for a site that writes one audit row per
    /// item of a loop: ONE query names every distinct id (id to "name (id)" / "#id (deleted)"), before the loop. No ids, no query.
    /// A failure returns the bare "#id" for every id and logs a warning; it never throws.</summary>
    public static async Task<IReadOnlyDictionary<int, string>> PeopleAsync(AppDbContext db, IEnumerable<int> userIds, ILogger? logger = null)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<int, string>();
        try
        {
            // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - ONE batched read of DisplayName only, by primary key, for the
            // people the call site is acting on (authorised by the site); the text goes into the audit rows only. The tenant
            // filter would hide a person of another desk (a cross-desk cascade) and name him "deleted".
            var names = await db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => ids.Contains(u.Id))
                .Select(u => new { u.Id, u.DisplayName })
                .ToListAsync();
            var byId = names.ToDictionary(n => n.Id, n => n.DisplayName);
            return ids.ToDictionary(id => id, id => AuditText.Person(id, byId.GetValueOrDefault(id)));
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for {Count} users", ids.Count);
            return ids.ToDictionary(id => id, Bare);
        }
    }

    /// <summary>The batch form of <see cref="DeskAsync(AppDbContext, int, ILogger?)"/>: ONE query names every distinct desk id.</summary>
    public static async Task<IReadOnlyDictionary<int, string>> DesksAsync(AppDbContext db, IEnumerable<int> companyIds, ILogger? logger = null)
    {
        var ids = companyIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<int, string>();
        try
        {
            // SECURITY-AUDITED: Company carries no tenant query filter; ONE batched primary-key read of the desk NAMES only, for
            // desks the call site is acting on or about; the text goes into the audit rows only.
            var names = await db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(c => ids.Contains(c.Id))
                .Select(c => new { c.Id, c.DisplayName, c.Name })
                .ToListAsync();
            var byId = names.ToDictionary(n => n.Id, n => string.IsNullOrWhiteSpace(n.DisplayName) ? n.Name : n.DisplayName);
            return ids.ToDictionary(id => id, id => AuditText.Desk(id, byId.GetValueOrDefault(id)));
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for {Count} desks", ids.Count);
            return ids.ToDictionary(id => id, Bare);
        }
    }

    /// <summary>"{shift name} {yyyy-MM-dd} ({id})", "#{id} (deleted)" when there is no such instance, "#{id}" when the lookup
    /// failed. The shift name is the instance's own name, or its shift type's name when the instance has none.</summary>
    public static async Task<string> InstanceAsync(AppDbContext db, int shiftInstanceId, ILogger? logger = null)
    {
        try
        {
            // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - primary-key lookup of one shift instance, reading only its
            // name, date and shift-type name for the audit text of an action the call site has already authorised; a
            // shift instance of another desk (a shared molecule shift) must be named too.
            var shift = await db.ShiftInstances.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.Id == shiftInstanceId)
                .Select(i => new { i.Name, i.WorkDate, TypeKey = i.ShiftType.Key, TypeNameEn = i.ShiftType.NameEn })
                .FirstOrDefaultAsync();
            if (shift == null)
                return AuditText.Instance(shiftInstanceId, null, null);

            var name = !string.IsNullOrWhiteSpace(shift.Name)
                ? shift.Name
                : new Models.ShiftType { Key = shift.TypeKey, NameEn = shift.TypeNameEn }.Name;
            return AuditText.Instance(shiftInstanceId, name, shift.WorkDate);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for shift instance {ShiftInstanceId}", shiftInstanceId);
            return Bare(shiftInstanceId);
        }
    }

    /// <summary>A swap request in one phrase: "{giver} gives {shift} to {taker}", or "{giver} gives up {shift}" when nobody takes it.
    /// The two people come from ONE query; the shift is looked up by <paramref name="shiftInstanceId"/> (null = the shift is gone:
    /// "a shift that no longer exists"). Never throws; a failed lookup gives the bare ids.</summary>
    public static async Task<string> SwapAsync(AppDbContext db, int fromUserId, int? toUserId, int? shiftInstanceId, ILogger? logger = null)
    {
        var people = await PeopleAsync(db, toUserId is int taker ? new[] { fromUserId, taker } : new[] { fromUserId }, logger);
        var shift = shiftInstanceId is int instanceId
            ? await InstanceAsync(db, instanceId, logger)
            : "a shift that no longer exists";
        var giver = people[fromUserId];
        return toUserId is int to
            ? $"{giver} gives {shift} to {people[to]}"
            : $"{giver} gives up {shift}";
    }

    /// <summary>PT-25a: "{grant key} ({grant id}) on role template {template key} ({template id})", the text the role-template edit
    /// page writes for a template grant change, so the Hub's rows for the same change read the same. RoleTemplate and GrantType carry no
    /// tenant filter (reference data). A failed lookup gives the bare ids and logs a warning; it never throws.</summary>
    public static async Task<string> RoleTemplateGrantAsync(AppDbContext db, int roleTemplateId, int grantTypeId, ILogger? logger = null)
    {
        try
        {
            var names = await db.GrantTypes.AsNoTracking()
                .Where(gt => gt.Id == grantTypeId)
                .Select(gt => new { GrantKey = gt.Key, TemplateKey = db.RoleTemplates.Where(t => t.Id == roleTemplateId).Select(t => t.Key).FirstOrDefault() })
                .FirstOrDefaultAsync();
            return $"{AuditText.GrantType(grantTypeId, names?.GrantKey)} on role template {AuditText.RoleTemplate(roleTemplateId, names?.TemplateKey)}";
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for role template grant {GrantTypeId}", grantTypeId);
            return $"(GrantTypeId={grantTypeId}) on role template Id={roleTemplateId}";
        }
    }

    /// <summary>PT-25a: "{key} ({id})" or "#{id} (deleted)" for a role template; one query, never throws (a failure gives "#{id}").</summary>
    public static async Task<string> RoleTemplateAsync(AppDbContext db, int roleTemplateId, ILogger? logger = null)
    {
        try
        {
            var key = await db.RoleTemplates.AsNoTracking().Where(t => t.Id == roleTemplateId).Select(t => t.Key).FirstOrDefaultAsync();
            return AuditText.RoleTemplate(roleTemplateId, key);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Audit name lookup failed for role template {RoleTemplateId}", roleTemplateId);
            return Bare(roleTemplateId);
        }
    }

    private static string Bare(int id) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{id}");
}
