using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// Moves a whole company from one molecule to another. Modeled on <see cref="UserCompanyTransferService"/>:
/// the company keeps its Id (so CompanyId foreign keys — users, vacations — stay valid automatically),
/// but everything molecule-scoped (shift scheduling, chores, per-user job-type/department/home-type and
/// category memberships, molecule-scoped grants) belongs to the OLD molecule and is cleared/rebuilt.
/// Vacations (TimeOffRequest) and accounts survive.
/// </summary>
public class CompanyMoleculeTransferService : ICompanyMoleculeTransferService
{
    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly IConcurrencyService _concurrencyService;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<CompanyMoleculeTransferService> _logger;
    private readonly IShiftBroadcaster? _shiftBroadcaster;
    private readonly IChoreBroadcaster? _choreBroadcaster;
    private readonly IShiftInstanceDeskReleaseService _deskRelease;

    public CompanyMoleculeTransferService(
        AppDbContext db,
        IGrantService grantService,
        IConcurrencyService concurrencyService,
        IAuditLogService auditLogService,
        ILogger<CompanyMoleculeTransferService> logger,
        IShiftBroadcaster? shiftBroadcaster = null,
        IChoreBroadcaster? choreBroadcaster = null,
        IShiftInstanceDeskReleaseService? deskRelease = null)
    {
        _shiftBroadcaster = shiftBroadcaster;
        _choreBroadcaster = choreBroadcaster;
        _db = db;
        _grantService = grantService;
        _concurrencyService = concurrencyService;
        _auditLogService = auditLogService;
        _logger = logger;
        _deskRelease = deskRelease ?? new ShiftInstanceDeskReleaseService(db);
    }

    public async Task<CompanyMoveImpact> GetMoveImpactAsync(int companyId, int targetMoleculeId)
    {
        // SECURITY-AUDITED: read-only preview, every count scoped to the explicit companyId.
        var company = await _db.Companies.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId);
        var targetValid = await _db.Molecules.IgnoreQueryFilters().AnyAsync(m => m.Id == targetMoleculeId);

        if (company == null)
            return new CompanyMoveImpact(0, 0, 0, 0, 0, 0, targetValid, new[] { "Company not found" });

        var warnings = new List<string>();
        if (company.MoleculeId == targetMoleculeId)
            warnings.Add("Company is already in the target molecule");

        // PT-16: what the move really deletes: the desk's own assignments, and its instances except those that carry another desk's
        // assignment (kept and re-stamped, see ReleaseDeskShiftsAsync).
        var shiftRelease = await _deskRelease.PreviewDeskShiftReleaseAsync(companyId);
        var shiftInstances = shiftRelease.InstancesDeleted;
        var shiftAssignments = shiftRelease.AssignmentsDeleted;
        var shiftPrograms = await _db.ShiftPrograms.IgnoreQueryFilters().CountAsync(p => p.CompanyId == companyId);
        var chores = await _db.Chores.IgnoreQueryFilters().CountAsync(c => c.CompanyId == companyId);
        var affectedUsers = await _db.Users.IgnoreQueryFilters().CountAsync(u => u.CompanyId == companyId);
        var companyShiftTypes = await _db.ShiftTypes.IgnoreQueryFilters().CountAsync(st => st.CompanyId == companyId);

