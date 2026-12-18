using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Globalization;
using System.Security.Claims;

namespace ShiftManager.Pages.Owner;

/// <summary>
/// Master Programs - Manage collections of Programs (complete weekly schedules).
/// A MasterProgram is a convenience wrapper for applying multiple Programs at once.
/// Migrated to OperationResult-based service calls; structured errors flow through
/// the query-string success/error pattern that the existing view consumes.
/// </summary>
[Authorize(Policy = "Grant:ManagerHomeAccess")]
public class MasterProgramsModel : PageModel
{
    private readonly IMasterProgramService _masterProgramService;
    private readonly IShiftProgramService _programService;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<MasterProgramsModel> _logger;
    private readonly ITenantResolver _tenantResolver;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly IGrantService _grantService;

    public MasterProgramsModel(
        IMasterProgramService masterProgramService,
        IShiftProgramService programService,
        IAuditLogService auditLogService,
        ILogger<MasterProgramsModel> logger,
        ITenantResolver tenantResolver,
        IStringLocalizer<SharedResources> localizer,
        IGrantService grantService)
    {
        _masterProgramService = masterProgramService;
        _programService = programService;
        _auditLogService = auditLogService;
        _logger = logger;
        _tenantResolver = tenantResolver;
        _localizer = localizer;
        _grantService = grantService;
    }

    // F8 SECURITY: master programs manage the same domain as Programs; enforce the dedicated
    // program grants per-handler (the class gate ManagerHomeAccess is too broad).
    private async Task<bool> HasProgramGrantAsync(int userId, int companyId, string grantKey)
        => userId > 0 && await _grantService.HasGrantWithScopeAsync(userId, grantKey, companyId: companyId);

    public List<MasterProgram> MasterPrograms { get; set; } = new();
    public List<ShiftProgram> AvailablePrograms { get; set; } = new();
    public string? Success { get; set; }
    public string? Error { get; set; }

    [BindProperty] public int? EditMasterProgramId { get; set; }
    [BindProperty] public string MasterProgramName { get; set; } = string.Empty;
    [BindProperty] public string? MasterProgramDescription { get; set; }
    [BindProperty] public List<int> SelectedProgramIds { get; set; } = new();

    [BindProperty] public int GenerateMasterProgramId { get; set; }
    [BindProperty] public DateOnly GenerateStartDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    [BindProperty] public DateOnly GenerateEndDate { get; set; } = DateOnly.FromDateTime(DateTime.Today.AddDays(30));
    [BindProperty] public bool OverwriteExisting { get; set; } = false;

    public async Task OnGetAsync(string? success = null, string? error = null)
    {
        Success = success;
        Error = error;

        var companyId = _tenantResolver.GetCurrentTenantId();

        MasterPrograms = await _masterProgramService.GetCompanyMasterProgramsAsync(companyId, includeInactive: false);
        AvailablePrograms = await _programService.GetCompanyProgramsAsync(companyId, includeInactive: false);
    }

    public async Task<IActionResult> OnPostCreateMasterProgramAsync()
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

        if (!await HasProgramGrantAsync(userId, companyId, "CreateShiftPrograms")) return Forbid();

        var result = await _masterProgramService.CreateMasterProgramAsync(
            companyId,
            MasterProgramName,
            MasterProgramDescription,
            SelectedProgramIds,
            userId);

        if (!result.Success)
        {
            return RedirectToPage(new { error = result.ErrorMessage });
        }

