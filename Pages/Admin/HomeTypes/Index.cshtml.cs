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
    /// D27: the people among <paramref name="userIds"/> who work in one of the molecule's desks, with their names. Used only to name an
    /// audit row; nothing read here reaches the caller.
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

    /// <summary>
    /// F2: id and display name of exactly the people <c>AssignUsersAsync</c> reported it assigned, so the audit row cannot disagree with the
    /// service's own filter. Used only to name an audit row; nothing read here reaches the caller.
    /// </summary>
    private async Task<List<(int Id, string DisplayName)>> NamesOfAsync(ICollection<int> userIds)
    {
        // SECURITY-AUDITED: SAFE - the ids are the ones the service returned after its own molecule check, for a home type the handler checked
        // against the caller's ManageHomeTypes scope; only id and display name are read, to name the audit row.
        var rows = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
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

    /// <summary>The assigned people the caller may act on under the rank rule: only they get the override and remove buttons.</summary>
    public HashSet<int> ActableUserIds { get; set; } = new();

    /// <summary>Rotations that hold somebody ABOVE the caller: they are not the caller's to rewrite, switch off, delete or bulk-generate.</summary>
    public HashSet<int> LockedHomeTypeIds { get; set; } = new();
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

    /// <summary>The id of the signed-in user, or 0 when the claim is missing (the sync records nothing about who ran it).</summary>
    private int CurrentUserIdOrZero()
        => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

    /// <summary>
    /// Of <paramref name="targetIds"/>, the people the signed-in user may act on under the role-rank rule ("your own rank or below"; yourself
    /// always; AdminAccess holders anyone). Ranks are resolved in bulk: the dropdown filters every person of the molecule.
    /// </summary>
    private async Task<HashSet<int>> ActableAsync(IReadOnlyCollection<int> targetIds)
    {
        var callerId = CurrentUserIdOrZero();
        var all = targetIds.Distinct().ToList();
        if (callerId > 0 && await _grantService.HasGrantAsync(callerId, "AdminAccess"))
            return all.ToHashSet();

        var ranks = await RoleRankGuard.GetUserRanksAsync(_db, all.Append(callerId).Distinct().ToList());
        var callerRank = ranks[callerId];
        return all.Where(id => id == callerId || callerRank <= ranks[id]).ToHashSet();
    }

    /// <summary>
    /// True when somebody on the rotation sits ABOVE the caller under the rank rule. Editing the rule, switching off, deleting or bulk
    /// generating a rotation acts on every person on it, so it is refused for a caller who could not act on one of them (the same rule
    /// that refuses "Remove" for that person). AdminAccess holders and the roles above are never locked out.
    /// </summary>
    private async Task<bool> RotationHoldsSeniorAsync(int homeTypeId)
    {
        // SECURITY-AUDITED: SAFE - the ids of the people on ONE rotation whose molecule the caller was just checked to cover.
        var ids = await _db.Users.IgnoreQueryFilters()
            .Where(u => u.HomeTypeId == homeTypeId && u.IsActive)
            .Select(u => u.Id)
            .ToListAsync();
        if (ids.Count == 0) return false;
        var actable = await ActableAsync(ids);
        return ids.Any(id => !actable.Contains(id));
    }

    private IActionResult RefuseSeniorRotation(int moleculeId)
    {
        TempData["ErrorMessage"] = _localizer["HomeTypes_RotationHasSeniorUsers"].Value;
        return RedirectToPage(new { MoleculeId = moleculeId });
    }

    /// <summary>"3 removed, 12 created, 0 skipped" (+ "2 conflicts"): what a sync did, for the flash message.</summary>
    private string SyncSummary(HomeSyncResult result)
    {
        var text = _localizer["HomeTypes_SyncSummary", result.Removed, result.Created, result.Skipped].Value;
        if (result.Conflicts.Count > 0)
            text += " " + _localizer["HomeTypes_SyncConflicts", result.Conflicts.Count].Value;
        return text;
    }

    private static DateOnly SnapToMonday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>
    /// The rule the editor card describes, or the resx key of what is missing. A week outside the cycle counts as not chosen.
    /// <paramref name="keepAnchor"/> is the anchor already stored for the rotation being edited: posting it back unchanged keeps it as it is
    /// (an older rotation may have a non-Monday anchor, and moving it to a Monday would shift its weeks).
    /// </summary>
    private (DerivedRotationRule? Rule, string? ErrorKey) BuildRule(DateOnly? keepAnchor = null)
    {
        var cycle = Math.Clamp(RuleCycleWeeks, 1, 12);
        var days = RuleHomeDays?.Where(Enum.IsDefined).Distinct().ToList() ?? new List<DayOfWeek>();
        var weeks = RuleWeekOffsets?.Distinct().Where(i => i >= 0 && i < cycle).ToList() ?? new List<int>();
        if (days.Count == 0 || weeks.Count == 0)
            return (null, "HomeTypes_RuleIncomplete");
        // The cycle counts weeks from the anchor, and weeks run Monday to Sunday: any other date is moved to its Monday.
        var anchor = keepAnchor == RuleAnchor ? RuleAnchor : SnapToMonday(RuleAnchor);
        return (new DerivedRotationRule(cycle, days, weeks, anchor, null, null), null);
    }

    /// <summary>"4-week cycle · home on Sunday, Monday · Week 2" in the language <paramref name="localizer"/> resolves to, from the rule fields of the list row.</summary>
    public static string DescribeRule(IStringLocalizer<SharedResources> localizer, HomeTypeDto dto)
    {
        if (dto.CycleWeeks is not int cycle || dto.HomeDays is not { Count: > 0 } days || dto.WeekOffsets is not { Count: > 0 } weeks)
            return localizer["HomeType_NoRuleSummary"].Value;
        var dayNames = string.Join(", ", days.Select(d => localizer[d.ToString()].Value));
        var weekNames = string.Join(", ", weeks.Select(w => localizer["HomeType_WeekN", w + 1].Value));
        return localizer["HomeType_CycleSummary", cycle, dayNames, weekNames].Value;
    }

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

                // The rank rule also decides the buttons: no override / remove for somebody above the caller, and a rotation that holds
                // such a person is locked (the handlers refuse it too: the buttons are only the polite half).
                ActableUserIds = await ActableAsync(assignedUsers.Select(u => u.Id).ToList());
                LockedHomeTypeIds = assignedUsers
                    .Where(u => !ActableUserIds.Contains(u.Id))
                    .Select(u => u.HomeTypeId!.Value)
                    .ToHashSet();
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

            // Only people the caller may act on are offered (own rank or below): a מפ"צ never sees the מפק"מ in the list.
            var actable = await ActableAsync(AvailableUsersInMolecule.Select(u => u.UserId).ToList());
            AvailableUsersInMolecule = AvailableUsersInMolecule.Where(u => actable.Contains(u.UserId)).ToList();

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
                    // Only a rotation that has people and whose calendars are behind its rule: the sync keeps them in line
                    // on every change, so this shows only when a sync could not run (or for people assigned before it existed).
                    NeedsRegen = userCounts.GetValueOrDefault(h.Id, 0) > 0 && (h.LastGeneratedAt == null || h.UpdatedAt > h.LastGeneratedAt),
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

        // PT-36: the molecule the rotation is created in must be inside the caller's scope.
        if (!await CallerCoversAsync(CreateMoleculeId))
            return Forbid();

        // Build the rule from the editor card (Task 25 — rule-first editor); a nameless or dayless rotation is refused with a message.
        if (string.IsNullOrWhiteSpace(Name))
        {
            TempData["ErrorMessage"] = _localizer["HomeTypes_NameRequired"].Value;
            return RedirectToPage(new { MoleculeId = CreateMoleculeId });
        }
        var (rule, ruleError) = BuildRule();
        if (rule == null)
        {
            TempData["ErrorMessage"] = _localizer[ruleError!].Value;
            return RedirectToPage(new { MoleculeId = CreateMoleculeId });
        }

        // Resolve CompanyId from molecule
        var molecule = await _db.Molecules.IgnoreQueryFilters().FirstOrDefaultAsync(m => m.Id == CreateMoleculeId);
        if (molecule == null)
        {
            TempData["ErrorMessage"] = _localizer["HomeTypes_InvalidMolecule"].Value;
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
            NameHe = string.IsNullOrWhiteSpace(NameHe) ? null : NameHe.Trim(),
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

        TempData["SuccessMessage"] = _localizer["HomeTypes_Created", homeType.Name].Value;

        return RedirectToPage(new { MoleculeId = CreateMoleculeId });
    }

    public async Task<IActionResult> OnPostEditAsync()
    {
        var ht = await _homeTypeService.GetHomeTypeAsync(EditId);
        if (ht == null)
        {
            TempData["ErrorMessage"] = _localizer["HomeTypes_NotFound"].Value;
            return RedirectToPage();
        }

        // PT-36: nothing is changed (the entity is tracked: not even in memory) until its molecule is inside the caller's scope.
        if (!await CallerCoversAsync(ht.MoleculeId))
            return Forbid();
        if (await RotationHoldsSeniorAsync(ht.Id))
            return RefuseSeniorRotation(ht.MoleculeId);   // nothing was changed yet: the tracked entity is untouched

        // The editor card posts Name / NameHe in both modes; EditName / EditNameHe stay for a direct post.
        var newName = (string.IsNullOrWhiteSpace(EditName) ? Name : EditName)?.Trim();
        var newNameHe = (string.IsNullOrWhiteSpace(EditNameHe) ? NameHe : EditNameHe)?.Trim();
        DateOnly? storedAnchor = null;
        try { storedAnchor = JsonSerializer.Deserialize<DerivedRotationRule>(ht.DerivedRule ?? "")?.Anchor; }
        catch (JsonException) { /* an unreadable stored rule has no anchor to keep */ }
        var (rule, ruleError) = string.IsNullOrWhiteSpace(newName) ? (null, "HomeTypes_NameRequired") : BuildRule(storedAnchor);
        if (rule == null)
        {
            // Nothing is saved: the entity is tracked, so put back what was read before anything could be flushed.
            await _db.Entry(ht).ReloadAsync();
            TempData["ErrorMessage"] = _localizer[ruleError!].Value;
            return RedirectToPage(new { MoleculeId = ht.MoleculeId });
        }

        // D27: the values before this edit (the entity is tracked and changed in place below), so the row can say what changed.
        var oldName = ht.Name;
        var oldNameHe = ht.NameHe ?? string.Empty;
        var oldRule = ht.DerivedRule;
        var hadPattern = !string.IsNullOrEmpty(ht.PatternJson);

        ht.Name = newName!;
        ht.NameHe = string.IsNullOrWhiteSpace(newNameHe) ? null : newNameHe;
        ht.DerivedRule = JsonSerializer.Serialize(rule);
        ht.PatternJson = null;

        // M3: the calendar rows depend on the rule only. A rename (or a save that changes nothing) leaves every generated row as it is, so the
        // sync below is skipped: it would re-add every day a person deleted by hand. A stored legacy pattern counts as a rule change (it is
        // replaced by the derived rule). Any difference in the serialised rule syncs, as before.
        var rowsNeedSync = hadPattern || !string.Equals(oldRule, ht.DerivedRule, StringComparison.Ordinal);
        if (rowsNeedSync)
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

        if (!rowsNeedSync)
        {
            // Name only: the open calendars are told (their sub-labels show the name) and no row is touched.
            if (saved)
                await _homeTypeService.AnnounceHomeTypeChangeAsync(ht.Id);
            TempData["SuccessMessage"] = _localizer["HomeTypes_Updated", ht.Name].Value;
            return RedirectToPage(new { MoleculeId = ht.MoleculeId });
        }

        // The rule changed: bring every assigned user's calendar rows in line (and refresh the open calendars). This also clears the
        // "regenerate" banner.
        var sync = await _homeTypeService.SyncHomeTypeUsersAsync(ht.Id, CurrentUserIdOrZero());
        TempData["SuccessMessage"] = $"{_localizer["HomeTypes_Updated", ht.Name].Value}. {SyncSummary(sync)}";

        return RedirectToPage(new { MoleculeId = ht.MoleculeId });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var ht = await _homeTypeService.GetHomeTypeAsync(id);
        // PT-36: deleting a home type also clears HomeTypeId on every user of it; only for a molecule inside the caller's scope.
        if (ht != null && !await CallerCoversAsync(ht.MoleculeId))
            return Forbid();
        if (ht != null && await RotationHoldsSeniorAsync(ht.Id))
            return RefuseSeniorRotation(ht.MoleculeId);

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

        TempData["SuccessMessage"] = _localizer["HomeTypes_Deleted"].Value;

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
            if (await RotationHoldsSeniorAsync(ht.Id))
                return RefuseSeniorRotation(ht.MoleculeId);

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

            // Inactive = the rotation is off: its generated days leave the calendar; active again = they come back.
            var sync = await _homeTypeService.SyncHomeTypeUsersAsync(ht.Id, CurrentUserIdOrZero());
            TempData["SuccessMessage"] = SyncSummary(sync);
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

        // Role-rank rule: people above the caller are skipped (and counted), never assigned.
        var actable = await ActableAsync(userIds);
        var allowed = userIds.Where(actable.Contains).Distinct().ToList();
        var skippedSenior = userIds.Distinct().Count() - allowed.Count;

        var assignedIds = allowed.Count > 0
            ? await _homeTypeService.AssignUsersAsync(AssignHomeTypeId, allowed)
            : Array.Empty<int>();

        // D27 + F2: one row for the whole batch. It names exactly the people the service reports it assigned (it skips everyone outside the
        // molecule's desks), so the row never disagrees with the service's own filter; one person is also the row's subject. A missing home
        // type, or nobody assigned, writes no row.
        if (assignTarget != null && assignedIds.Length > 0)
        {
            var assigned = await NamesOfAsync(assignedIds);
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

        var assignedText = _localizer["HomeTypes_Assigned", allowed.Count].Value;
        if (skippedSenior > 0)
            assignedText += ". " + _localizer["HomeTypes_SkippedSenior", skippedSenior].Value;
        TempData[allowed.Count > 0 ? "SuccessMessage" : "ErrorMessage"] = assignedText;

        // AssignUsersAsync generated the days for the new users itself, so the rotation is up to date: no UpdatedAt bump
        // (it used to ask the admin to press Generate by hand, which re-raised the "regenerate" banner right after).
        var ht = await _homeTypeService.GetHomeTypeAsync(AssignHomeTypeId);
        return RedirectToPage(new { MoleculeId = ht?.MoleculeId });
    }

    public async Task<IActionResult> OnPostUnassignUserAsync()
    {
        // PT-36: only for a home type of a molecule inside the caller's scope.
        var unassignTarget = await _homeTypeService.GetHomeTypeAsync(UnassignHomeTypeId);
        if (unassignTarget != null && !await CallerCoversAsync(unassignTarget.MoleculeId))
            return Forbid();

        // Role-rank rule: a person above the caller keeps the rotation they have.
        if (!(await ActableAsync(new List<int> { UnassignUserId })).Contains(UnassignUserId))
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

        TempData["SuccessMessage"] = _localizer["HomeTypes_Unassigned"].Value;

        var ht = await _homeTypeService.GetHomeTypeAsync(UnassignHomeTypeId);
        return RedirectToPage(new { MoleculeId = ht?.MoleculeId });
    }

    /// <summary>The banner's "update the calendars now": the same sync every edit runs, for the people of one rotation.</summary>
    public async Task<IActionResult> OnPostResyncAsync(int id)
    {
        var ht = await _homeTypeService.GetHomeTypeAsync(id);
        if (ht == null)
        {
            TempData["ErrorMessage"] = _localizer["HomeTypes_NotFound"].Value;
            return RedirectToPage();
        }
        // PT-36
        if (!await CallerCoversAsync(ht.MoleculeId))
            return Forbid();

        var sync = await _homeTypeService.SyncHomeTypeUsersAsync(ht.Id, CurrentUserIdOrZero());

        // D27 (merge): the banner's "update the calendars now" re-derives the HOME rows of every person of the rotation; its rows are derived
        // work (suppressed from the automatic capture), so ONE row names the home type and the totals (never a person's dates).
        await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
            "HomeTypeGenerated", "HomeType", ht.Id,
            string.Create(CultureInfo.InvariantCulture,
                $"Updated the calendars of home type {AuditText.Entity(ht.Id, ht.Name)} (HOME rows removed {sync.Removed}, created {sync.Created})"),
            Details: "Mode=Resync", CompanyId: RowDesk(ht)));

        TempData["SuccessMessage"] = SyncSummary(sync);
        return RedirectToPage(new { MoleculeId = ht.MoleculeId });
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
        if (generateTarget != null && await RotationHoldsSeniorAsync(generateTarget.Id))
            return RefuseSeniorRotation(generateTarget.MoleculeId);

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
            TempData["ErrorMessage"] = _localizer["HomeTypes_NoUsersToGenerate"].Value;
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

        TempData["SuccessMessage"] = _localizer["HomeTypes_Generated", result.Created, result.Skipped, result.Conflicts.Count].Value;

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

        // The override changes a person's home days: it follows the same role-rank rule as assigning, and the person must be of this molecule.
        if (!(await ActableAsync(new List<int> { req.UserId })).Contains(req.UserId))
            return Forbid();
        var overrideUserMolecule = await _db.Users.IgnoreQueryFilters()
            .Where(u => u.Id == req.UserId)
            .Select(u => _db.Companies.IgnoreQueryFilters().Where(c => c.Id == u.CompanyId).Select(c => c.MoleculeId).FirstOrDefault())
            .FirstOrDefaultAsync();
        if (overrideUserMolecule != saveTarget.MoleculeId)
            return Forbid();

        await _homeTypeService.SaveUserOverrideAsync(req.HomeTypeId, req.UserId, dates, actorId);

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

        // Only this person's days change: their rows are brought in line now (the sync also clears the regenerate banner).
        var sync = await _homeTypeService.SyncUserHomeAsync(req.UserId, actorId);

        return new JsonResult(new { success = true, removed = sync.Removed, created = sync.Created });
    }
}