        return new CompanyMoveImpact(shiftInstances, shiftAssignments, shiftPrograms, chores,
            affectedUsers, companyShiftTypes, targetValid, warnings);
    }

    public async Task<CompanyMoveResult> MoveCompanyToMoleculeAsync(int companyId, int targetMoleculeId, int actingAdminId)
    {
        var company = await _db.Companies.IgnoreQueryFilters() // SECURITY-AUDITED: load move target by explicit id
            .FirstOrDefaultAsync(c => c.Id == companyId);
        if (company == null) return new CompanyMoveResult(false, "Error_CompanyNotFound");

        var targetMolecule = await _db.Molecules.IgnoreQueryFilters() // SECURITY-AUDITED: validate dest by explicit id
            .FirstOrDefaultAsync(m => m.Id == targetMoleculeId);
        if (targetMolecule == null) return new CompanyMoveResult(false, "Error_MoleculeNotFound");
        if (company.MoleculeId == targetMoleculeId) return new CompanyMoveResult(false, "Error_MoveSameMolecule");

        var sourceMoleculeId = company.MoleculeId;

        // FX-2 round 3 (M-8): the old molecule's Shifts calendars as they are BEFORE the move (a job-type calendar whose only people
        // were on this desk has none afterwards); announced after the commit. Never throws.
        IReadOnlyList<string> oldCalendars = _shiftBroadcaster is null || sourceMoleculeId is not int sourceMolecule
            ? Array.Empty<string>()
            : await _shiftBroadcaster.CaptureMoleculeCalendarsAsync(sourceMolecule);

        // Users whose PRIMARY company is this one — they move with the company.
        var userIds = await _db.Users.IgnoreQueryFilters()
            .Where(u => u.CompanyId == companyId).Select(u => u.Id).ToListAsync();

        using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            // D3: the desk's OWN shift types are deleted below and ShiftInstance.ShiftTypeId is ON DELETE CASCADE, so another desk's
            // assignment on an instance of such a type would be deleted with it, and the release (PT-16) cannot spare it. Refuse, with
            // the number of shifts in the way, before anything is changed. Asked inside the transaction, ahead of the first write.
            var shiftsInTheWay = await _deskRelease.CountOtherDesksShiftsOnOwnShiftTypesAsync(companyId);
            if (shiftsInTheWay > 0)
            {
                await tx.RollbackAsync();
                return new CompanyMoveResult(false, "Error_DeskShiftTypesCarryOtherDesksShifts",
                    shiftsInTheWay.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            // --- A. Shift scheduling data ("all existing shifts will be deleted"). ---
            // PT-16 (N1): the desk's own assignments, and the instances stamped with it EXCEPT those that carry another desk's assignment.
            // Shifts are molecule-wide; such an instance stays in the OLD molecule (where the other desks are), re-stamped to a desk that
            // stays there. Deleting it would take the other desks' rows through the database cascade. Runs inside this transaction.
            await _deskRelease.ReleaseDeskShiftsAsync(companyId);

            // Weekly/master templates would otherwise regenerate instances against the OLD molecule's
            // shift types. Delete their child rows first (ProgramDay.ProgramId / MasterProgramItem.MasterProgramId).
            var programIds = await _db.ShiftPrograms.IgnoreQueryFilters().Where(p => p.CompanyId == companyId).Select(p => p.Id).ToListAsync();
            if (programIds.Count > 0)
                await _db.ProgramDays.Where(pd => programIds.Contains(pd.ProgramId)).ExecuteDeleteAsync();
            await _db.ShiftPrograms.IgnoreQueryFilters().Where(p => p.CompanyId == companyId).ExecuteDeleteAsync();

            var masterIds = await _db.MasterPrograms.IgnoreQueryFilters().Where(mp => mp.CompanyId == companyId).Select(mp => mp.Id).ToListAsync();
            if (masterIds.Count > 0)
                await _db.MasterProgramItems.Where(mi => masterIds.Contains(mi.MasterProgramId)).ExecuteDeleteAsync();
            await _db.MasterPrograms.IgnoreQueryFilters().Where(mp => mp.CompanyId == companyId).ExecuteDeleteAsync();

            // Company-scoped shift types reference the OLD molecule (molecule-scoped types are shared — leave them).
            await _db.ShiftTypes.IgnoreQueryFilters().Where(st => st.CompanyId == companyId).ExecuteDeleteAsync();

            // Old-molecule grouping membership.
            await _db.ShiftGroupingCompanies.Where(g => g.CompanyId == companyId).ExecuteDeleteAsync();

            // --- B. Chores (molecule/ChoreType-tied). ---
            await _db.Chores.IgnoreQueryFilters().Where(c => c.CompanyId == companyId).ExecuteDeleteAsync();

            // --- C. Per-user molecule-scoped config for the company's users. ---
            if (userIds.Count > 0)
            {
                await _db.UserShiftCategories.Where(uc => userIds.Contains(uc.UserId)).ExecuteDeleteAsync();
                await _db.UserChoreCategories.Where(uc => userIds.Contains(uc.UserId)).ExecuteDeleteAsync();
                await _db.UserChoreExemptions.Where(ue => userIds.Contains(ue.UserId)).ExecuteDeleteAsync();
                // Scalar FKs point at old-molecule/area-scoped rows — reset (admin re-assigns in the new molecule).
                await _db.Users.IgnoreQueryFilters().Where(u => userIds.Contains(u.Id))
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(u => u.JobTypeId, (int?)null)
                        .SetProperty(u => u.DepartmentId, (int?)null)
                        .SetProperty(u => u.HomeTypeId, (int?)null)
                        .SetProperty(u => u.HomeGeneratedThrough, (DateOnly?)null));
            }

            // Home-rotation config for this company (carries the old MoleculeId).
            await _db.HomeTypeOverrides.IgnoreQueryFilters().Where(h => h.CompanyId == companyId).ExecuteDeleteAsync();
            await _db.HomeTypes.IgnoreQueryFilters().Where(h => h.CompanyId == companyId).ExecuteDeleteAsync();

            // Reset the per-company membership molecule columns (covers primary + secondary members of this company).
            await _db.CompanyMemberships.Where(m => m.CompanyId == companyId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.JobTypeId, (int?)null)
                    .SetProperty(m => m.DepartmentId, (int?)null)
                    .SetProperty(m => m.HomeTypeId, (int?)null));

            // --- D. The essential mutation. Persist BEFORE rebuilding grants so the grant scope
            //        builder resolves the NEW hierarchy. ---
            company.MoleculeId = targetMoleculeId;
            var save1 = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "CompanyMoleculeMove", companyId);
            if (!save1.Success)
            {
                await tx.RollbackAsync();
                return new CompanyMoveResult(false, "Error_ConcurrencyConflict");
            }

            // --- E. Rebuild grants for the company's users under the new hierarchy. ---
            foreach (var uid in userIds)
            {
                // Revoke old grants/role-assignments (scoped to the old molecule/area).
                await _db.Grants.IgnoreQueryFilters().Where(g => g.UserId == uid).ExecuteDeleteAsync();
                await _db.UserRoleAssignments.IgnoreQueryFilters().Where(a => a.UserId == uid).ExecuteDeleteAsync();

                var user = await _db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == uid);
                string templateKey;
                if (user.RoleTemplateId.HasValue)
                {
                    templateKey = await _db.RoleTemplates.IgnoreQueryFilters()
                        .Where(rt => rt.Id == user.RoleTemplateId.Value)
                        .Select(rt => rt.Key)
                        .FirstOrDefaultAsync() ?? Helpers.RoleTemplateMapper.MapUserRoleToRoleTemplateKey(user.Role, null);
                }
                else
                {
                    templateKey = Helpers.RoleTemplateMapper.MapUserRoleToRoleTemplateKey(user.Role, null);
                }

                var scope = await _grantService.BuildRoleTemplateScopeAsync(templateKey, companyId, jobTypeId: null);
                await _grantService.AssignRoleTemplateGrantsAsync(uid, templateKey, scope, grantedByUserId: actingAdminId);
            }

            var save2 = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "CompanyMoleculeMove", companyId);
            if (!save2.Success)
            {
                await tx.RollbackAsync();
                return new CompanyMoveResult(false, "Error_ConcurrencyConflict");
            }

            // --- Audit both molecules so admins on either side can see the move. ---
            var detail = $"companyId={companyId};from={sourceMoleculeId};to={targetMoleculeId};by={actingAdminId};users={userIds.Count}";
            // PT-23: the row names the desk and both molecules ("name (id)").
            var sourceMoleculeName = sourceMoleculeId is int sourceId
                ? await _db.Molecules.IgnoreQueryFilters().AsNoTracking() // SECURITY-AUDITED: SAFE - primary-key lookup of a molecule NAME for the audit text of the move this method just performed
                    .Where(m => m.Id == sourceId).Select(m => m.DisplayName).FirstOrDefaultAsync()
                : null;
            var companyText = AuditText.Desk(companyId, string.IsNullOrWhiteSpace(company.DisplayName) ? company.Name : company.DisplayName);
            var sourceText = sourceMoleculeId is int sourceMoleculeKey ? AuditText.Molecule(sourceMoleculeKey, sourceMoleculeName) : "none";
            var targetText = AuditText.Molecule(targetMoleculeId, targetMolecule.DisplayName);
            await _auditLogService.LogUserActionAsync(actingAdminId, companyId, "CompanyMovedMolecule", "Company", companyId,
                $"Company {companyText} moved from molecule {sourceText} to {targetText}", detail);

            await tx.CommitAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Company move failed: company {CompanyId} -> molecule {MoleculeId}", companyId, targetMoleculeId);
            try { await tx.RollbackAsync(); } catch { /* tx already done */ }
            return new CompanyMoveResult(false, "Error_MoveFailed");
        }

        // FX-2 round 3 (M-8): committed - the open calendars of both molecules (best effort; the broadcasters never throw). The old
        // molecule lost the desk's shifts, chores and people (its Shifts calendars captured above, its Chores calendar); the new one
        // and the desk's Overview are told as for any company-wide change.
        if (_shiftBroadcaster is not null)
        {
            await _shiftBroadcaster.NotifyCalendarGroupsAsync(oldCalendars, ShiftChange.Updated);
            await _shiftBroadcaster.NotifyCompanyCalendarsAsync(companyId, ShiftChange.Updated, choresRosterChanged: true);
        }
        if (_choreBroadcaster is not null && sourceMoleculeId is int oldMolecule)
            await _choreBroadcaster.NotifyAsync(oldMolecule, new CalendarChoreChangedEvent(
                0, null, DateOnly.FromDateTime(DateTime.Today), 0, string.Empty, ChoreChange.Updated));
        return new CompanyMoveResult(true);
    }
}
