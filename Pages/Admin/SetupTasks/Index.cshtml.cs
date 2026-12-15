using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using System.Security.Claims;

namespace ShiftManager.Pages.Admin.SetupTasks;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:SystemConfiguration policy;
// molecule list and setup task tracking are system-wide administrative data
[Authorize(Policy = "Grant:SystemConfiguration")]
public class IndexModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly ISetupTaskService _setupTaskService;
    private readonly ILogger<IndexModel> _logger;
    private readonly IFeatureFlagService _featureFlagService;
    private readonly IAuditLogService? _auditLogService;

    public IndexModel(
        IStringLocalizer<SharedResources> localizer,
        AppDbContext db,
        ISetupTaskService setupTaskService,
        ILogger<IndexModel> logger,
        IFeatureFlagService featureFlagService,
        IAuditLogService? auditLogService = null) : base(localizer)
    {
        _auditLogService = auditLogService;
        _db = db;
        _setupTaskService = setupTaskService;
        _logger = logger;
        _featureFlagService = featureFlagService;
    }

    public List<SetupTaskDto> PendingTasks { get; set; } = new();
    public List<SetupTaskDto> AllTasks { get; set; } = new();
    public List<SetupProgressDto> MoleculeProgress { get; set; } = new();
    public List<MoleculeOption> AvailableMolecules { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public int? FilterMoleculeId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string ViewMode { get; set; } = "pending"; // "pending", "all", "progress"

    public int CurrentUserId { get; private set; }

    public record MoleculeOption(int Id, string Name);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.SetupTasksEnabled))
            return NotFound();

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
        {
            Error = _localizer["Error_NotAuthenticated"];
            return Page();
        }
        CurrentUserId = userId;

        // Load available molecules for filter
        AvailableMolecules = await _db.Molecules.IgnoreQueryFilters()
            .Where(m => m.IsActive)
            .OrderBy(m => m.Area.Name).ThenBy(m => m.Name)
            .Select(m => new MoleculeOption(m.Id, $"{m.Area.DisplayName} / {m.DisplayName}"))
            .ToListAsync();

        if (ViewMode == "progress")
        {
            // Show progress by molecule
            var moleculeIds = await _db.SetupTasks.IgnoreQueryFilters()
                .Select(t => t.MoleculeId)
                .Where(id => id.HasValue)
                .Distinct()
                .ToListAsync();

            foreach (var moleculeId in moleculeIds.Where(id => id.HasValue))
            {
                var progress = await _setupTaskService.GetProgressAsync(moleculeId!.Value);
                MoleculeProgress.Add(progress);
            }

            MoleculeProgress = MoleculeProgress.OrderByDescending(p => p.PendingTasks).ToList();
        }
        else if (ViewMode == "all" && FilterMoleculeId.HasValue)
        {
            // Show all tasks for a specific molecule
            AllTasks = await _setupTaskService.GetTasksForMoleculeAsync(FilterMoleculeId.Value);
        }
        else
        {
            // Show pending tasks for current user (default)
            PendingTasks = await _setupTaskService.GetPendingTasksAsync(userId);
        }

        return Page();
    }

    /// <summary>PT-25b: who completed, skipped or started which setup task (named by its type: the task text is system-made).</summary>
    private async Task AuditSetupTaskAsync(int actorId, string action, string verb, int taskId)
    {
        string? type = null;
        try
        {
            type = (await _db.SetupTasks.AsNoTracking().Where(t => t.Id == taskId).Select(t => (SetupTaskType?)t.Type).FirstOrDefaultAsync())?.ToString();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Audit name lookup failed for setup task {TaskId}", taskId);
        }
        await _auditLogService.TryLogUserActionAsync(actorId, new AuditEntry(action, "SetupTask", taskId,
            $"{verb} setup task {AuditText.Entity(taskId, type)}"));
    }

    public async Task<IActionResult> OnPostCompleteAsync(int id)
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
        {
            TempData["ErrorMessage"] = _localizer["Error_NotAuthenticated"].Value;
            return RedirectToPage();
        }

        var result = await _setupTaskService.CompleteTaskAsync(id, userId);

        if (result)
        {
            await AuditSetupTaskAsync(userId, "SetupTaskCompleted", "Completed", id);
            TempData["SuccessMessage"] = _localizer["Success_TaskCompleted"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_TaskNotFound"].Value;
        }

        return RedirectToPage(new { ViewMode, FilterMoleculeId });
    }

    public async Task<IActionResult> OnPostSkipAsync(int id)
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
        {
            TempData["ErrorMessage"] = _localizer["Error_NotAuthenticated"].Value;
            return RedirectToPage();
        }

        var result = await _setupTaskService.SkipTaskAsync(id, userId);

        if (result)
        {
            await AuditSetupTaskAsync(userId, "SetupTaskSkipped", "Skipped", id);
            TempData["SuccessMessage"] = _localizer["Success_TaskSkipped"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_TaskNotFound"].Value;
        }

        return RedirectToPage(new { ViewMode, FilterMoleculeId });
    }

    public async Task<IActionResult> OnPostStartAsync(int id)
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
        {
            TempData["ErrorMessage"] = _localizer["Error_NotAuthenticated"].Value;
            return RedirectToPage();
        }

        var result = await _setupTaskService.UpdateTaskStatusAsync(id, SetupTaskStatus.InProgress, userId);

        if (result)
        {
            await AuditSetupTaskAsync(userId, "SetupTaskStarted", "Started", id);
            TempData["SuccessMessage"] = _localizer["Success_TaskStarted"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_TaskNotFound"].Value;
        }

        return RedirectToPage(new { ViewMode, FilterMoleculeId });
    }
}
