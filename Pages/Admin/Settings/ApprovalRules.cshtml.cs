using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Globalization;
using System.Security.Claims;

namespace ShiftManager.Pages.Admin.Settings;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:SystemConfiguration policy;
// a rule is CREATED under the CompanyId from the user's claims; Update and Delete find a rule by its id and work across desks, which is
// allowed because SystemConfiguration is a system-scope grant (the audit rows of those two are filed under the rule's own desk);
// orphaned rule detection is company-scoped
[Authorize(Policy = "Grant:SystemConfiguration")]
public class ApprovalRulesModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly IVacationApprovalService _vacationApprovalService;
    private readonly ILogger<ApprovalRulesModel> _logger;
    private readonly IJobTypeService _jobTypeService;
    private readonly IAuditLogService? _auditLog;

    public ApprovalRulesModel(
        IStringLocalizer<SharedResources> localizer,
        AppDbContext db,
        IVacationApprovalService vacationApprovalService,
        ILogger<ApprovalRulesModel> logger,
        IJobTypeService jobTypeService,
        IAuditLogService? auditLog = null) : base(localizer)
    {
        _db = db;
        _vacationApprovalService = vacationApprovalService;
        _logger = logger;
        _jobTypeService = jobTypeService;
        _auditLog = auditLog;
    }

    /// <summary>
    /// D27: the audit name of a rule. A rule has no name of its own, so it is described by what it covers: "approval rule for all job types"
    /// or "approval rule for job type {name}" (the job type's display name; "#{id}" when it no longer exists). Never free text.
    /// </summary>
    private async Task<string> RuleNameAsync(int? jobTypeId)
    {
        if (jobTypeId is not { } id)
            return "approval rule for all job types";
        var jobType = await _jobTypeService.GetJobTypeAsync(id);
        var name = jobType?.DisplayName;
        return string.IsNullOrWhiteSpace(name)
            ? string.Create(CultureInfo.InvariantCulture, $"approval rule for job type #{id}")
            : $"approval rule for job type {name.Trim()}";
    }

    /// <summary>
    /// D27: a rule as stored before an update or delete, read without the tenant filter and without tracking. The service changes the
    /// tracked entity, so the values must be read first; and the rule's own desk (which may differ from the caller's CompanyId claim,
    /// because the service acts on any rule by id) is what the audit row is filed under.
    /// </summary>
    private async Task<VacationApprovalRule?> StoredRuleAsync(int ruleId)
    {
        // SECURITY-AUDITED: SAFE - read-only and untracked, scoped by the rule's id; used only to name the audit row and to file it under the
        // rule's own desk. Nothing read here is returned to the caller.
        return await _db.VacationApprovalRules.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(r => r.Id == ruleId);
    }

    public List<VacationApprovalRule> Rules { get; set; } = new();
    public List<OrphanedApprovalRuleInfo> OrphanedRules { get; set; } = new();
    public List<JobTypeOption> AvailableJobTypes { get; set; } = new();
    public List<UserOption> AvailableApprovers { get; set; } = new();

    [BindProperty]
    public RuleForm Form { get; set; } = new();

    public record JobTypeOption(int Id, string Name);
    public record UserOption(int Id, string DisplayName);

    public async Task OnGetAsync()
    {
        var companyId = GetCompanyId();
        if (companyId == null) return;

        await LoadDataAsync(companyId.Value);
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        var companyId = GetCompanyId();
        if (companyId == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_NotAuthenticated"].Value;
            return RedirectToPage();
        }

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
        {
            TempData["ErrorMessage"] = _localizer["Error_NotAuthenticated"].Value;
            return RedirectToPage();
        }

        var rule = new VacationApprovalRule
        {
            CompanyId = companyId.Value,
            JobTypeId = Form.JobTypeId > 0 ? Form.JobTypeId : null,
            ApproverUserId = Form.ApproverUserId > 0 ? Form.ApproverUserId : null,
            ApproverGrantKey = string.IsNullOrWhiteSpace(Form.ApproverGrantKey) ? "ApproveVacations" : Form.ApproverGrantKey,
            MaxAutoApproveDays = Form.MaxAutoApproveDays,
            RequiresSecondApproval = Form.RequiresSecondApproval,
            ExtendedLeaveDaysThreshold = Form.ExtendedLeaveDaysThreshold,
            SecondApproverGrantKey = string.IsNullOrWhiteSpace(Form.SecondApproverGrantKey) ? null : Form.SecondApproverGrantKey,
            Priority = Form.Priority,
            IsActive = true,
            CreatedBy = userId
        };

        var created = await _vacationApprovalService.CreateRuleAsync(rule);

        // D27: one row naming the rule, filed under the rule's own desk (the page acts on the CompanyId claim, not the tenant resolver).
        await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
            "ApprovalRuleCreated", "VacationApprovalRule", created.Id,
            $"Created {AuditText.Entity(created.Id, await RuleNameAsync(created.JobTypeId))}",
            CompanyId: created.CompanyId > 0 ? created.CompanyId : null));

        _logger.LogInformation("Approval rule {RuleId} created by user {UserId} for company {CompanyId}", rule.Id, userId, companyId.Value);
        TempData["SuccessMessage"] = _localizer["Success_RuleCreated"].Value;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUpdateAsync()
    {
        var companyId = GetCompanyId();
        if (companyId == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_NotAuthenticated"].Value;
            return RedirectToPage();
        }

        if (Form.Id <= 0)
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidRule"].Value;
            return RedirectToPage();
        }

        var rule = new VacationApprovalRule
        {
            Id = Form.Id,
            CompanyId = companyId.Value,
            JobTypeId = Form.JobTypeId > 0 ? Form.JobTypeId : null,
            ApproverUserId = Form.ApproverUserId > 0 ? Form.ApproverUserId : null,
            ApproverGrantKey = string.IsNullOrWhiteSpace(Form.ApproverGrantKey) ? "ApproveVacations" : Form.ApproverGrantKey,
            MaxAutoApproveDays = Form.MaxAutoApproveDays,
            RequiresSecondApproval = Form.RequiresSecondApproval,
            ExtendedLeaveDaysThreshold = Form.ExtendedLeaveDaysThreshold,
            SecondApproverGrantKey = string.IsNullOrWhiteSpace(Form.SecondApproverGrantKey) ? null : Form.SecondApproverGrantKey,
            Priority = Form.Priority,
            IsActive = Form.IsActive
        };

        var before = await StoredRuleAsync(Form.Id);

        var success = await _vacationApprovalService.UpdateRuleAsync(rule);
        if (success)
        {
            // D27: one row naming the rule and which of its settings changed (never the values), filed under the rule's own desk.
            if (before != null)
            {
                var changed = new List<string>();
                if (before.JobTypeId != rule.JobTypeId)
                    changed.Add("JobType");
                if (before.ApproverUserId != rule.ApproverUserId)
                    changed.Add("Approver");
                if (!string.Equals(before.ApproverGrantKey, rule.ApproverGrantKey, StringComparison.Ordinal))
                    changed.Add("ApproverGrant");
                if (before.MaxAutoApproveDays != rule.MaxAutoApproveDays)
                    changed.Add("MaxAutoApproveDays");
                if (before.RequiresSecondApproval != rule.RequiresSecondApproval)
                    changed.Add("RequiresSecondApproval");
                if (before.ExtendedLeaveDaysThreshold != rule.ExtendedLeaveDaysThreshold)
                    changed.Add("ExtendedLeaveDaysThreshold");
                if (!string.Equals(before.SecondApproverGrantKey, rule.SecondApproverGrantKey, StringComparison.Ordinal))
                    changed.Add("SecondApproverGrant");
                if (before.Priority != rule.Priority)
                    changed.Add("Priority");
                if (before.IsActive != rule.IsActive)
                    changed.Add("Active");
                await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                    "ApprovalRuleUpdated", "VacationApprovalRule", before.Id,
                    $"Updated {AuditText.Entity(before.Id, await RuleNameAsync(rule.JobTypeId))}"
                    + (changed.Count > 0 ? $" (changed: {string.Join(", ", changed)})" : string.Empty),
                    CompanyId: before.CompanyId > 0 ? before.CompanyId : null));
            }

            TempData["SuccessMessage"] = _localizer["Success_RuleUpdated"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_RuleNotFound"].Value;
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int ruleId)
    {
        var companyId = GetCompanyId();
        if (companyId == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_NotAuthenticated"].Value;
            return RedirectToPage();
        }

        var doomed = await StoredRuleAsync(ruleId);

        var success = await _vacationApprovalService.DeleteRuleAsync(ruleId);
        if (success)
        {
            // D27: one row naming the rule, filed under the rule's own desk.
            if (doomed != null)
            {
                await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                    "ApprovalRuleDeleted", "VacationApprovalRule", doomed.Id,
                    $"Deleted {AuditText.Entity(doomed.Id, await RuleNameAsync(doomed.JobTypeId))}",
                    CompanyId: doomed.CompanyId > 0 ? doomed.CompanyId : null));
            }

            TempData["SuccessMessage"] = _localizer["Success_RuleDeleted"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_RuleNotFound"].Value;
        }

        return RedirectToPage();
    }

    private int? GetCompanyId()
    {
        var companyIdClaim = User.FindFirst("CompanyId")?.Value;
        if (int.TryParse(companyIdClaim, out var companyId))
            return companyId;

        Error = _localizer["Error_NotAuthenticated"];
        return null;
    }

    private async Task LoadDataAsync(int companyId)
    {
        Rules = await _vacationApprovalService.GetRulesForCompanyAsync(companyId);
        OrphanedRules = await _vacationApprovalService.DetectOrphanedRulesAsync(companyId);

        // SECURITY-AUDITED: SAFE — service uses IgnoreQueryFilters internally;
        // only used for dropdown display, scoped to active job types only
        var allJobTypes = await _jobTypeService.GetAllJobTypesAsync();
        AvailableJobTypes = allJobTypes
            .Select(jt => new JobTypeOption(jt.Id, jt.DisplayName))
            .ToList();

        // Load potential approvers (active managers, directors, owners in the company)
        AvailableApprovers = await _db.Users
            .Where(u => u.CompanyId == companyId && u.IsActive &&
                       (u.Role == Models.Support.UserRole.Manager ||
                        u.Role == Models.Support.UserRole.Director ||
                        u.Role == Models.Support.UserRole.Owner))
            .OrderBy(u => u.DisplayName)
            .Select(u => new UserOption(u.Id, u.DisplayName))
            .ToListAsync();
    }

    public class RuleForm
    {
        public int Id { get; set; }
        public int? JobTypeId { get; set; }
        public int? ApproverUserId { get; set; }
        public string ApproverGrantKey { get; set; } = "ApproveVacations";
        public int MaxAutoApproveDays { get; set; }
        public bool RequiresSecondApproval { get; set; }
        public int ExtendedLeaveDaysThreshold { get; set; } = 5;
        public string? SecondApproverGrantKey { get; set; }
        public int Priority { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
