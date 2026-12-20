using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

public sealed class GrantBackfillService : IGrantBackfillService
{
    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly IHierarchyService _hierarchyService;
    private readonly ILogger<GrantBackfillService> _logger;

    public GrantBackfillService(
        AppDbContext db,
        IGrantService grantService,
        IHierarchyService hierarchyService,
        ILogger<GrantBackfillService> logger)
    {
        _db = db;
        _grantService = grantService;
        _hierarchyService = hierarchyService;
        _logger = logger;
    }

    public async Task<BackfillReport> PreviewAsync(int? roleTemplateId = null)
    {
        var report = new BackfillReport();

        var users = await LoadEligibleUsersAsync(roleTemplateId);
        report.UsersScanned = users.Count;

        var templateIds = users.Where(u => u.RoleTemplateId.HasValue)
                               .Select(u => u.RoleTemplateId!.Value).Distinct().ToList();
        var templateKeys = await _db.RoleTemplates
            .Where(rt => templateIds.Contains(rt.Id))
            .ToDictionaryAsync(rt => rt.Id, rt => rt.Key);

        // Cache GrantType Id -> Key for human-readable report (2026-04-16).
        var grantKeyMap = await _db.GrantTypes
            .ToDictionaryAsync(gt => gt.Id, gt => gt.Key);

        string KeyOf(int id) => grantKeyMap.GetValueOrDefault(id, $"#{id}");

        foreach (var u in users)
        {
            var tId = u.RoleTemplateId!.Value;

            // The plan is the very calculation Execute writes from, so this dry run can never promise something
            // Execute does not do (or hide a removal it would make - the earlier preview never mentioned stale rows).
            var plan = await _grantService.PlanAutoGrantsAsync(u.Id, tId, await BuildRoleScopeAsync(u));
            if (plan.IsEmpty) continue;

            var heldTypeIds = await _db.Grants
                .IgnoreQueryFilters()
                .Where(g => g.UserId == u.Id)
                .Select(g => g.GrantTypeId)
                .Distinct()
                .ToListAsync();

            // A grant type the user has no row of at all is MISSING; one they hold at another scope is a SCOPE MISMATCH
            // (the template moved it - e.g. company rows after the template went molecule-wide).
            var missingIds = plan.ToAdd.Select(a => a.GrantTypeId).Distinct().Where(id => !heldTypeIds.Contains(id)).ToList();
            var mismatchedIds = plan.ToAdd.Select(a => a.GrantTypeId).Distinct().Where(id => heldTypeIds.Contains(id)).ToList();
            var removedIds = plan.ToRemove.Select(r => r.GrantTypeId).Distinct().ToList();
            var flagIds = plan.ToUpdate.Select(x => x.GrantTypeId).Distinct().ToList();

            if (missingIds.Count > 0)
            {
                report.UsersWithMissingGrants++;
                report.TotalMissingGrantRows += missingIds.Count;
            }
            if (mismatchedIds.Count > 0)
            {
                report.UsersWithScopeMismatch++;
                report.TotalScopeMismatchRows += mismatchedIds.Count;
            }
            if (plan.ToRemove.Count > 0)
            {
                report.UsersWithRowsToRemove++;
                report.TotalRowsToRemove += plan.ToRemove.Count;
            }
            if (plan.ToUpdate.Count > 0)
            {
                report.UsersWithFlagChanges++;
                report.TotalFlagChanges += plan.ToUpdate.Count;
            }

            report.Entries.Add(new BackfillReportEntry
            {
                UserId = u.Id,
                Email = u.Email,
                DisplayName = u.DisplayName ?? string.Empty,
                RoleTemplateId = tId,
                RoleTemplateKey = templateKeys.GetValueOrDefault(tId, string.Empty),
                MissingGrantCount = missingIds.Count,
                MissingGrantKeys = missingIds.Select(KeyOf).OrderBy(k => k).ToList(),
                ScopeMismatchCount = mismatchedIds.Count,
                ScopeMismatchGrantKeys = mismatchedIds.Select(KeyOf).OrderBy(k => k).ToList(),
                RowsToRemoveCount = plan.ToRemove.Count,
                RowsToRemoveGrantKeys = removedIds.Select(KeyOf).OrderBy(k => k).ToList(),
                FlagChangeCount = plan.ToUpdate.Count,
                FlagChangeGrantKeys = flagIds.Select(KeyOf).OrderBy(k => k).ToList(),
            });
        }

        return report;
    }

    public async Task<SurplusReport> PreviewSurplusAsync(int? roleTemplateId = null)
    {
        var report = new SurplusReport();
        var users = await LoadEligibleUsersAsync(roleTemplateId);
        report.UsersScanned = users.Count;

        // Build template -> distinct AutoGrant GrantTypeId set (same dedup approach as PreviewAsync).
        var templateIds = users.Where(u => u.RoleTemplateId.HasValue)
                               .Select(u => u.RoleTemplateId!.Value).Distinct().ToList();
        var rawTemplateGrants = await _db.RoleTemplateGrants
            .Where(rtg => templateIds.Contains(rtg.RoleTemplateId))
            .Select(rtg => new { rtg.RoleTemplateId, rtg.GrantTypeId })
            .ToListAsync();
        var templateGrants = rawTemplateGrants
            .GroupBy(x => x.RoleTemplateId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.GrantTypeId).Distinct().ToHashSet());

