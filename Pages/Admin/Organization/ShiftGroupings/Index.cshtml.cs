using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Extensions;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Pages.Admin.Organization.ShiftGroupings;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:ManageShiftGroupings policy;
// shift grouping management is inherently cross-company hierarchy data. PT-36: every handler that acts on a grouping (or creates one) also
// re-checks that the grouping's molecule is inside the caller's ManageShiftGroupings scope (CallerCoversAsync); the policy alone only says
// the caller holds the grant for some molecule.
[Authorize(Policy = "Grant:ManageShiftGroupings")]
public class IndexModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly IShiftGroupingService _shiftGroupingService;
    private readonly ILogger<IndexModel> _logger;
    private readonly IJobTypeService _jobTypeService;
    private readonly IAuditLogService _auditLogService;
    private readonly IGrantService _grantService;

    /// <summary>The grant of this page's policy (<c>Grant:ManageShiftGroupings</c>); the scope check asks for the same one.</summary>
    private const string GrantKey = "ManageShiftGroupings";

    public IndexModel(
        IStringLocalizer<SharedResources> localizer,
        AppDbContext db,
        IShiftGroupingService shiftGroupingService,
        ILogger<IndexModel> logger,
        IJobTypeService jobTypeService,
        IAuditLogService auditLogService,
        IGrantService grantService) : base(localizer)
    {
        _db = db;
        _shiftGroupingService = shiftGroupingService;
        _logger = logger;
        _jobTypeService = jobTypeService;
        _auditLogService = auditLogService;
        _grantService = grantService;
    }

    // View Models
    public record ShiftGroupingVM(int Id, string Name, string DisplayName, string MoleculeName, bool IsActive, int CompanyCount, int JobTypeCount, int UserCount, List<int> CompanyIds, List<int> JobTypeIds);
    public record MoleculeOption(int Id, string Name, string AreaName);
    public record CompanyOption(int Id, string Name);
    public record JobTypeOption(int Id, string Name, string AreaName);

    // Data
    public List<ShiftGroupingVM> ShiftGroupings { get; set; } = new();
    public List<MoleculeOption> AvailableMolecules { get; set; } = new();
    public List<CompanyOption> AvailableCompanies { get; set; } = new();
    public List<JobTypeOption> AvailableJobTypes { get; set; } = new();

    // Form Bindings
    [BindProperty] public string GroupingName { get; set; } = string.Empty;
    [BindProperty] public string GroupingDisplayName { get; set; } = string.Empty;
    [BindProperty] public int SelectedMoleculeId { get; set; }
    [BindProperty] public List<int> SelectedCompanyIds { get; set; } = new();
    [BindProperty] public List<int> SelectedJobTypeIds { get; set; } = new();

    [BindProperty] public int EditId { get; set; }
    [BindProperty] public string EditName { get; set; } = string.Empty;
    [BindProperty] public string EditDisplayName { get; set; } = string.Empty;
    [BindProperty] public List<int> EditCompanyIds { get; set; } = new();
    [BindProperty] public List<int> EditJobTypeIds { get; set; } = new();

    /// <summary>PT-36: is this molecule inside the signed-in caller's ManageShiftGroupings scope? Fails closed.</summary>
    private Task<bool> CallerCoversAsync(int moleculeId) => _grantService.CoversMoleculeAsync(User, GrantKey, moleculeId);

    public async Task OnGetAsync()
    {

        await LoadDataAsync();
    }

    /// <summary>
    /// D3: what the caller's ManageShiftGroupings scope covers: the manageable molecule ids, and the areas they sit in. The lists on this
    /// page, and the link shaping on save (<see cref="ShapeLinksAsync"/>), are both defined by it.
    /// </summary>
    private async Task<(List<int> Molecules, List<int> Areas)> ManageableScopeAsync()
    {
        var manageable = await _grantService.ManageableMoleculeIdsAsync(User, GrantKey);
        // SECURITY-AUDITED: SAFE — Molecule has no tenant filter; bounded by the caller's own manageable molecule ids.
        var areas = await _db.Molecules.IgnoreQueryFilters()
            .Where(m => manageable.Contains(m.Id)).Select(m => m.AreaId).Distinct().ToListAsync();
        return (manageable, areas);
    }

    /// <summary>Is this desk on the caller's lists: its molecule is one the caller manages.</summary>
    private static bool IsCompanyListed(int? companyMoleculeId, List<int> manageable) =>
        companyMoleculeId.HasValue && manageable.Contains(companyMoleculeId.Value);

    /// <summary>Is this job type on the caller's lists: active, and its molecule (or, with none, its area) is within the scope.</summary>
    private static bool IsJobTypeListed(JobType jobType, List<int> manageable, List<int> manageableAreaIds) =>
        jobType.IsActive && (jobType.MoleculeId.HasValue ? manageable.Contains(jobType.MoleculeId.Value) : manageableAreaIds.Contains(jobType.AreaId));

    /// <summary>
    /// D3 fix round 1 (M-1): the desk and job-type links a save of a grouping of <paramref name="groupingMoleculeId"/> may write.
    /// <see cref="ShiftGroupingService"/> replaces the links with whatever it is given, and the caller's form can show only the options
    /// on his lists, so the posted ids are shaped first:
    /// a posted desk or job type is kept only if it belongs to the grouping's molecule (a job type with no molecule: to its area) or was
    /// already linked (an existing link left checked is not a new link); and every existing link the caller's lists hide (a desk of
    /// another or of no active molecule, a deactivated or other-area job type) is added back, since the caller never saw it and cannot
    /// have meant to remove it. A link he could see and unchecked is removed, as before. <paramref name="groupingId"/> is null for a new grouping.
    /// </summary>
    private async Task<(List<int> CompanyIds, List<int> JobTypeIds)> ShapeLinksAsync(
        int groupingMoleculeId, int? groupingId, IEnumerable<int> postedCompanyIds, IEnumerable<int> postedJobTypeIds)
    {
        var (manageable, manageableAreaIds) = await ManageableScopeAsync();
        var postedCompanies = postedCompanyIds.Distinct().ToList();
        var postedJobTypes = postedJobTypeIds.Distinct().ToList();

        // SECURITY-AUDITED: SAFE — read-only; Molecule has no tenant filter; the area of the grouping's own molecule.
        var areaId = await _db.Molecules.IgnoreQueryFilters().Where(m => m.Id == groupingMoleculeId).Select(m => (int?)m.AreaId).FirstOrDefaultAsync();

        // SECURITY-AUDITED: SAFE — read-only; link rows of the one grouping being saved (a new grouping has none).
        var existingCompanies = groupingId is int gc
            ? await _db.ShiftGroupingCompanies.IgnoreQueryFilters().Where(l => l.ShiftGroupingId == gc).Select(l => l.CompanyId).ToListAsync()
            : new List<int>();
        // SECURITY-AUDITED: SAFE — read-only; link rows of the one grouping being saved (a new grouping has none).
        var existingJobTypes = groupingId is int gj
            ? await _db.ShiftGroupingJobTypes.IgnoreQueryFilters().Where(l => l.ShiftGroupingId == gj).Select(l => l.JobTypeId).ToListAsync()
            : new List<int>();

        var companyCandidates = postedCompanies.Union(existingCompanies).ToList();
        // SECURITY-AUDITED: SAFE — read-only; Company's molecule for the posted and already-linked ids only (nothing is written to these rows).
        var companies = await _db.Companies.IgnoreQueryFilters()
            .Where(c => companyCandidates.Contains(c.Id))
            .Select(c => new { c.Id, c.MoleculeId })
            .ToListAsync();
        var companyIds = companies
            .Where(c => (postedCompanies.Contains(c.Id) && (c.MoleculeId == groupingMoleculeId || existingCompanies.Contains(c.Id)))
                        || (existingCompanies.Contains(c.Id) && !IsCompanyListed(c.MoleculeId, manageable)))
            .Select(c => c.Id)
            .ToList();

        var jobTypeCandidates = postedJobTypes.Union(existingJobTypes).ToList();
        // SECURITY-AUDITED: SAFE — read-only; JobType scope columns for the posted and already-linked ids only (nothing is written to these rows).
        var jobTypes = await _db.JobTypes.IgnoreQueryFilters().Where(jt => jobTypeCandidates.Contains(jt.Id)).ToListAsync();
        var jobTypeIds = jobTypes
            .Where(jt => (postedJobTypes.Contains(jt.Id)
                          && ((jt.MoleculeId == groupingMoleculeId || (!jt.MoleculeId.HasValue && jt.AreaId == areaId)) || existingJobTypes.Contains(jt.Id)))
                         || (existingJobTypes.Contains(jt.Id) && !IsJobTypeListed(jt, manageable, manageableAreaIds)))
            .Select(jt => jt.Id)
            .ToList();

        return (companyIds, jobTypeIds);
    }

    private async Task LoadDataAsync()
    {
        // D3: the page lists only what the caller's ManageShiftGroupings scope covers (the scope the POST handlers enforce): the groupings of
        // those molecules, those molecules, the desks inside them, and the job types of their areas (or of those molecules).
        var (manageable, manageableAreaIds) = await ManageableScopeAsync();

        ShiftGroupings = (await _db.ShiftGroupings
            .IgnoreQueryFilters()
            .Where(sg => manageable.Contains(sg.MoleculeId))
            .Include(sg => sg.Molecule)
            .Include(sg => sg.Companies)
            .Include(sg => sg.JobTypes)
            .Select(sg => new ShiftGroupingVM(
                sg.Id,
                sg.Name,
                sg.DisplayName,
                sg.Molecule.DisplayName,
                sg.IsActive,
                sg.Companies.Count,
                sg.JobTypes.Count,
                0, // User count calculated separately if needed
                sg.Companies.Select(c => c.CompanyId).ToList(),
                sg.JobTypes.Select(jt => jt.JobTypeId).ToList()
            ))
            .ToListAsync())
            .OrderBy(sg => sg.MoleculeName)
            .ThenBy(sg => sg.Name)
            .ToList();

        AvailableMolecules = (await _db.Molecules
            .IgnoreQueryFilters()
            .Where(m => m.IsActive && manageable.Contains(m.Id))
            .Include(m => m.Area)
            .Select(m => new MoleculeOption(m.Id, m.DisplayName, m.Area.DisplayName))
            .ToListAsync())
            .OrderBy(m => m.AreaName)
            .ThenBy(m => m.Name)
            .ToList();

        AvailableCompanies = (await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => c.MoleculeId.HasValue && manageable.Contains(c.MoleculeId.Value)) // = IsCompanyListed, in SQL
            .Select(c => new { c.Id, c.Name, c.DisplayName, c.NameHe })
            .ToListAsync())
            .Select(c => new CompanyOption(c.Id, Company.ResolveLocalizedName(c.Name, c.DisplayName, c.NameHe)))
            .OrderBy(c => c.Name, StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, ignoreCase: true))
            .ToList();

        var allActiveJobTypes = await _jobTypeService.GetAllJobTypesAsync();
        AvailableJobTypes = allActiveJobTypes
            .Where(jt => IsJobTypeListed(jt, manageable, manageableAreaIds))
            .Select(jt => new JobTypeOption(jt.Id, jt.DisplayName, jt.Area?.DisplayName ?? ""))
            .OrderBy(jt => jt.AreaName)
            .ThenBy(jt => jt.Name)
            .ToList();
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        // PT-36: the molecule the grouping is created in must be inside the caller's scope (before any validation message).
        if (SelectedMoleculeId > 0 && !await CallerCoversAsync(SelectedMoleculeId))
            return Forbid();

        if (string.IsNullOrWhiteSpace(GroupingName))
        {
            TempData["ErrorMessage"] = _localizer["Error_GroupingNameRequired"].Value;
            return RedirectToPage();
        }

        if (InputSanitizer.ContainsDangerousContent(GroupingName) || InputSanitizer.ContainsDangerousContent(GroupingDisplayName))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidInput"].Value;
            return RedirectToPage();
        }

        if (SelectedMoleculeId <= 0)
        {
            TempData["ErrorMessage"] = _localizer["Error_MoleculeRequired"].Value;
            return RedirectToPage();
        }

        // D3 fix round 1 (M-1): only desks and job types of the molecule (area) the grouping is created in can be linked.
        var links = await ShapeLinksAsync(SelectedMoleculeId, groupingId: null, SelectedCompanyIds, SelectedJobTypeIds);

        var grouping = await _shiftGroupingService.CreateGroupingAsync(
            SelectedMoleculeId,
            GroupingName.Trim(),
            string.IsNullOrWhiteSpace(GroupingDisplayName) ? GroupingName.Trim() : GroupingDisplayName.Trim(),
            links.CompanyIds.Count > 0 ? links.CompanyIds : null,
            links.JobTypeIds.Count > 0 ? links.JobTypeIds : null
        );

        if (grouping == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_GroupingCreationFailed"].Value;
            return RedirectToPage();
        }

        _logger.LogInformation("Created ShiftGrouping {GroupingId}: {GroupingName} in Molecule {MoleculeId}",
            grouping.Id, grouping.Name, grouping.MoleculeId);

        await _auditLogService.LogAsync("GroupingCreated", "ShiftGrouping", grouping.Id,
            $"Created shift grouping '{grouping.DisplayName}' in molecule (MoleculeId={grouping.MoleculeId})");

        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_GroupingCreated"], grouping.DisplayName);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostEditAsync()
    {
        // PT-36: the grouping being edited must belong to a molecule inside the caller's scope. A missing grouping keeps its old answer below.
        int? targetMoleculeId = null;
        if (EditId > 0)
        {
            targetMoleculeId = await _db.ShiftGroupings.IgnoreQueryFilters()
                .Where(sg => sg.Id == EditId).Select(sg => (int?)sg.MoleculeId).FirstOrDefaultAsync();
            if (targetMoleculeId.HasValue && !await CallerCoversAsync(targetMoleculeId.Value))
                return Forbid();
        }

        if (EditId <= 0 || string.IsNullOrWhiteSpace(EditName))
        {
            TempData["ErrorMessage"] = _localizer["Error_RequiredFields"].Value;
            return RedirectToPage();
        }

        if (InputSanitizer.ContainsDangerousContent(EditName) || InputSanitizer.ContainsDangerousContent(EditDisplayName))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidInput"].Value;
            return RedirectToPage();
        }

        var displayName = string.IsNullOrWhiteSpace(EditDisplayName) ? EditName.Trim() : EditDisplayName.Trim();

        // D3 fix round 1 (M-1): keep the links the caller's lists hide, and only link desks / job types that belong to the grouping's molecule.
        var companyIds = EditCompanyIds;
        var jobTypeIds = EditJobTypeIds;
        if (targetMoleculeId.HasValue)
            (companyIds, jobTypeIds) = await ShapeLinksAsync(targetMoleculeId.Value, EditId, EditCompanyIds, EditJobTypeIds);

        var success = await _shiftGroupingService.UpdateGroupingAsync(
            EditId,
            name: EditName.Trim(),
            displayName: displayName,
            companyIds: companyIds,
            jobTypeIds: jobTypeIds);

        if (!success)
        {
            TempData["ErrorMessage"] = _localizer["Error_GroupingNotFound"].Value;
            return RedirectToPage();
        }

        _logger.LogInformation("ShiftGrouping {GroupingId} edited to '{NewName}'", EditId, EditName.Trim());

        await _auditLogService.LogAsync("GroupingEdited", "ShiftGrouping", EditId,
            $"Shift grouping edited to '{displayName}'");

        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_GroupingEdited"], displayName);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostToggleActiveAsync(int id)
    {
        var grouping = await _db.ShiftGroupings.IgnoreQueryFilters().FirstOrDefaultAsync(sg => sg.Id == id);
        if (grouping == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_GroupingNotFound"].Value;
            return RedirectToPage();
        }

        // PT-36: nothing below changes until the grouping's molecule is known to be inside the caller's scope.
        if (!await CallerCoversAsync(grouping.MoleculeId))
            return Forbid();

        if (grouping.IsActive)
        {
            await _shiftGroupingService.DeactivateGroupingAsync(id);
            TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_GroupingDeactivated"], grouping.DisplayName);
        }
        else
        {
            grouping.IsActive = true;
            await _db.SaveChangesAsync();
            TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_GroupingActivated"], grouping.DisplayName);
        }

        _logger.LogInformation("ShiftGrouping {GroupingId} ({GroupingName}) active status changed to {IsActive}",
            id, grouping.Name, grouping.IsActive);

        await _auditLogService.LogAsync("GroupingUpdated", "ShiftGrouping", id,
            $"Shift grouping '{grouping.DisplayName}' {(grouping.IsActive ? "activated" : "deactivated")}");

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var grouping = await _db.ShiftGroupings.IgnoreQueryFilters().FirstOrDefaultAsync(sg => sg.Id == id);
        if (grouping == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_GroupingNotFound"].Value;
            return RedirectToPage();
        }

        // PT-36: nothing below is deleted until the grouping's molecule is known to be inside the caller's scope.
        if (!await CallerCoversAsync(grouping.MoleculeId))
            return Forbid();

        // Remove associations first
        var companies = await _db.ShiftGroupingCompanies.IgnoreQueryFilters().Where(sgc => sgc.ShiftGroupingId == id).ToListAsync();
        var jobTypes = await _db.ShiftGroupingJobTypes.IgnoreQueryFilters().Where(sgjt => sgjt.ShiftGroupingId == id).ToListAsync();

        _db.ShiftGroupingCompanies.RemoveRange(companies);
        _db.ShiftGroupingJobTypes.RemoveRange(jobTypes);
        _db.ShiftGroupings.Remove(grouping);

        await _db.SaveChangesAsync();

        _logger.LogInformation("Deleted ShiftGrouping {GroupingId}: {GroupingName}", id, grouping.Name);

        await _auditLogService.LogAsync("GroupingDeleted", "ShiftGrouping", id,
            $"Deleted shift grouping '{grouping.DisplayName}'");

        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_GroupingDeleted"], grouping.DisplayName);
        return RedirectToPage();
    }
}