        // D27: one row naming the master program and how many programs it holds (after the service call succeeded).
        var created = result.Value!;
        var programCount = SelectedProgramIds.Distinct().Count();
        await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
            "MasterProgramCreated", "MasterProgram", created.Id,
            string.Create(CultureInfo.InvariantCulture,
                $"Created master program {AuditText.Entity(created.Id, created.Name)} with {programCount} {(programCount == 1 ? "program" : "programs")}")));

        _logger.LogInformation(
            "Created MasterProgram {MasterProgramId} '{Name}' for Company {CompanyId}",
            created.Id, MasterProgramName, companyId);

        return RedirectToPage(new { success = $"Master program '{MasterProgramName}' created successfully" });
    }

    public async Task<IActionResult> OnPostUpdateMasterProgramAsync()
    {
        if (!EditMasterProgramId.HasValue)
        {
            return RedirectToPage(new { error = "Master program ID is required" });
        }

        var companyId = _tenantResolver.GetCurrentTenantId();
        var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

        if (!await HasProgramGrantAsync(userId, companyId, "EditShiftPrograms")) return Forbid();

        // D27: the master program must belong to the viewed desk (defence in depth: the desk filter already hides another desk's master
        // program; this keeps the handler safe if the read ever bypasses it), and its current values are read BEFORE the update (the service
        // changes this same tracked entity) so the row can say what changed.
        var before = await _masterProgramService.GetMasterProgramAsync(EditMasterProgramId.Value);
        if (before == null || before.CompanyId != companyId)
        {
            return RedirectToPage(new { error = _localizer["Error_MasterProgramService_NotFound"].Value });
        }
        var oldName = before.Name;
        var oldDescription = before.Description ?? string.Empty;
        var oldProgramIds = before.Items.Select(i => i.ProgramId).OrderBy(i => i).ToList();

        var result = await _masterProgramService.UpdateMasterProgramAsync(
            EditMasterProgramId.Value,
            MasterProgramName,
            MasterProgramDescription,
            SelectedProgramIds,
            userId);

        if (!result.Success)
        {
            return RedirectToPage(new { error = result.ErrorMessage });
        }

        var changed = new List<string>();
        if (!string.Equals(oldName, MasterProgramName, StringComparison.Ordinal))
            changed.Add("Name");
        if (!string.Equals(oldDescription, MasterProgramDescription ?? string.Empty, StringComparison.Ordinal))
            changed.Add("Description");
        if (!oldProgramIds.SequenceEqual(SelectedProgramIds.Distinct().OrderBy(i => i)))
            changed.Add("Programs");

        // D27: one row naming the master program and which of its settings changed (never the description text).
        await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
            "MasterProgramUpdated", "MasterProgram", before.Id,
            $"Updated master program {AuditText.Entity(before.Id, MasterProgramName)}"
            + (changed.Count > 0 ? $" (changed: {string.Join(", ", changed)})" : string.Empty)));

        _logger.LogInformation(
            "Updated MasterProgram {MasterProgramId} for Company {CompanyId}",
            EditMasterProgramId.Value, companyId);

        return RedirectToPage(new { success = $"Master program '{MasterProgramName}' updated successfully" });
    }

    public async Task<IActionResult> OnPostDeleteMasterProgramAsync(int masterProgramId)
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

        if (!await HasProgramGrantAsync(userId, companyId, "DeleteShiftPrograms")) return Forbid();

        var masterProgram = await _masterProgramService.GetMasterProgramAsync(masterProgramId);

        // D27: a master program of another desk is "not found" here (defence in depth: the desk filter already hides it; this keeps the
        // handler safe if the read ever bypasses it).
        if (masterProgram == null || masterProgram.CompanyId != companyId)
        {
            return RedirectToPage(new { error = _localizer["Error_MasterProgramService_NotFound"].Value });
        }

        var masterProgramName = masterProgram.Name;
        var result = await _masterProgramService.DeleteMasterProgramAsync(masterProgramId, userId);

        if (!result.Success)
        {
            return RedirectToPage(new { error = result.ErrorMessage });
        }

        // D27: one row naming the master program.
        await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
            "MasterProgramDeleted", "MasterProgram", masterProgramId,
            $"Deleted master program {AuditText.Entity(masterProgramId, masterProgramName)}"));

        _logger.LogInformation(
            "Deleted MasterProgram {MasterProgramId} for Company {CompanyId}",
            masterProgramId, companyId);

        return RedirectToPage(new { success = $"Master program '{masterProgram.Name}' deleted" });
    }

    public async Task<IActionResult> OnPostGenerateFromMasterAsync()
    {
        var companyId = _tenantResolver.GetCurrentTenantId();
        var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

        if (!await HasProgramGrantAsync(userId, companyId, "EditShiftPrograms")) return Forbid();

        if (GenerateEndDate < GenerateStartDate)
        {
            return RedirectToPage(new { error = _localizer["Error_MasterProgramService_DateRangeInvalid"].Value });
        }

        var daysDiff = GenerateEndDate.DayNumber - GenerateStartDate.DayNumber;
        if (daysDiff > 365)
        {
            return RedirectToPage(new { error = _localizer["Error_MasterProgramService_DateRangeTooLarge"].Value });
        }

        // D27: generate only from a master program of the viewed desk (defence in depth: the desk filter already hides another desk's
        // master program; this keeps the handler safe if the read ever bypasses it).
        var master = await _masterProgramService.GetMasterProgramAsync(GenerateMasterProgramId);
        if (master == null || master.CompanyId != companyId)
        {
            return RedirectToPage(new { error = _localizer["Error_MasterProgramService_NotFound"].Value });
        }

        var result = await _masterProgramService.GenerateFromMasterProgramAsync(
            GenerateMasterProgramId,
            GenerateStartDate,
            GenerateEndDate,
            OverwriteExisting);

        if (!result.Success)
        {
            return RedirectToPage(new { error = result.ErrorMessage });
        }

        var totalCount = result.Value!.Values.Sum(list => list.Count);

        // D27: ONE row for the whole run (not one per generated shift or per program), only when something was generated.
        if (totalCount > 0)
        {
            await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
                "MasterProgramGenerated", "MasterProgram", master.Id,
                string.Create(CultureInfo.InvariantCulture,
                    $"Generated {totalCount} shift instances from master program {AuditText.Entity(master.Id, master.Name)} ({result.Value.Count} {(result.Value.Count == 1 ? "program" : "programs")}) for {GenerateStartDate:yyyy-MM-dd}..{GenerateEndDate:yyyy-MM-dd}")));
        }

        _logger.LogInformation(
            "Generated {Count} total instances from MasterProgram {MasterProgramId} for Company {CompanyId} ({Issues} per-program issues)",
            totalCount, GenerateMasterProgramId, companyId, result.Issues.Count);

        var successMsg = $"Generated {totalCount} shift instances from {result.Value.Count} programs ({GenerateStartDate:yyyy-MM-dd} to {GenerateEndDate:yyyy-MM-dd})";
        if (result.Issues.Count > 0)
        {
            successMsg += $" - {result.Issues.Count} program(s) failed; check the logs for details";
        }

        return RedirectToPage(new { success = successMsg });
    }
}
