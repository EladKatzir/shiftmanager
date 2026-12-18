using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;

namespace ShiftManager.Pages.Owner;

/// <summary>
/// Programs - Manage weekly schedule templates (Programs) and generate shift instances.
/// Programs define WHEN a specific shift type runs each week.
/// ✅ P1-2: Expanded access from Owner-only to Manager+Director+Owner
/// </summary>
[Authorize(Policy = "Grant:ManagerHomeAccess")]
public class ProgramsModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IShiftProgramService _programService;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<ProgramsModel> _logger;
    private readonly ITenantResolver _tenantResolver;
    private readonly IGrantService _grantService;

    public ProgramsModel(
        AppDbContext db,
        IShiftProgramService programService,
        IAuditLogService auditLogService,
        ILogger<ProgramsModel> logger,
        ITenantResolver tenantResolver,
        IGrantService grantService)
    {
        _db = db;
        _programService = programService;
        _auditLogService = auditLogService;
        _logger = logger;
        _tenantResolver = tenantResolver;
        _grantService = grantService;
    }

    // F8 SECURITY: the class gate (ManagerHomeAccess) is broad. Program mutations have dedicated
    // grants (CreateShiftPrograms/EditShiftPrograms/DeleteShiftPrograms) scoped to the company —
    // which cascades to molecule/area when the manager's grant is scoped higher. Enforce per-handler.
    private async Task<bool> HasProgramGrantAsync(int userId, int companyId, string grantKey)
        => userId > 0 && await _grantService.HasGrantWithScopeAsync(userId, grantKey, companyId: companyId);

    public List<ShiftProgram> Programs { get; set; } = new();
    public List<ShiftType> ShiftTypes { get; set; } = new();
    public string? Success { get; set; }
    public string? Error { get; set; }

    // Create/Edit Program form
    [BindProperty] public int? EditProgramId { get; set; }
    [BindProperty] public int ShiftTypeId { get; set; }
    [BindProperty] public string ProgramName { get; set; } = string.Empty;
    [BindProperty] public int DefaultStaffing { get; set; } = 1;
    [BindProperty] public List<DayOfWeek> SelectedDays { get; set; } = new();
    [BindProperty] public string PerDayStaffingJson { get; set; } = "{}";

    // Generate instances form
    [BindProperty] public int GenerateProgramId { get; set; }
    [BindProperty] public DateOnly GenerateStartDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    [BindProperty] public DateOnly GenerateEndDate { get; set; } = DateOnly.FromDateTime(DateTime.Today.AddDays(30));
    [BindProperty] public bool OverwriteExisting { get; set; } = false;

    public async Task OnGetAsync(string? success = null, string? error = null)
    {
        Success = success;
        Error = error;

        var companyId = _tenantResolver.GetCurrentTenantId();

        Programs = await _programService.GetCompanyProgramsAsync(companyId, includeInactive: false);

        // Load shift types by molecule (shift types are molecule-scoped now)
        var moleculeId = await _db.Companies.Where(c => c.Id == companyId).Select(c => c.MoleculeId).FirstOrDefaultAsync();
        var allShiftTypes = moleculeId.HasValue
            ? await _db.ShiftTypes
                .Where(st => st.MoleculeId == moleculeId)
                .ToListAsync()
            : new List<ShiftType>();
        ShiftTypes = allShiftTypes.OrderBy(st => st.SortOrder).ToList();
    }

    /// <summary>
    /// Creates a new Program with weekly mask.
    /// </summary>
    public async Task<IActionResult> OnPostCreateProgramAsync()
    {
        try
        {
            var companyId = _tenantResolver.GetCurrentTenantId();
            var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

            if (!await HasProgramGrantAsync(userId, companyId, "CreateShiftPrograms")) return Forbid();

            // Validate
            if (string.IsNullOrWhiteSpace(ProgramName))
            {
                return RedirectToPage(new { error = "Program name is required" });
            }

            if (SelectedDays == null || SelectedDays.Count == 0)
            {
                return RedirectToPage(new { error = "At least one day must be selected" });
            }

            if (DefaultStaffing < 1)
            {
                return RedirectToPage(new { error = "Default staffing must be at least 1" });
            }

            // Parse per-day staffing overrides
            var perDayStaffing = new Dictionary<DayOfWeek, int>();
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, int>>(PerDayStaffingJson ?? "{}");
                if (parsed != null)
                {
                    foreach (var kvp in parsed)
                    {
                        if (Enum.TryParse<DayOfWeek>(kvp.Key, out var day))
                        {
                            perDayStaffing[day] = kvp.Value;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore invalid JSON, use defaults
            }

            // Create Program
            var createResult = await _programService.CreateProgramAsync(
                companyId,
                ShiftTypeId,
                ProgramName,
                SelectedDays,
                DefaultStaffing,
                perDayStaffing.Count > 0 ? perDayStaffing : null,
                userId);

            if (!createResult.Success)
            {
                return RedirectToPage(new { error = createResult.ErrorMessage });
            }

            var program = createResult.Value!;

            // D27: one row naming the program (after the service call succeeded; a refused create wrote none above).
            await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
                "ShiftProgramCreated", "ShiftProgram", program.Id,
                $"Created program {AuditText.Entity(program.Id, program.Name)}"));

            _logger.LogInformation(
                "Created Program {ProgramId} '{Name}' for Company {CompanyId}",
                program.Id, ProgramName, companyId);

            return RedirectToPage(new { success = $"Program '{ProgramName}' created successfully" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create Program");
            return RedirectToPage(new { error = "Failed to create program. Please try again." });
        }
    }

    /// <summary>
    /// Updates an existing Program.
    /// </summary>
    public async Task<IActionResult> OnPostUpdateProgramAsync()
    {
        try
        {
            if (!EditProgramId.HasValue)
            {
                return RedirectToPage(new { error = "Program ID is required" });
            }

            var companyId = _tenantResolver.GetCurrentTenantId();
            var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

            if (!await HasProgramGrantAsync(userId, companyId, "EditShiftPrograms")) return Forbid();

            // Validate
            if (string.IsNullOrWhiteSpace(ProgramName))
            {
                return RedirectToPage(new { error = "Program name is required" });
            }

            if (SelectedDays == null || SelectedDays.Count == 0)
            {
                return RedirectToPage(new { error = "At least one day must be selected" });
            }

            // Parse per-day staffing
            var perDayStaffing = new Dictionary<DayOfWeek, int>();
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, int>>(PerDayStaffingJson ?? "{}");
                if (parsed != null)
                {
                    foreach (var kvp in parsed)
                    {
                        if (Enum.TryParse<DayOfWeek>(kvp.Key, out var day))
                        {
                            perDayStaffing[day] = kvp.Value;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore
            }

            // D27: the program must belong to the viewed desk (defence in depth: the desk filter already hides another desk's program; this
            // keeps the handler safe if the read ever bypasses it), and its current values are read BEFORE the update (the service changes
            // this same tracked entity) so the row can say what changed.
            var before = await _programService.GetProgramAsync(EditProgramId.Value);
            if (before == null || before.CompanyId != companyId)
            {
                return RedirectToPage(new { error = "Program not found" });
            }
            var oldName = before.Name;
            var oldDefaultStaffing = before.DefaultStaffingRequired;
            var oldDays = before.ProgramDays.Select(d => d.DayOfWeek).OrderBy(d => d).ToList();
            var oldPerDay = before.ProgramDays.Where(d => d.StaffingRequired.HasValue)
                .OrderBy(d => d.DayOfWeek).Select(d => (d.DayOfWeek, d.StaffingRequired!.Value)).ToList();

            // Update Program
            var updateResult = await _programService.UpdateProgramAsync(
                EditProgramId.Value,
                ProgramName,
                SelectedDays,
                DefaultStaffing,
                perDayStaffing.Count > 0 ? perDayStaffing : null,
                userId);

            if (!updateResult.Success)
            {
                return RedirectToPage(new { error = updateResult.ErrorMessage });
            }

            var changed = new List<string>();
            if (!string.Equals(oldName, ProgramName, StringComparison.Ordinal))
                changed.Add("Name");
            if (!oldDays.SequenceEqual(SelectedDays.Distinct().OrderBy(d => d)))
                changed.Add("Days");
            if (oldDefaultStaffing != DefaultStaffing)
                changed.Add("DefaultStaffing");
            var newPerDay = perDayStaffing.Where(kv => SelectedDays.Contains(kv.Key))
                .OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)).ToList();
            if (!oldPerDay.SequenceEqual(newPerDay))
                changed.Add("PerDayStaffing");

            // D27: one row naming the program and which of its settings changed (never the values).
            await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
                "ShiftProgramUpdated", "ShiftProgram", before.Id,
                $"Updated program {AuditText.Entity(before.Id, ProgramName)}"
                + (changed.Count > 0 ? $" (changed: {string.Join(", ", changed)})" : string.Empty)));

            _logger.LogInformation(
                "Updated Program {ProgramId} for Company {CompanyId}",
                EditProgramId.Value, companyId);

            return RedirectToPage(new { success = $"Program '{ProgramName}' updated successfully" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update Program");
            return RedirectToPage(new { error = "Failed to update program. Please try again." });
        }
    }

    /// <summary>
    /// Deletes a Program (soft delete).
    /// </summary>
    public async Task<IActionResult> OnPostDeleteProgramAsync(int programId)
    {
        try
        {
            var companyId = _tenantResolver.GetCurrentTenantId();
            var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

            if (!await HasProgramGrantAsync(userId, companyId, "DeleteShiftPrograms")) return Forbid();

            var program = await _programService.GetProgramAsync(programId);

            // D27: a program of another desk is "not found" here (defence in depth: the desk filter already hides it; this keeps the handler
            // safe if the read ever bypasses it).
            if (program == null || program.CompanyId != companyId)
            {
                return RedirectToPage(new { error = "Program not found" });
            }

            var programName = program.Name;
            var deleteResult = await _programService.DeleteProgramAsync(programId, userId);
            if (!deleteResult.Success)
            {
                return RedirectToPage(new { error = deleteResult.ErrorMessage });
            }

            // D27: one row naming the program.
            await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
                "ShiftProgramDeleted", "ShiftProgram", programId,
                $"Deleted program {AuditText.Entity(programId, programName)}"));

            _logger.LogInformation(
                "Deleted Program {ProgramId} for Company {CompanyId}",
                programId, companyId);

            return RedirectToPage(new { success = $"Program '{program.Name}' deleted" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete Program");
            return RedirectToPage(new { error = "Failed to delete program. Please try again." });
        }
    }

    /// <summary>
    /// Generates ShiftInstances from a Program.
    /// </summary>
    public async Task<IActionResult> OnPostGenerateInstancesAsync()
    {
        try
        {
            var companyId = _tenantResolver.GetCurrentTenantId();
            var userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid) ? uid : 0;

            if (!await HasProgramGrantAsync(userId, companyId, "EditShiftPrograms")) return Forbid();

            // Validate date range
            if (GenerateEndDate < GenerateStartDate)
            {
                return RedirectToPage(new { error = "End date must be after start date" });
            }

            var daysDiff = GenerateEndDate.DayNumber - GenerateStartDate.DayNumber;
            if (daysDiff > 365)
            {
                return RedirectToPage(new { error = "Date range cannot exceed 1 year" });
            }

            // D27: generate only from a program of the viewed desk (defence in depth: the desk filter already hides another desk's program;
            // this keeps the handler safe if the read ever bypasses it).
            var program = await _programService.GetProgramAsync(GenerateProgramId);
            if (program == null || program.CompanyId != companyId)
            {
                return RedirectToPage(new { error = "Program not found" });
            }

            // Generate instances
            var applyResult = await _programService.ApplyProgramToDateRangeAsync(
                GenerateProgramId,
                GenerateStartDate,
                GenerateEndDate,
                OverwriteExisting);

            if (!applyResult.Success)
            {
                return RedirectToPage(new { error = applyResult.ErrorMessage });
            }

            var count = applyResult.Value;

            // D27: ONE row for the whole run (not one per generated shift), only when something was generated.
            if (count > 0)
            {
                await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry(
                    "ShiftProgramGenerated", "ShiftProgram", program.Id,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Generated {count} shift instances from program {AuditText.Entity(program.Id, program.Name)} for {GenerateStartDate:yyyy-MM-dd}..{GenerateEndDate:yyyy-MM-dd}")));
            }

            _logger.LogInformation(
                "Generated {Count} instances from Program {ProgramId} for Company {CompanyId}",
                count, GenerateProgramId, companyId);

            return RedirectToPage(new
            {
                success = $"Generated {count} shift instances from {GenerateStartDate:yyyy-MM-dd} to {GenerateEndDate:yyyy-MM-dd}"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate instances");
            return RedirectToPage(new { error = "Failed to generate instances. Please try again." });
        }
    }
}
