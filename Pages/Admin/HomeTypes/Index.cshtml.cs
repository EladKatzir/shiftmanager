using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Extensions;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Pages.Admin.HomeTypes;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:ManageHomeTypes policy;
// home type management is molecule-scoped configuration data. PT-36: every handler that acts on a home type (or creates one) also re-checks
// that the home type's molecule is inside the caller's ManageHomeTypes scope (CallerCoversAsync); the policy alone only says the caller
// holds the grant for some molecule.
[Authorize(Policy = "Grant:ManageHomeTypes")]
public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IHomeTypeService _homeTypeService;
    private readonly ICompanyContext _companyContext;
    private readonly ILogger<IndexModel> _logger;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly IGrantService _grantService;
    private readonly IAuditLogService? _auditLog;

    /// <summary>The grant of this page's policy (<c>Grant:ManageHomeTypes</c>); the scope check asks for the same one.</summary>
    private const string GrantKey = "ManageHomeTypes";

    public IndexModel(
        AppDbContext db,
        IHomeTypeService homeTypeService,
        ICompanyContext companyContext,
        ILogger<IndexModel> logger,
        IStringLocalizer<SharedResources> localizer,
        IGrantService grantService,
        IAuditLogService? auditLog = null)
    {
        _db = db;
        _homeTypeService = homeTypeService;
        _companyContext = companyContext;
        _logger = logger;
        _localizer = localizer;
        _grantService = grantService;
        _auditLog = auditLog;
    }

    /// <summary>D27: a home type's audit row belongs to the desk the home type is filed under (the molecule's first desk).</summary>
    private static int? RowDesk(HomeType homeType) => homeType.CompanyId > 0 ? homeType.CompanyId : null;

    /// <summary>
    /// D27: the people among <paramref name="userIds"/> who work in one of the molecule's desks, with their names (the same filter
    /// <c>AssignUsersAsync</c> applies). Used only to name an audit row; nothing read here reaches the caller.
    /// </summary>
    private async Task<List<(int Id, string DisplayName)>> PeopleOfMoleculeAsync(int moleculeId, ICollection<int> userIds)
    {
        // SECURITY-AUDITED: SAFE - the ids are the ones the caller posted, restricted to the desks of a molecule the caller's
        // ManageHomeTypes scope already covers (checked by the handler); only id and display name are read, to name the audit row.
        var rows = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id)
                && _db.Companies.IgnoreQueryFilters().Any(c => c.MoleculeId == moleculeId && c.Id == u.CompanyId))
            .Select(u => new { u.Id, u.DisplayName })
            .ToListAsync();
        return rows.Select(r => (r.Id, r.DisplayName)).ToList();
    }

    // Data
    public List<HomeTypeDto> HomeTypes { get; set; } = new();
    public List<MoleculeOption> AvailableMolecules { get; set; } = new();
    public record MoleculeOption(int Id, string Name);

    [BindProperty(SupportsGet = true)]
    public int? MoleculeId { get; set; }

    // Create form
    [BindProperty] public string Name { get; set; } = string.Empty;
    [BindProperty] public string? NameHe { get; set; }
    [BindProperty] public int CreateMoleculeId { get; set; }

    // Rule-config bind properties (replace painter)
    [BindProperty] public int RuleCycleWeeks { get; set; } = 4;
    [BindProperty] public List<DayOfWeek> RuleHomeDays { get; set; } = new();
    [BindProperty] public List<int> RuleWeekOffsets { get; set; } = new() { 0 };
    [BindProperty] public DateOnly RuleAnchor { get; set; } = NextMonday();
    [BindProperty] public DateOnly? RuleActiveStart { get; set; }
    [BindProperty] public DateOnly? RuleActiveEnd { get; set; }

    // Edit form
    [BindProperty] public int EditId { get; set; }
    [BindProperty] public string EditName { get; set; } = string.Empty;
    [BindProperty] public string? EditNameHe { get; set; }

    // Generate form
    [BindProperty] public int GenerateHomeTypeId { get; set; }
    [BindProperty] public string? GenerateStartDate { get; set; }
    [BindProperty] public string? GenerateEndDate { get; set; }
    [BindProperty] public string? GenerateMode { get; set; }

    // User assignment
    [BindProperty] public int AssignHomeTypeId { get; set; }
    [BindProperty] public string? AssignUserIds { get; set; }
    [BindProperty] public int UnassignHomeTypeId { get; set; }
    [BindProperty] public int UnassignUserId { get; set; }

    public string? SuccessMessage { get; set; }
    public string? ErrorMessage { get; set; }
    public GenerationResult? LastGenerationResult { get; set; }

    // User assignment data
    public record AssignedUserInfo(int UserId, string DisplayName);
    public record AvailableUserInfo(int UserId, string DisplayName, int? CurrentHomeTypeId, string? CurrentHomeTypeName);
    public Dictionary<int, List<AssignedUserInfo>> AssignedUsersPerHomeType { get; set; } = new();
    public List<AvailableUserInfo> AvailableUsersInMolecule { get; set; } = new();

    // Banner data (Task 26)
    public class HomeTypeBanner
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public bool NeedsRegen { get; set; }
        public DateTime? LastGeneratedAt { get; set; }
        public int UserCount { get; set; }
    }
    public List<HomeTypeBanner> Banners { get; set; } = new();

    /// <summary>PT-36: is this molecule inside the signed-in caller's ManageHomeTypes scope? Fails closed.</summary>
    private Task<bool> CallerCoversAsync(int moleculeId) => _grantService.CoversMoleculeAsync(User, GrantKey, moleculeId);

    private static DateOnly NextMonday()
    {
        var t = DateOnly.FromDateTime(DateTime.Today);
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)t.DayOfWeek + 7) % 7;
        if (daysUntilMonday == 0) daysUntilMonday = 7;
        return t.AddDays(daysUntilMonday);
    }

    public async Task OnGetAsync()
    {
        SuccessMessage = TempData["SuccessMessage"] as string;
        ErrorMessage = TempData["ErrorMessage"] as string;

        // Resolve user's molecule from their company
        var companyId = _companyContext.CompanyId;
        int? userMoleculeId = null;
        if (companyId.HasValue)
        {
            var userCompany = await _db.Companies
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(c => c.Id == companyId.Value);
            userMoleculeId = userCompany?.MoleculeId;
        }

        // D3: only molecules inside the caller's ManageHomeTypes scope (the scope the POST handlers enforce) are listed or can be opened.
        var manageable = await _grantService.ManageableMoleculeIdsAsync(User, GrantKey);

        AvailableMolecules = await _db.Molecules
            .IgnoreQueryFilters()
            .Where(m => m.IsActive && manageable.Contains(m.Id))
            .Include(m => m.Area)
            .OrderBy(m => m.Area.Name).ThenBy(m => m.Name)
            .Select(m => new MoleculeOption(m.Id, $"{m.Area.DisplayName} / {m.DisplayName}"))
            .ToListAsync();

        // A molecule asked for outside the scope is ignored, as if none had been asked for.
        if (MoleculeId.HasValue && !manageable.Contains(MoleculeId.Value))
            MoleculeId = null;

        // Default to user's own molecule (when it is in scope)
        if (!MoleculeId.HasValue && userMoleculeId.HasValue && manageable.Contains(userMoleculeId.Value))
            MoleculeId = userMoleculeId.Value;
        else if (!MoleculeId.HasValue && AvailableMolecules.Count > 0)
            MoleculeId = AvailableMolecules[0].Id;

        if (MoleculeId.HasValue)
        {
            HomeTypes = await _homeTypeService.GetHomeTypesAsync(MoleculeId.Value);

            // Load assigned users per home type
            var htIds = HomeTypes.Select(ht => ht.Id).ToList();
            if (htIds.Count > 0)
            {
                // SECURITY-AUDITED: SAFE — scoped to home types already loaded for the selected molecule
                var assignedUsers = await _db.Users
                    .IgnoreQueryFilters()
                    .Where(u => u.HomeTypeId.HasValue && htIds.Contains(u.HomeTypeId.Value) && u.IsActive)
                    .OrderBy(u => u.DisplayName)
                    .Select(u => new { u.Id, u.DisplayName, u.HomeTypeId })
                    .ToListAsync();

                AssignedUsersPerHomeType = assignedUsers
                    .GroupBy(u => u.HomeTypeId!.Value)
                    .ToDictionary(g => g.Key, g => g.Select(u => new AssignedUserInfo(u.Id, u.DisplayName)).ToList());
            }

            // Load available users in the molecule (for the assign dropdown)
            // SECURITY-AUDITED: SAFE — scoped to companies within the selected molecule
            var moleculeCompanyIds = await _db.Companies
                .IgnoreQueryFilters()
                .Where(c => c.MoleculeId == MoleculeId.Value)
                .Select(c => c.Id)
                .ToListAsync();

            // Build a lookup of home type names for users already assigned
            var htNameLookup = HomeTypes.ToDictionary(ht => ht.Id, ht => ht.Name);

            AvailableUsersInMolecule = await _db.Users
                .IgnoreQueryFilters()
                .Where(u => moleculeCompanyIds.Contains(u.CompanyId) && u.IsActive)
                .OrderBy(u => u.DisplayName)
                .Select(u => new AvailableUserInfo(u.Id, u.DisplayName, u.HomeTypeId, null))
                .ToListAsync();

            // Populate the home type name for users already assigned
            AvailableUsersInMolecule = AvailableUsersInMolecule
                .Select(u => u with { CurrentHomeTypeName = u.CurrentHomeTypeId.HasValue && htNameLookup.ContainsKey(u.CurrentHomeTypeId.Value)
                    ? htNameLookup[u.CurrentHomeTypeId.Value] : null })
                .ToList();

            // Compute regen banners (Task 26)
            // SECURITY-AUDITED: SAFE — scoped to MoleculeId we already resolved for the page
            var bannerSource = await _db.HomeTypes
                .IgnoreQueryFilters()
                .Where(h => h.MoleculeId == MoleculeId.Value)
                .Select(h => new
                {
                    h.Id,
                    h.Name,
                    h.LastGeneratedAt,
                    h.UpdatedAt
                })
                .ToListAsync();

            var userCounts = await _db.Users
                .IgnoreQueryFilters()
                .Where(u => u.HomeTypeId.HasValue && bannerSource.Select(b => b.Id).Contains(u.HomeTypeId.Value) && u.IsActive)
                .GroupBy(u => u.HomeTypeId!.Value)
                .Select(g => new { HomeTypeId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.HomeTypeId, x => x.Count);

            Banners = bannerSource
                .Select(h => new HomeTypeBanner
                {
                    Id = h.Id,
                    Name = h.Name,
                    NeedsRegen = h.LastGeneratedAt == null || h.UpdatedAt > h.LastGeneratedAt,
                    LastGeneratedAt = h.LastGeneratedAt,
                    UserCount = userCounts.TryGetValue(h.Id, out var c) ? c : 0
                })
                .ToList();
        }
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
            return RedirectToPage();

        // Build rule directly from bind properties (Task 25 — rule-first editor)
        var rule = new DerivedRotationRule(
            CycleWeeks: Math.Clamp(RuleCycleWeeks, 1, 12),
            HomeDays: RuleHomeDays?.Distinct().ToList() ?? new List<DayOfWeek>(),
            WeekOffsets: RuleWeekOffsets?.Distinct().Where(i => i >= 0 && i < Math.Clamp(RuleCycleWeeks, 1, 12)).ToList() ?? new List<int>(),
            Anchor: RuleAnchor,
            StartTime: null,
            EndTime: null);

        // PT-36: the molecule the rotation is created in must be inside the caller's scope.
        if (!await CallerCoversAsync(CreateMoleculeId))
            return Forbid();

        // Resolve CompanyId from molecule
        var molecule = await _db.Molecules.IgnoreQueryFilters().FirstOrDefaultAsync(m => m.Id == CreateMoleculeId);
        if (molecule == null)
        {
            TempData["ErrorMessage"] = "Invalid molecule";
            return RedirectToPage(new { MoleculeId = CreateMoleculeId });
        }

        // Use the first company in the molecule for CompanyId (tenant scope)
        var companyId = await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.MoleculeId == CreateMoleculeId)
            .Select(c => c.Id)
            .FirstOrDefaultAsync();

        var homeType = new HomeType
        {
            Name = Name.Trim(),
            NameHe = NameHe?.Trim(),
            MoleculeId = CreateMoleculeId,
            CompanyId = companyId,
            PatternJson = null, // legacy column unused for new rules
            DerivedRule = JsonSerializer.Serialize(rule),
            UpdatedAt = DateTime.UtcNow,
            CreatedBy = currentUserId
        };

        await _homeTypeService.CreateHomeTypeAsync(homeType);

        // D27: one row naming the home type (the service saved this same entity, so it carries its new id).
        await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
            "HomeTypeCreated", "HomeType", homeType.Id,
            $"Created home type {AuditText.Entity(homeType.Id, homeType.Name)}", CompanyId: RowDesk(homeType)));

        TempData["SuccessMessage"] = $"Created home type: {homeType.Name}";

        return RedirectToPage(new { MoleculeId = CreateMoleculeId });
    }

    public async Task<IActionResult> OnPostEditAsync()
    {
        var ht = await _homeTypeService.GetHomeTypeAsync(EditId);
        if (ht == null)
        {
            TempData["ErrorMessage"] = "Home type not found";
            return RedirectToPage();
        }

        // PT-36: nothing is changed (the entity is tracked: not even in memory) until its molecule is inside the caller's scope.
        if (!await CallerCoversAsync(ht.MoleculeId))
            return Forbid();

        // D27: the values before this edit (the entity is tracked and changed in place below), so the row can say what changed.
        var oldName = ht.Name;
        var oldNameHe = ht.NameHe ?? string.Empty;
        var oldRule = ht.DerivedRule;

        ht.Name = EditName.Trim();
        ht.NameHe = EditNameHe?.Trim();

        // Build rule from bind properties (Task 25 — rule-first editor)
        var rule = new DerivedRotationRule(
            CycleWeeks: Math.Clamp(RuleCycleWeeks, 1, 12),
            HomeDays: RuleHomeDays?.Distinct().ToList() ?? new List<DayOfWeek>(),
            WeekOffsets: RuleWeekOffsets?.Distinct().Where(i => i >= 0 && i < Math.Clamp(RuleCycleWeeks, 1, 12)).ToList() ?? new List<int>(),
            Anchor: RuleAnchor,
            StartTime: null,
            EndTime: null);

        ht.DerivedRule = JsonSerializer.Serialize(rule);
        ht.PatternJson = null;
        ht.UpdatedAt = DateTime.UtcNow;

        var saved = await _homeTypeService.UpdateHomeTypeAsync(ht);

        // D27: one row naming the home type and which of its settings changed (never the rule's values); none when nothing was saved.
        if (saved)
        {
            var changed = new List<string>();
            if (!string.Equals(oldName, ht.Name, StringComparison.Ordinal))
                changed.Add("Name");
            if (!string.Equals(oldNameHe, ht.NameHe ?? string.Empty, StringComparison.Ordinal))
                changed.Add("NameHe");
            if (!string.Equals(oldRule, ht.DerivedRule, StringComparison.Ordinal))
                changed.Add("Rule");
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "HomeTypeUpdated", "HomeType", ht.Id,
                $"Updated home type {AuditText.Entity(ht.Id, ht.Name)}"
                + (changed.Count > 0 ? $" (changed: {string.Join(", ", changed)})" : string.Empty),
                CompanyId: RowDesk(ht)));
        }

        TempData["SuccessMessage"] = $"Updated: {ht.Name}";

        return RedirectToPage(new { MoleculeId = ht.MoleculeId });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var ht = await _homeTypeService.GetHomeTypeAsync(id);
        // PT-36: deleting a home type also clears HomeTypeId on every user of it; only for a molecule inside the caller's scope.
        if (ht != null && !await CallerCoversAsync(ht.MoleculeId))
            return Forbid();

        var moleculeId = ht?.MoleculeId;
        var deletedName = ht?.Name;
        var deletedDesk = ht is null ? null : RowDesk(ht);
        var deleted = await _homeTypeService.DeleteHomeTypeAsync(id);

        // D27: one row naming the home type (its people lose the assignment, which the home type's own row covers); none for a missing one.
        if (deleted && ht != null)
        {
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "HomeTypeDeleted", "HomeType", id,
                $"Deleted home type {AuditText.Entity(id, deletedName)}", CompanyId: deletedDesk));
        }

        TempData["SuccessMessage"] = "Deleted";

        return RedirectToPage(new { MoleculeId = moleculeId });
    }

    public async Task<IActionResult> OnPostToggleActiveAsync(int id)
    {
        var ht = await _homeTypeService.GetHomeTypeAsync(id);
        if (ht != null)
        {
            // PT-36
            if (!await CallerCoversAsync(ht.MoleculeId))
                return Forbid();

            ht.IsActive = !ht.IsActive;
            ht.UpdatedAt = DateTime.UtcNow;
            var saved = await _homeTypeService.UpdateHomeTypeAsync(ht);

            // D27: one row saying which way it went.
            if (saved)
            {
                await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                    "HomeTypeActiveChanged", "HomeType", ht.Id,
                    $"{(ht.IsActive ? "Activated" : "Deactivated")} home type {AuditText.Entity(ht.Id, ht.Name)}", CompanyId: RowDesk(ht)));
            }
        }
        return RedirectToPage(new { MoleculeId = ht?.MoleculeId });
    }

    public async Task<IActionResult> OnPostAssignUsersAsync()
    {
        // PT-36: users are assigned only to a home type of a molecule inside the caller's scope (a missing home type keeps its old no-op).
        var assignTarget = await _homeTypeService.GetHomeTypeAsync(AssignHomeTypeId);
        if (assignTarget != null && !await CallerCoversAsync(assignTarget.MoleculeId))
            return Forbid();

        if (string.IsNullOrEmpty(AssignUserIds))
            return RedirectToPage();

        var userIds = AssignUserIds.Split(',')
            .Select(s => int.TryParse(s.Trim(), out var id) ? id : 0)
            .Where(id => id > 0)
            .ToList();

        await _homeTypeService.AssignUsersAsync(AssignHomeTypeId, userIds);

        // D27: one row for the whole batch. The people it names are the posted ones who work in the molecule's desks (the service skips
        // everyone else); one person is also the row's subject. A missing home type, or nobody assigned, writes no row.
        if (assignTarget != null)
        {
            var assigned = await PeopleOfMoleculeAsync(assignTarget.MoleculeId, userIds);
            if (assigned.Count > 0)
            {
                var homeTypeText = AuditText.Entity(assignTarget.Id, assignTarget.Name);
                await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                    "HomeTypeUsersAssigned", "HomeType", assignTarget.Id,
                    assigned.Count == 1
                        ? $"Assigned {AuditText.Person(assigned[0].Id, assigned[0].DisplayName)} to home type {homeTypeText}"
                        : string.Create(CultureInfo.InvariantCulture, $"Assigned {assigned.Count} people to home type {homeTypeText}"),
                    SubjectUserId: assigned.Count == 1 ? assigned[0].Id : null,
                    CompanyId: RowDesk(assignTarget)));
            }
        }

        TempData["SuccessMessage"] = $"Assigned {userIds.Count} user(s)";

        var ht = await _homeTypeService.GetHomeTypeAsync(AssignHomeTypeId);
        // Bump UpdatedAt — new users need shifts generated for them
        if (ht != null)
        {
            ht.UpdatedAt = DateTime.UtcNow;
            await _homeTypeService.UpdateHomeTypeAsync(ht);
        }
        return RedirectToPage(new { MoleculeId = ht?.MoleculeId });
    }

    public async Task<IActionResult> OnPostUnassignUserAsync()
    {
        // PT-36: only for a home type of a molecule inside the caller's scope.
        var unassignTarget = await _homeTypeService.GetHomeTypeAsync(UnassignHomeTypeId);
        if (unassignTarget != null && !await CallerCoversAsync(unassignTarget.MoleculeId))
            return Forbid();

        // D27: who is about to be removed, read BEFORE the service changes it; only a person who really holds this home type (so one of its
        // molecule) is named. Nobody holding it means nothing is removed and no row is written.
        // SECURITY-AUDITED: SAFE - the home type was checked against the caller's ManageHomeTypes scope above, and the lookup requires the person
        // to hold exactly that home type; only id and display name are read, to name the audit row.
        var removed = unassignTarget == null
            ? null
            : await _db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => u.Id == UnassignUserId && u.HomeTypeId == UnassignHomeTypeId)
                .Select(u => new { u.Id, u.DisplayName })
                .FirstOrDefaultAsync();

        await _homeTypeService.UnassignUserAsync(UnassignHomeTypeId, UnassignUserId);

        if (removed != null && unassignTarget != null)
        {
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "HomeTypeUserUnassigned", "HomeType", unassignTarget.Id,
                $"Removed {AuditText.Person(removed.Id, removed.DisplayName)} from home type {AuditText.Entity(unassignTarget.Id, unassignTarget.Name)}",
                SubjectUserId: removed.Id, CompanyId: RowDesk(unassignTarget)));
        }

        TempData["SuccessMessage"] = "User unassigned";

        var ht = await _homeTypeService.GetHomeTypeAsync(UnassignHomeTypeId);
        return RedirectToPage(new { MoleculeId = ht?.MoleculeId });
    }

    public async Task<IActionResult> OnPostGenerateAsync()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
            return RedirectToPage();

        // PT-36: generating (and, in overwrite mode, deleting the HOME assignments of) a rotation is only for a molecule inside the caller's scope.
        var generateTarget = await _homeTypeService.GetHomeTypeAsync(GenerateHomeTypeId);
        if (generateTarget != null && !await CallerCoversAsync(generateTarget.MoleculeId))
            return Forbid();

        if (!DateOnly.TryParse(GenerateStartDate, out var start))
            start = DateOnly.FromDateTime(DateTime.Today);
        if (!DateOnly.TryParse(GenerateEndDate, out var end))
            end = start.AddYears(1);

        var mode = GenerateMode == "overwrite"
            ? RegenerationMode.OverwriteAll
            : RegenerationMode.KeepManualChanges;

        // Get users assigned to this HomeType
        var users = await _homeTypeService.GetUsersForHomeTypeAsync(GenerateHomeTypeId);
        var userIds = users.Select(u => u.Id).ToList();

        if (userIds.Count == 0)
        {
            TempData["ErrorMessage"] = "No users assigned to this home type";
            var homeType = await _homeTypeService.GetHomeTypeAsync(GenerateHomeTypeId);
            return RedirectToPage(new { MoleculeId = homeType?.MoleculeId });
        }

        var result = await _homeTypeService.GenerateHomeShiftsAsync(
            GenerateHomeTypeId, start, end, userIds, currentUserId, mode);

        // Mark as freshly generated — clears the regen banner (Task 26)
        var ht = await _db.HomeTypes.IgnoreQueryFilters().FirstOrDefaultAsync(h => h.Id == GenerateHomeTypeId);
        if (ht != null)
        {
            ht.LastGeneratedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        // D27: ONE row for the whole run (not one per generated shift). A run that created nothing writes none, except in overwrite mode,
        // which may have removed the earlier HOME assignments.
        if (ht != null && (result.Created > 0 || mode == RegenerationMode.OverwriteAll))
        {
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "HomeTypeGenerated", "HomeType", ht.Id,
                string.Create(CultureInfo.InvariantCulture,
                    $"Generated {result.Created} HOME shifts for home type {AuditText.Entity(ht.Id, ht.Name)} for {start:yyyy-MM-dd}..{end:yyyy-MM-dd} (skipped {result.Skipped}, conflicts {result.Conflicts.Count})"),
                Details: $"Mode={mode}", CompanyId: RowDesk(ht)));
        }

        TempData["SuccessMessage"] = $"Generated {result.Created} HOME shifts. Skipped: {result.Skipped}. Conflicts: {result.Conflicts.Count}";

        return RedirectToPage(new { MoleculeId = ht?.MoleculeId });
    }

    // --- Per-user override handlers (Task 27) ---

    public async Task<IActionResult> OnGetGetOverrideAsync(int userId, int homeTypeId)
    {
        // PT-36: the override dates of a rotation are only for a molecule inside the caller's scope.
        var overrideTarget = await _homeTypeService.GetHomeTypeAsync(homeTypeId);
        if (overrideTarget != null && !await CallerCoversAsync(overrideTarget.MoleculeId))
            return Forbid();

        var dates = await _homeTypeService.GetUserOverrideDatesAsync(homeTypeId, userId);
        return new JsonResult(new { dates = dates.Select(d => d.ToString("yyyy-MM-dd")).ToList() });
    }

    public record OverrideRequest(int UserId, int HomeTypeId, List<string> Dates);

    public async Task<IActionResult> OnPostSaveOverrideAsync([FromBody] OverrideRequest req)
    {
        if (req == null) return BadRequest();

        var dates = (req.Dates ?? new List<string>())
            .Select(s => DateOnly.TryParse(s, out var d) ? (DateOnly?)d : null)
            .Where(d => d.HasValue).Select(d => d!.Value).ToList();

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var actorId)) return Unauthorized();

        // PT-36: an override is saved only against a home type of a molecule inside the caller's scope (no orphan override for a missing one).
        var saveTarget = await _homeTypeService.GetHomeTypeAsync(req.HomeTypeId);
        if (saveTarget == null) return NotFound();
        if (!await CallerCoversAsync(saveTarget.MoleculeId))
            return Forbid();

        await _homeTypeService.SaveUserOverrideAsync(req.HomeTypeId, req.UserId, dates, actorId);

        // Bump UpdatedAt so the regen banner surfaces
        var ht = await _db.HomeTypes.IgnoreQueryFilters().FirstOrDefaultAsync(h => h.Id == req.HomeTypeId);
        if (ht != null)
        {
            ht.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        // D27: one row for the saved override: whose dates, in which home type, how many (never the dates themselves). The person is named
        // only from the molecule's desks, so a posted id of someone elsewhere reveals no name.
        var person = (await PeopleOfMoleculeAsync(saveTarget.MoleculeId, new[] { req.UserId })).Select(p => ((int Id, string DisplayName)?)p).FirstOrDefault();
        await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
            "HomeTypeOverrideSaved", "HomeType", saveTarget.Id,
            string.Create(CultureInfo.InvariantCulture,
                $"Saved {dates.Count} override {(dates.Count == 1 ? "date" : "dates")} of {AuditText.Person(req.UserId, person?.DisplayName)} in home type {AuditText.Entity(saveTarget.Id, saveTarget.Name)}"),
            SubjectUserId: person?.Id, CompanyId: RowDesk(saveTarget)));

        return new JsonResult(new { success = true });
    }
}
