using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Pages.Admin.Organization.Tabs;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:ManageCalendarTabs;
// tab config is molecule-scoped; every mutating handler re-verifies the target molecule (and that the
// jobtype/companies/shift types are in scope) via IsUserAuthorizedForMoleculeAsync + the service guards (IDOR).
[Authorize(Policy = "Grant:ManageCalendarTabs")]
public class IndexModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly ILogger<IndexModel> _logger;
    private readonly IShiftTabService _tabService;
    private readonly IJobTypeService _jobTypeService;
    private readonly IGrantService _grantService;
    private readonly ICompanyContext _companyContext;
    private readonly IAuditLogService _auditLogService;
    private readonly ICompanyLocalizationService _names;
    private readonly ITenantResolver _tenantResolver;

    public IndexModel(
        IStringLocalizer<SharedResources> localizer,
        AppDbContext db,
        ILogger<IndexModel> logger,
        IShiftTabService tabService,
        IJobTypeService jobTypeService,
        IGrantService grantService,
        ICompanyContext companyContext,
        IAuditLogService auditLogService,
        ICompanyLocalizationService names,
        ITenantResolver tenantResolver) : base(localizer)
    {
        _db = db;
        _logger = logger;
        _tabService = tabService;
        _jobTypeService = jobTypeService;
        _grantService = grantService;
        _companyContext = companyContext;
        _auditLogService = auditLogService;
        _names = names;
        _tenantResolver = tenantResolver;
    }

    // View models
    public record MoleculeOption(int Id, string Name);
    public record JobTypeOption(int Id, string Name);
    public record CompanyOption(int Id, string Name);
    /// <summary>CategoryId is set only when the row's category is one of the molecule's active categories (the picker groups by it).</summary>
    public record ShiftTypeOption(int Id, string Name, bool AlwaysOn = false, int? CategoryId = null);
    public record CategoryOption(int Id, string Name, string? Color);
    /// <summary>CategoryIds = the categories the tab ticks; ShowsNoShiftTypes = the tab ticks something yet shows only the rows that are on every tab.</summary>
    public record TabVM(int Id, string NameEn, string NameHe, string? Color, bool PrioritizeCompanyUsers,
        HashSet<int> CompanyIds, HashSet<int> ShiftTypeIds, int ShiftTypeCount, int CompanyCount, int RememberedByCount,
        bool IsActive = true, HashSet<int>? CategoryIds = null, bool ShowsNoShiftTypes = false,
        IReadOnlyList<TabOwnCategory>? OwnCategories = null);

    // Selection
    [BindProperty(SupportsGet = true)] public int? MoleculeId { get; set; }
    [BindProperty(SupportsGet = true)] public int? JobTypeId { get; set; }

    public List<MoleculeOption> AvailableMolecules { get; set; } = new();
    public List<JobTypeOption> AvailableJobTypes { get; set; } = new();
    public bool IsTechMolecule { get; set; }
    public List<CompanyOption> MoleculeCompanies { get; set; } = new();
    public List<ShiftTypeOption> ScopeShiftTypes { get; set; } = new();
    public List<TabVM> Tabs { get; set; } = new();
    public List<string> UncoveredShiftTypeNames { get; set; } = new();
    /// <summary>The molecule's categories offered in the shift-type picker: one with a shift type on THIS calendar, or one a tab of this calendar already ticks
    /// (so a ticked one can always be unticked). Empty = the picker is the flat list, exactly as before categories.</summary>
    public List<CategoryOption> PickerCategories { get; set; } = new();
    /// <summary>Current-language names of the visible tabs that tick something yet show only the rows that are on every tab (warned about above the table).</summary>
    public List<string> EmptyTabNames { get; set; } = new();

    // Create/edit form
    [BindProperty] public int EditTabId { get; set; }          // 0 = create
    [BindProperty] public string NameEn { get; set; } = string.Empty;
    [BindProperty] public string NameHe { get; set; } = string.Empty;
    [BindProperty] public string? Color { get; set; }
    [BindProperty] public bool PrioritizeCompanyUsers { get; set; } = true;
    [BindProperty] public List<int> SelectedCompanyIds { get; set; } = new();
    [BindProperty] public List<int> SelectedShiftTypeIds { get; set; } = new();
    [BindProperty] public List<int> SelectedCategoryIds { get; set; } = new();
    /// <summary>The tab's OWN categories as the form's script writes them: <c>[{"id":0,"name":"..","color":"#RRGGBB","shiftTypeIds":[1,2]}]</c>.
    /// null (field absent) = leave the tab's own categories as they are; "[]" = remove them all. See <see cref="TryParseOwnCategories"/>.</summary>
    [BindProperty] public string? OwnCategoriesJson { get; set; }
    /// <summary>Whether the viewer may also create a SHARED category from this page (ManageShiftCategories on the molecule).</summary>
    public bool CanCreateSharedCategory { get; set; }

    public async Task OnGetAsync() => await LoadDataAsync();

    private async Task LoadDataAsync()
    {
        if (!TryGetUserId(out var userId)) return;

        // Accessible molecules = grant scope ∪ own molecule (mirrors ChoreTypes).
        var moleculeIds = new HashSet<int>(
            await _grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, "ManageCalendarTabs"));
        var ownMoleculeId = await GetOwnMoleculeIdAsync();
        if (ownMoleculeId.HasValue) moleculeIds.Add(ownMoleculeId.Value);

        // SECURITY-AUDITED: SAFE — filtered to molecules the user has ManageCalendarTabs access to.
        AvailableMolecules = await _db.Molecules.IgnoreQueryFilters()
            .Where(m => moleculeIds.Contains(m.Id) && m.IsActive)
            .OrderBy(m => m.DisplayName)
            .Select(m => new MoleculeOption(m.Id, m.DisplayName))
            .ToListAsync();

        // Auto-select the sole accessible molecule, or default to own; validate the current pick.
        if (!MoleculeId.HasValue)
            MoleculeId = AvailableMolecules.Count == 1 ? AvailableMolecules[0].Id : ownMoleculeId;
        if (MoleculeId.HasValue && !AvailableMolecules.Any(m => m.Id == MoleculeId.Value))
            MoleculeId = null;
        if (!MoleculeId.HasValue) return;

        var molecule = await _db.Molecules.IgnoreQueryFilters().FirstAsync(m => m.Id == MoleculeId.Value);
        IsTechMolecule = molecule.Type == MoleculeType.Tech;

        // Job types for the molecule (Tech → none; JobTypeId stays null).
        if (!IsTechMolecule)
        {
            AvailableJobTypes = (await _jobTypeService.GetJobTypesForMoleculeAsync(MoleculeId.Value))
                .Select(jt => new JobTypeOption(jt.Id, string.IsNullOrWhiteSpace(jt.DisplayName) ? jt.Name : jt.DisplayName))
                .ToList();
            if (!JobTypeId.HasValue)
                JobTypeId = AvailableJobTypes.Count == 1 ? AvailableJobTypes[0].Id : (int?)null;
            if (JobTypeId.HasValue && !AvailableJobTypes.Any(jt => jt.Id == JobTypeId.Value))
                JobTypeId = null;
            if (!JobTypeId.HasValue) return; // wait for the user to pick a job type
        }
        else
        {
            JobTypeId = null;
        }

        // Companies of the molecule (checklist source). Materialize before projecting LocalizedName —
        // it's a computed property (static-method fallback chain) EF Core cannot translate to SQL.
        var moleculeCompanies = await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.MoleculeId == MoleculeId.Value)
            .OrderBy(c => c.Name)
            .ToListAsync();
        MoleculeCompanies = moleculeCompanies.Select(c => new CompanyOption(c.Id, c.LocalizedName)).ToList();

        // The rows of this tab's calendar - checklist source + coverage. C1 gap 1: the same universe the Shifts page renders
        // (ShiftCalendarQueries.ShiftTypesForCalendar), so the area-wide types of the molecule's own area, created in a sibling
        // molecule, can be put on a tab too (they were listed nowhere and refused by the save guard).
        // SECURITY-AUDITED: SAFE - ShiftType has no tenant filter; the molecule was authorised above and its area comes from it.
        var scopeShiftTypes = await ShiftCalendarQueries.ShiftTypesForCalendar(
                _db.ShiftTypes.IgnoreQueryFilters(), MoleculeId.Value, molecule.AreaId, JobTypeId)
            .OrderBy(st => st.Start)
            .ToListAsync();
        // PT-12b (review I-4): the editor lists shift types by the company-localization chain, in the UI language, for the VIEWED
        // desk (it listed NameEn ?? Key in every language). One resolver call per type.
        var scopeTypeNames = await ShiftTypeNames.ResolveAsync(_names, scopeShiftTypes, _tenantResolver.GetCurrentTenantId(), CultureInfo.CurrentUICulture.Name);
        // C1 gap 9: two rows with the same name look identical in the checklist and the chips, so a desk's own type carries
        // its desk and an area-wide type of ANOTHER molecule carries the word Area; a molecule's own type keeps its plain name.
        var deskNames = moleculeCompanies.ToDictionary(c => c.Id, c => c.LocalizedName);
        // The molecule's active categories (the one shared list, defined on Blueprints). ShiftCategory has no query filter; isolation is MoleculeId.
        var moleculeCategories = await _db.ShiftCategories
            .Where(c => c.MoleculeId == MoleculeId.Value && c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.DisplayName)
            .ToListAsync();
        var moleculeCategoryIds = moleculeCategories.Select(c => c.Id).ToHashSet();
        CanCreateSharedCategory = await _grantService.HasGrantWithScopeAsync(userId, "ManageShiftCategories", moleculeId: MoleculeId.Value);
        ScopeShiftTypes = scopeShiftTypes
            .Select(st => new ShiftTypeOption(st.Id, DisambiguatedName(st, scopeTypeNames[st.Id], deskNames, MoleculeId.Value),
                // C1 gap 3: shown on every tab whatever the tab ticks, so the editor renders the row disabled.
                ShiftCalendarQueries.IsOnEveryTab(JobTypeId, st.JobTypeId, st.Key),
                st.CategoryId is int categoryId && moleculeCategoryIds.Contains(categoryId) ? categoryId : null))
            .ToList();

        // Tabs for (molecule, jobtype) with their membership + usage + remembered-by counts.
        var tabs = await _tabService.GetTabsForMoleculeAsync(MoleculeId.Value, JobTypeId, includeInactive: true);
        var tabVms = new List<TabVM>(tabs.Count);
        var coverageSets = new List<HashSet<int>>();
        foreach (var t in tabs)
        {
            var companyIds = await _tabService.GetCompanyIdsForTabAsync(t.Id);
            var shiftTypeIds = await _tabService.GetShiftTypeIdsForTabAsync(t.Id);
            var categoryIds = await _tabService.GetCategoryIdsForTabAsync(t.Id);
            var ownCategories = await _tabService.GetOwnCategoriesForTabAsync(t.Id) ?? new List<TabOwnCategory>();
            // The day-note count is only needed by the delete-impact preview, not by the row listing.
            var (stCount, coCount, _) = await _tabService.GetUsageAsync(t.Id);
            var remembered = await _db.UserShiftTabPreferences.CountAsync(p => p.TabId == t.Id);
            // What the tab really shows, by the ONE rule (ShiftCalendarQueries.TabShowsShiftType, the same the calendar and the note validator use).
            // "Restricted" = it ticks something; a tab that ticks nothing shows everything.
            var restricted = shiftTypeIds.Count > 0 || categoryIds.Count > 0;
            var shown = ScopeShiftTypes
                .Where(o => ShiftCalendarQueries.TabShowsShiftType(o.AlwaysOn, shiftTypeIds, categoryIds, o.Id, o.CategoryId))
                .ToList();
            var showsNoShiftTypes = restricted && !shown.Any(o => !o.AlwaysOn);
            tabVms.Add(new TabVM(t.Id, t.NameEn, t.NameHe, t.Color, t.PrioritizeCompanyUsers,
                companyIds, shiftTypeIds, stCount, coCount, remembered, t.IsActive, categoryIds, showsNoShiftTypes, ownCategories));
            // C1 gap 4: a hidden tab is not on the strip, so what it ticks is shown on All only - it does not cover.
            if (t.IsActive)
            {
                // ComputeUncovered reads an EMPTY set as "this tab shows all", so an unrestricted tab stays empty, and a restricted tab that
                // shows no regular row gets a sentinel (-1 is never a real id) so it is not mistaken for "all".
                coverageSets.Add(!restricted ? new HashSet<int>()
                    : shown.Count == 0 ? new HashSet<int> { -1 }
                    : shown.Select(o => o.Id).ToHashSet());
                if (showsNoShiftTypes)
                    EmptyTabNames.Add(CultureInfo.CurrentUICulture.Name.StartsWith("he", StringComparison.OrdinalIgnoreCase) ? t.NameHe : t.NameEn);
            }
        }
        Tabs = tabVms;

        // The picker lists a category only if it has a regular shift type on THIS calendar (categories are molecule-wide, tabs are job-type scoped:
        // another job type's categories would be noise) or if a tab of this calendar, hidden ones included, already ticks it (so it can be unticked).
        var categoriesWithRows = ScopeShiftTypes.Where(o => !o.AlwaysOn && o.CategoryId.HasValue).Select(o => o.CategoryId!.Value).ToHashSet();
        var tickedOnATab = tabVms.SelectMany(t => t.CategoryIds ?? new HashSet<int>()).ToHashSet();
        PickerCategories = moleculeCategories
            .Where(c => categoriesWithRows.Contains(c.Id) || tickedOnATab.Contains(c.Id))
            .Select(c => new CategoryOption(c.Id, c.DisplayName, c.Color))
            .ToList();

        // Advisory coverage warning: shift types in no tab (empty tab = all → nothing uncovered). C1 gap 2: the rows that are on
        // EVERY tab anyway (HOME, OFFLINE, shared rows) are never "in no tab". With no visible tab there is no strip to cover.
        if (coverageSets.Count > 0)
        {
            var uncovered = ComputeUncovered(
                ScopeShiftTypes.Where(o => !o.AlwaysOn).Select(o => o.Id), coverageSets);
            UncoveredShiftTypeNames = ScopeShiftTypes.Where(o => uncovered.Contains(o.Id)).Select(o => o.Name).ToList();
        }
    }

    /// <summary>C1 gap 9: the editor name of a shift type. A desk-scoped type (the desk is one of the molecule's) gets
    /// "{name} - {desk}"; an area-wide type created in ANOTHER molecule gets "{name} - {Area}"; any other row keeps its name.</summary>
    private string DisambiguatedName(ShiftType st, string name, Dictionary<int, string> deskNames, int moleculeId)
    {
        if (st.CompanyId.HasValue && deskNames.TryGetValue(st.CompanyId.Value, out var desk))
            return $"{name} \u2014 {desk}";
        if (st.Scope == ShiftScope.Area && st.MoleculeId != moleculeId)
            return $"{name} \u2014 {_localizer["ShiftScope_Area"].Value}";
        return name;
    }

    /// <summary>C1 gap 3: the ids of the rows of the calendar (molecule, job type) that are on every tab whatever a tab ticks
    /// (<c>AlwaysOn</c>), plus the ids of the rows whose category is among <paramref name="tickedCategoryIds"/> (<c>Covered</c>: the tab shows
    /// them through the category, so they are never stored as explicit picks). The save recomputes both server-side, so neither is trusted from a POST.</summary>
    private async Task<(HashSet<int> AlwaysOn, HashSet<int> Covered)> GetAlwaysOnAndCoveredShiftTypeIdsAsync(
        int moleculeId, int? jobTypeId, IReadOnlyCollection<int> tickedCategoryIds)
    {
        // SECURITY-AUDITED: SAFE - Molecule and ShiftType have no tenant filter; the caller has authorised this molecule.
        var areaId = await _db.Molecules.IgnoreQueryFilters()
            .Where(m => m.Id == moleculeId).Select(m => (int?)m.AreaId).FirstOrDefaultAsync();
        // SECURITY-AUDITED: SAFE - same molecule, read only; the projection carries the mapped Key column because IsHome is [NotMapped].
        var rows = await ShiftCalendarQueries.ShiftTypesForCalendar(
                _db.ShiftTypes.IgnoreQueryFilters(), moleculeId, areaId, jobTypeId)
            .Select(st => new { st.Id, st.JobTypeId, st.Key, st.CategoryId })
            .ToListAsync();
        var alwaysOn = rows.Where(r => ShiftCalendarQueries.IsOnEveryTab(jobTypeId, r.JobTypeId, r.Key)).Select(r => r.Id).ToHashSet();
        var covered = rows.Where(r => r.CategoryId is int c && tickedCategoryIds.Contains(c)).Select(r => r.Id).ToHashSet();
        return (alwaysOn, covered);
    }

    /// <summary>C1 gap 3: which shift-type ids an editor save stores. R = the ticked rows that are not always-on, SR = the stored
    /// rows that are not always-on, SA = the stored always-on rows (always-on ids in the POST are dropped). (a) R not empty: R and
    /// SA. (b) R empty while SR is not: nothing ("show all", the person unticked every row). (c) R and SR both empty: SA, unchanged.</summary>
    public static List<int> ResolveShiftTypeIdsToSave(
        IEnumerable<int> posted, IReadOnlyCollection<int> stored, IReadOnlySet<int> alwaysOn)
    {
        var regular = posted.Where(id => !alwaysOn.Contains(id)).Distinct().ToList();
        var storedAlwaysOn = stored.Where(alwaysOn.Contains).ToList();
        if (regular.Count > 0)
            return regular.Concat(storedAlwaysOn).ToList();
        if (stored.Any(id => !alwaysOn.Contains(id)))
            return new List<int>();
        return storedAlwaysOn;
    }

    private static readonly JsonSerializerOptions OwnCategoriesJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private const int MaxOwnCategoriesJsonLength = 64 * 1024;

    private sealed class OwnCategoryPost
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Color { get; set; }
        public List<int>? ShiftTypeIds { get; set; }
    }

    /// <summary>Reads the posted own categories. <c>json</c> null = the field was not posted: <paramref name="parsed"/> stays null and the tab's own
    /// categories are left alone. Returns false (refuse the save) for malformed or oversized JSON, an empty/overlong/duplicate name, or more than
    /// <see cref="ShiftTabGroup.MaxPerTab"/> categories. Ids and shift-type ids are NOT trusted here: the service re-checks them against the tab.</summary>
    internal static bool TryParseOwnCategories(string? json, out List<TabOwnCategoryInput>? parsed)
    {
        parsed = null;
        if (json is null) return true;
        if (json.Length > MaxOwnCategoriesJsonLength) return false;
        List<OwnCategoryPost>? posts;
        try { posts = JsonSerializer.Deserialize<List<OwnCategoryPost>>(json, OwnCategoriesJsonOptions); }
        catch (JsonException) { return false; }
        if (posts is null || posts.Count > ShiftTabGroup.MaxPerTab) return false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TabOwnCategoryInput>(posts.Count);
        foreach (var p in posts)
        {
            if (p is null) return false;   // "[null]" deserializes to a null element
            var name = (p.Name ?? string.Empty).Trim();
            if (name.Length == 0 || name.Length > ShiftTabGroup.MaxNameLength || !names.Add(name)) return false;
            result.Add(new TabOwnCategoryInput(p.Id, name, p.Color, (p.ShiftTypeIds ?? new List<int>()).Distinct().ToList()));
        }
        parsed = result;
        return true;
    }

    /// <summary>Shift-type ids covered by NO tab. An empty tab means "all" → coverage complete.</summary>
    public static HashSet<int> ComputeUncovered(IEnumerable<int> allShiftTypeIds, List<HashSet<int>> tabShiftTypeSets)
    {
        var all = allShiftTypeIds.ToHashSet();
        if (tabShiftTypeSets.Any(s => s.Count == 0)) return new HashSet<int>();  // some tab = "all"
        var covered = new HashSet<int>();
        foreach (var s in tabShiftTypeSets) covered.UnionWith(s);
        all.ExceptWith(covered);
        return all;
    }

    // ─────────────────────────── CRUD handlers ───────────────────────────

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!TryGetUserId(out var userId)) return Forbid();
        if (!MoleculeId.HasValue) { TempError("Tabs_Error_MoleculeRequired"); return Redirect(); }
        if (!await IsUserAuthorizedForMoleculeAsync(MoleculeId.Value)) { TempError("Tabs_Error_NotAuthorized"); return Redirect(); }
        if (!await IsJobTypeInScopeAsync(MoleculeId.Value, JobTypeId)) { TempError("Tabs_Error_InvalidSelection"); return Redirect(); }
        if (string.IsNullOrWhiteSpace(NameEn) || string.IsNullOrWhiteSpace(NameHe)) { TempError("Tabs_Error_NamesRequired"); return Redirect(); }
        if (!TryParseOwnCategories(OwnCategoriesJson, out var createOwnCategories)) { TempError("Tabs_Error_CategoryName"); return Redirect(); }

        // Atomic: name+priority+companies+shift types are one logical create. A failure at any step (name clash,
        // out-of-scope company/shift type) must leave NO tab behind — the transaction rolls back the insert and
        // every membership write together, so there is never a half-made tab (replaces compensating-delete).
        await using var tx = await _db.Database.BeginTransactionAsync();

        var created = await _tabService.CreateAsync(MoleculeId.Value, JobTypeId, NameEn.Trim(), NameHe.Trim(),
            ColorUtilities.SanitizeHexColor(Color), userId);
        if (created == null) { TempError("Tabs_Error_NameExists"); return Redirect(); }

        // Priority default is ON at create; apply the submitted membership (IDOR-guarded in the service).
        if (!created.PrioritizeCompanyUsers.Equals(PrioritizeCompanyUsers))
            await _tabService.RenameAsync(created.Id, created.NameEn, created.NameHe, created.Color, PrioritizeCompanyUsers);
        // C1 gap 3: a new tab stores only the ticked regular rows (an always-on id in the POST is ignored).
        // A row whose category is ticked is shown through the category, so it is never ALSO stored as an explicit pick.
        var (createAlwaysOn, createCovered) = await GetAlwaysOnAndCoveredShiftTypeIdsAsync(MoleculeId.Value, JobTypeId, SelectedCategoryIds);
        // A shift type put in one of the tab's OWN categories is an explicit pick of the tab (that is how the tab shows it), so it is added here.
        var createOwnMembers = (createOwnCategories ?? new List<TabOwnCategoryInput>()).SelectMany(c => c.ShiftTypeIds);
        var createShiftTypeIds = ResolveShiftTypeIdsToSave(
            SelectedShiftTypeIds.Where(id => !createCovered.Contains(id)).Concat(createOwnMembers), Array.Empty<int>(), createAlwaysOn);
        if (!await _tabService.SetCompaniesForTabAsync(created.Id, SelectedCompanyIds)
            || !await _tabService.SetShiftTypesForTabAsync(created.Id, createShiftTypeIds)
            || !await _tabService.SetCategoriesForTabAsync(created.Id, SelectedCategoryIds)
            || (createOwnCategories is not null && !await _tabService.SetOwnCategoriesAsync(created.Id, createOwnCategories)))
        {
            TempError("Tabs_Error_InvalidSelection");
            return Redirect(); // tx disposed uncommitted → rolls back the insert + any company writes
        }

        await tx.CommitAsync();
        // FX-2 round 3 (review C-1): ONE event for the whole create, after the commit (the service stays silent inside the transaction).
        await _tabService.AnnounceTabChangedAsync(created.Id, ShiftChange.Created);
        await _auditLogService.LogAsync("ShiftTabCreated", "ShiftTab", created.Id,
            $"Created tab '{created.NameEn}' in molecule {MoleculeId.Value}, jobtype {JobTypeId?.ToString() ?? "none"}.");
        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Tabs_Success_Created"], created.NameEn);
        return Redirect();
    }

    public async Task<IActionResult> OnPostUpdateAsync()
    {
        if (!TryGetUserId(out var userId)) return Forbid();
        var tab = await _tabService.GetTabAsync(EditTabId);
        if (tab == null || !await IsUserAuthorizedForMoleculeAsync(tab.MoleculeId)) { TempError("Tabs_Error_NotAuthorized"); return Redirect(); }
        if (string.IsNullOrWhiteSpace(NameEn) || string.IsNullOrWhiteSpace(NameHe)) { TempError("Tabs_Error_NamesRequired"); return Redirect(); }
        if (!TryParseOwnCategories(OwnCategoriesJson, out var updateOwnCategories)) { TempError("Tabs_Error_CategoryName"); return Redirect(); }

        // Atomic: rename+priority+companies+shift types are one logical update. Without this, a late failure
        // (e.g. a shift type re-scoped out of (molecule,jobtype) between form load and submit) would persist the
        // rename+company changes yet reject the shift-type change, leaving a visible half-updated tab.
        await using var tx = await _db.Database.BeginTransactionAsync();

        var renamed = await _tabService.RenameAsync(tab.Id, NameEn.Trim(), NameHe.Trim(),
            ColorUtilities.SanitizeHexColor(Color), PrioritizeCompanyUsers);
        if (!renamed) { TempError("Tabs_Error_NameExists"); return Redirect(); }

        // C1 gap 3: the always-on rows were shown disabled, so they are recomputed here from what is stored (rules a-c).
        var (alwaysOn, covered) = await GetAlwaysOnAndCoveredShiftTypeIdsAsync(tab.MoleculeId, tab.JobTypeId, SelectedCategoryIds);
        var storedShiftTypeIds = await _tabService.GetShiftTypeIdsForTabAsync(tab.Id);
        var updateOwnMembers = (updateOwnCategories ?? new List<TabOwnCategoryInput>()).SelectMany(c => c.ShiftTypeIds);
        var shiftTypeIdsToSave = ResolveShiftTypeIdsToSave(
            SelectedShiftTypeIds.Where(id => !covered.Contains(id)).Concat(updateOwnMembers), storedShiftTypeIds, alwaysOn);
        if (!await _tabService.SetCompaniesForTabAsync(tab.Id, SelectedCompanyIds)
            || !await _tabService.SetShiftTypesForTabAsync(tab.Id, shiftTypeIdsToSave)
            || !await _tabService.SetCategoriesForTabAsync(tab.Id, SelectedCategoryIds)
            || (updateOwnCategories is not null && !await _tabService.SetOwnCategoriesAsync(tab.Id, updateOwnCategories)))
        { TempError("Tabs_Error_InvalidSelection"); return Redirect(); } // tx disposed uncommitted → full rollback

        await tx.CommitAsync();
        // FX-2 round 3 (review C-1): ONE event for the whole update, after the commit.
        await _tabService.AnnounceTabChangedAsync(tab.Id, ShiftChange.Updated);
        await _auditLogService.LogAsync("ShiftTabUpdated", "ShiftTab", tab.Id, $"Updated tab '{NameEn.Trim()}'.");
        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Tabs_Success_Updated"], NameEn.Trim());
        return Redirect();
    }

    /// <summary>
    /// AJAX: creates a SHARED category (the molecule's one list, also on Shift Blueprints) from this page, so the choice "only this tab / shared"
    /// can be made where the category is wanted. It needs ManageShiftCategories on the molecule IN ADDITION to the page's ManageCalendarTabs, and starts
    /// empty: assigning shift types to a shared category changes who may be assigned, which stays a Blueprints job. Re-verifies the molecule (IDOR).
    /// </summary>
    public async Task<IActionResult> OnPostCreateSharedCategoryAsync(string? name, string? color)
    {
        if (!TryGetUserId(out var userId) || !MoleculeId.HasValue || !await IsUserAuthorizedForMoleculeAsync(MoleculeId.Value))
            return new JsonResult(new { ok = false, message = _localizer["Tabs_Error_NotAuthorized"].Value }) { StatusCode = 403 };
        if (!await _grantService.HasGrantWithScopeAsync(userId, "ManageShiftCategories", moleculeId: MoleculeId.Value))
            return new JsonResult(new { ok = false, message = _localizer["Tabs_ScopeSharedNoGrant"].Value }) { StatusCode = 403 };

        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > ShiftTabGroup.MaxNameLength)
            return new JsonResult(new { ok = false, message = _localizer["Tabs_Error_CategoryName"].Value }) { StatusCode = 400 };

        // The same service Blueprints uses: (molecule, name) uniqueness, next sort order, strict colour.
        var created = await new ShiftCategoryService(_db).CreateAsync(MoleculeId.Value, trimmed, trimmed, color);
        if (created == null)
            return new JsonResult(new { ok = false, message = _localizer["Tabs_Error_CategoryName"].Value }) { StatusCode = 409 };

        await _auditLogService.LogAsync("ShiftCategoryCreated", "ShiftCategory", created.Id,
            $"Created shift category '{created.Name}' in molecule {MoleculeId.Value} from the calendar tabs page.");
        return new JsonResult(new
        {
            ok = true,
            id = created.Id,
            name = created.DisplayName,
            color = ColorUtilities.SanitizeHexColor(created.Color),
            message = string.Format(CultureInfo.CurrentCulture, _localizer["Tabs_SharedCategoryCreated"].Value, created.DisplayName)
        });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int tabId)
    {
        if (!TryGetUserId(out _)) return Forbid();
        var tab = await _tabService.GetTabAsync(tabId);
        if (tab == null || !await IsUserAuthorizedForMoleculeAsync(tab.MoleculeId)) { TempError("Tabs_Error_NotAuthorized"); return Redirect(); }

        var nameEn = tab.NameEn;
        await _tabService.DeleteAsync(tabId);
        await _auditLogService.LogAsync("ShiftTabDeleted", "ShiftTab", tabId, $"Deleted tab '{nameEn}'.");
        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Tabs_Success_Deleted"], nameEn);
        return Redirect();
    }

    /// <summary>C1 gap 4: moves a tab one place earlier (-1) or later (+1) in its calendar's strip. Re-verifies the tab's own
    /// molecule (IDOR): the id comes from the form. A move that changes nothing (first earlier, last later) writes no audit row.
    /// <c>delta</c> is the posted TEXT (see <see cref="TryParseMoveDelta"/>): a signed int would be parsed in the request culture.</summary>
    public async Task<IActionResult> OnPostMoveAsync(int tabId, string? delta)
    {
        if (!TryGetUserId(out _)) return Forbid();
        if (!TryParseMoveDelta(delta, out var step)) return BadRequest();
        var tab = await _tabService.GetTabAsync(tabId);
        if (tab == null) return NotFound();
        if (!await IsUserAuthorizedForMoleculeAsync(tab.MoleculeId)) return Forbid();

        MoleculeId = tab.MoleculeId;
        JobTypeId = tab.JobTypeId;
        if (await _tabService.MoveAsync(tabId, step))
            await _auditLogService.LogAsync("ShiftTabMoved", "ShiftTab", tabId,
                $"Moved tab '{tab.NameEn}' {(step < 0 ? "earlier" : "later")}.");
        return RedirectToTabsList();
    }

    // What a move button may carry besides the number: whitespace and the bidi marks a culture writes around its minus sign.
    private static readonly char[] MovePadding = { ' ', '\t', '\u200E', '\u200F', '\u061C' };

    /// <summary>Lane-4 PB-2: reads the posted move (-1 earlier, +1 later) WITHOUT a culture. The button posts the text "-1" or "1";
    /// as an <c>int</c> parameter the model binder parsed it in the request culture, and he-IL writes its minus sign as LRM + hyphen,
    /// so a plain "-1" did not parse and "Move earlier" answered 400 in Hebrew. The text is accepted as the page writes it
    /// ("-1", "1", "+1") and, defensively, with the LRM / RLM / ALM marks or spaces around it; anything else is refused.</summary>
    public static bool TryParseMoveDelta(string? posted, out int delta)
    {
        delta = 0;
        if (posted is null) return false;
        switch (posted.Trim(MovePadding))
        {
            case "-1":
                delta = -1;
                return true;
            case "1":
            case "+1":
                delta = 1;
                return true;
            default:
                return false;
        }
    }

    /// <summary>C1 gap 4: hides (active false) or shows a tab. A hidden tab leaves the strip; nothing it holds is deleted.
    /// Re-verifies the tab's own molecule (IDOR). Hiding a hidden tab (or showing a shown one) writes no audit row.</summary>
    public async Task<IActionResult> OnPostSetActiveAsync(int tabId, bool active)
    {
        if (!TryGetUserId(out _)) return Forbid();
        var tab = await _tabService.GetTabAsync(tabId);
        if (tab == null) return NotFound();
        if (!await IsUserAuthorizedForMoleculeAsync(tab.MoleculeId)) return Forbid();

        MoleculeId = tab.MoleculeId;
        JobTypeId = tab.JobTypeId;
        var nameEn = tab.NameEn;
        if (await _tabService.SetActiveAsync(tabId, active))
            await _auditLogService.LogAsync(active ? "ShiftTabShown" : "ShiftTabHidden", "ShiftTab", tabId,
                active ? $"Showed tab '{nameEn}'." : $"Hid tab '{nameEn}'.");
        return RedirectToTabsList();
    }

    /// <summary>AJAX delete-impact preview (mirrors Blueprints' OnGetCheckTabUsage pattern).</summary>
    public async Task<IActionResult> OnGetCheckTabUsageAsync(int tabId)
    {
        if (!TryGetUserId(out _)) return new JsonResult(new { ok = false }) { StatusCode = 403 };
        var tab = await _tabService.GetTabAsync(tabId);
        if (tab == null || !await IsUserAuthorizedForMoleculeAsync(tab.MoleculeId))
            return new JsonResult(new { ok = false }) { StatusCode = 403 };
        var (shiftTypeCount, companyCount, dayNoteCount) = await _tabService.GetUsageAsync(tabId);
        var rememberedBy = await _db.UserShiftTabPreferences.CountAsync(p => p.TabId == tabId);
        var message = string.Format(CultureInfo.CurrentCulture, _localizer["Tabs_DeleteConfirm"],
            tab.NameEn, shiftTypeCount, companyCount, rememberedBy, dayNoteCount);
        // C1 gap 7: the Free Texts and Cell Notes written on the tab stay too (read-only, on All); say how many. A tab without
        // any gets the message it always had.
        var noteCount = await _tabService.GetAnnotationCountAsync(tabId);
        if (noteCount > 0)
            message += " " + string.Format(CultureInfo.CurrentCulture, _localizer["Tabs_DeleteConfirmNotes"], noteCount);
        // The tab's own (private) categories are deleted with it; its shift types are not.
        var ownCategoryCount = (await _tabService.GetOwnCategoriesForTabAsync(tabId))?.Count ?? 0;
        if (ownCategoryCount > 0)
            message += " " + string.Format(CultureInfo.CurrentCulture, _localizer["Tabs_DeleteConfirmOwnCategories"], ownCategoryCount);
        return new JsonResult(new { ok = true, message });
    }

    // ─────────────────────────── Helpers ───────────────────────────

    private bool TryGetUserId(out int userId)
        => int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out userId);

    private async Task<int?> GetOwnMoleculeIdAsync()
    {
        var companyId = _companyContext.CompanyId;
        if (!companyId.HasValue) return null;
        return await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.Id == companyId.Value).Select(c => c.MoleculeId).FirstOrDefaultAsync();
    }

    /// <summary>The current user has ManageCalendarTabs grant access to the molecule (∪ own molecule).</summary>
    private async Task<bool> IsUserAuthorizedForMoleculeAsync(int moleculeId)
    {
        if (!TryGetUserId(out var userId)) return false;
        var accessible = new HashSet<int>(
            await _grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, "ManageCalendarTabs"));
        var own = await GetOwnMoleculeIdAsync();
        if (own.HasValue) accessible.Add(own.Value);
        return accessible.Contains(moleculeId);
    }

    /// <summary>The jobtype is valid for the molecule: null ONLY for a Tech molecule, else it must own shift
    /// types in the molecule. A null-jobtype tab on a workforce molecule would be invisible in the strip
    /// (GetTabsForMoleculeAsync filters by the real jobtype) — an unreachable orphan — so reject it (IDOR/POST).</summary>
    private async Task<bool> IsJobTypeInScopeAsync(int moleculeId, int? jobTypeId)
    {
        if (jobTypeId == null)
        {
            var molecule = await _db.Molecules.IgnoreQueryFilters().FirstOrDefaultAsync(m => m.Id == moleculeId);
            return molecule?.Type == MoleculeType.Tech;
        }
        return await _db.ShiftTypes.IgnoreQueryFilters()
            .AnyAsync(st => st.MoleculeId == moleculeId && st.JobTypeId == jobTypeId.Value);
    }

    private void TempError(string key) => TempData["ErrorMessage"] = _localizer[key].Value;
    private const string TabsListFragment = "tabsConfiguredHeading";
    private IActionResult Redirect() => RedirectToPage(new { MoleculeId, JobTypeId });
    /// <summary>C1 gap 4: back to the list of configured tabs (the move / hide / show buttons sit there).</summary>
    private RedirectToPageResult RedirectToTabsList() => RedirectToPage(null, null, new { MoleculeId, JobTypeId }, TabsListFragment);
}