        var templateKeys = await _db.RoleTemplates
            .Where(rt => templateIds.Contains(rt.Id))
            .ToDictionaryAsync(rt => rt.Id, rt => rt.Key);

        var grantKeyMap = await _db.GrantTypes
            .ToDictionaryAsync(gt => gt.Id, gt => gt.Key);

        foreach (var u in users)
        {
            var tId = u.RoleTemplateId!.Value;
            if (!templateGrants.TryGetValue(tId, out var templateSet)) continue;

            // Only auto-grants are candidates for "surplus" — manual admin grants (IsAutoGrant=false) are intentional.
            var userAutoGrantTypeIds = await _db.Grants
                .IgnoreQueryFilters()
                .Where(g => g.UserId == u.Id && g.IsAutoGrant)
                .Select(g => g.GrantTypeId)
                .Distinct()
                .ToListAsync();

            var surplusIds = userAutoGrantTypeIds.Where(id => !templateSet.Contains(id)).ToList();
            if (surplusIds.Count > 0)
            {
                report.UsersWithSurplus++;
                report.TotalSurplusRows += surplusIds.Count;
                report.Entries.Add(new SurplusReportEntry
                {
                    UserId = u.Id,
                    Email = u.Email,
                    DisplayName = u.DisplayName ?? string.Empty,
                    RoleTemplateId = tId,
                    RoleTemplateKey = templateKeys.GetValueOrDefault(tId, string.Empty),
                    SurplusGrantCount = surplusIds.Count,
                    SurplusGrantKeys = surplusIds
                        .Select(id => grantKeyMap.GetValueOrDefault(id, $"#{id}"))
                        .OrderBy(k => k)
                        .ToList(),
                });
            }
        }

        return report;
    }

    public async Task<BackfillResult> ExecuteAsync(int? roleTemplateId, int actingUserId)
    {
        var result = new BackfillResult();
        var users = await LoadEligibleUsersAsync(roleTemplateId);
        result.UsersProcessed = users.Count;

        _logger.LogInformation(
            "AUDIT: Grant back-fill started by actor {ActorId}, template filter {TemplateId}, scanning {Count} users",
            actingUserId, roleTemplateId?.ToString() ?? "ALL", users.Count);

        foreach (var u in users)
        {
            try
            {
                var roleScope = await BuildRoleScopeAsync(u);

                // Plan once, write exactly that, and report exactly that. A re-scope removes one row and adds another, so
                // a row COUNT (after minus before) reported a real change as zero; the plan lists each kind of change.
                var plan = await _grantService.PlanAutoGrantsAsync(u.Id, u.RoleTemplateId!.Value, roleScope);
                await _grantService.ApplyPlanAsync(u.Id, plan);

                if (!plan.IsEmpty)
                {
                    result.UsersUpdated++;
                    result.TotalGrantsInserted += plan.ToAdd.Count;
                    result.TotalGrantsRemoved += plan.ToRemove.Count;
                    result.TotalGrantsUpdated += plan.ToUpdate.Count;
                }
            }
            catch (Exception ex)
            {
                result.UsersFailed++;
                result.Errors.Add($"User {u.Id} ({u.Email}): {ex.Message}");
                _logger.LogError(ex, "Back-fill failed for user {UserId}", u.Id);
            }
        }

        _logger.LogInformation(
            "AUDIT: Grant back-fill finished. Processed={Processed}, Updated={Updated}, GrantsInserted={Grants}, GrantsRemoved={Removed}, Failed={Failed}",
            result.UsersProcessed, result.UsersUpdated, result.TotalGrantsInserted, result.TotalGrantsRemoved, result.UsersFailed);

        return result;
    }

    /// <summary>The user's full hierarchy scope — the raw material a template's ScopeMode is applied
    /// to. Shared by Execute and Preview so the dry run judges the same scope Execute would write.</summary>
    private async Task<GrantScope> BuildRoleScopeAsync(Models.AppUser u)
    {
        var hierarchyContext = await _hierarchyService.GetUserHierarchyContextAsync(u.Id);
        return new GrantScope(
            ProjectId: hierarchyContext?.Path.Project?.Id,
            AreaId: hierarchyContext?.Path.Area?.Id,
            MoleculeId: hierarchyContext?.Path.Molecule?.Id,
            DepartmentId: u.DepartmentId,
            CompanyId: u.CompanyId,
            JobTypeId: hierarchyContext?.JobType?.Id
        );
    }

    private async Task<List<Models.AppUser>> LoadEligibleUsersAsync(int? roleTemplateId)
    {
        var query = _db.Users.IgnoreQueryFilters()
            .Where(u => u.IsActive && u.RoleTemplateId.HasValue);

        if (roleTemplateId.HasValue)
        {
            query = query.Where(u => u.RoleTemplateId == roleTemplateId.Value);
        }

        return await query.ToListAsync();
    }
}
