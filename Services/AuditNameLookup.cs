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

    private static string Bare(int id) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{id}");
}
