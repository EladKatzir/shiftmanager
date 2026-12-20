using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.ViewComponents;
using System.Globalization;
using System.Security.Claims;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// Excel-style Shifts Calendar page - Primary deliverable for Excel Calendars feature.
/// Supports shift-based and user-based view modes with molecule/job type filtering.
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires [Authorize];
// shift types are scoped by Molecule/JobType; data re-scoped via scope switcher
[Authorize]
public class ShiftsModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IShiftCalendarService _calendarService;
    private readonly IGrantService _grantService;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly ICompanyLocalizationService _companyLocalizationService;
    private readonly ITenantResolver _tenantResolver;
    private readonly ILogger<ShiftsModel> _logger;
    private readonly IJobTypeService _jobTypeService;
    private readonly ITraineeService _traineeService;
    private readonly IChoreTypeService _choreTypeService;
    private readonly ICalendarTextEntryService _textEntryService;
    private readonly ICalendarDayNoteService _dayNoteService;
    private readonly IJusticeService _justiceService;
    private readonly IDistributionListService _distributionListService;
    private readonly IShiftCategoryService _categoryService;
    private readonly IShiftTabService _tabService;
    private readonly IDraftModeService _draftService;
    private readonly IFeatureFlagService _featureFlags;
    private readonly IDeskShiftVisibilityService? _deskVisibility;
    private readonly ShiftManager.Services.Annotations.IAnnotationFeature? _annotationFeature;

    // PT-07: the shift types the viewer's active draft stages a cell of (set by ApplyDraftOverlayAsync; empty without a draft). A hidden shift
    // type with a staged cell still renders - hiding never loses the draft the viewer is working in.
    private HashSet<int> _stagedShiftTypeIds = new();

    // Per-request: shiftTypeId → set of tab ids whose effective set contains it (empty = all; shared/home/
    // offline on every tab). Populated in BuildUserBasedCalendarAsync; drives cross-over + per-cell ghosting.
    private Dictionary<int, HashSet<int>> _tabOfShiftType = new();

    public ShiftsModel(
        AppDbContext db,
        IShiftCalendarService calendarService,
        IGrantService grantService,
        IStringLocalizer<SharedResources> localizer,
        ICompanyLocalizationService companyLocalizationService,
        ITenantResolver tenantResolver,
        ILogger<ShiftsModel> logger,
        IJobTypeService jobTypeService,
        ITraineeService traineeService,
        IChoreTypeService choreTypeService,
        ICalendarTextEntryService textEntryService,
        ICalendarDayNoteService dayNoteService,
        IJusticeService justiceService,
        IDistributionListService distributionListService,
        IShiftCategoryService categoryService,
        IShiftTabService tabService,
        IDraftModeService draftService,
        IFeatureFlagService featureFlags,
        IDeskShiftVisibilityService? deskVisibility = null,
        ShiftManager.Services.Annotations.IAnnotationFeature? annotationFeature = null)
    {
        _db = db;
        _calendarService = calendarService;
        _grantService = grantService;
        _localizer = localizer;
        _companyLocalizationService = companyLocalizationService;
        _tenantResolver = tenantResolver;
        _logger = logger;
        _jobTypeService = jobTypeService;
        _traineeService = traineeService;
        _choreTypeService = choreTypeService;
        _textEntryService = textEntryService;
        _dayNoteService = dayNoteService;
        _justiceService = justiceService;
        _distributionListService = distributionListService;
        _categoryService = categoryService;
        _tabService = tabService;
        _draftService = draftService;
        _featureFlags = featureFlags;
        // PT-07: optional, so every existing construction of the page keeps compiling; the container supplies both.
        _deskVisibility = deskVisibility;
        _annotationFeature = annotationFeature;
    }

    // Query parameters
    [BindProperty(SupportsGet = true)]
    public int? MoleculeId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? JobTypeId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Start { get; set; }

    [BindProperty(SupportsGet = true)]
    public string ViewMode { get; set; } = "week"; // week, 2weeks, month

    [BindProperty(SupportsGet = true)]
    public string Mode { get; set; } = "shift"; // shift, user

    [BindProperty(SupportsGet = true)]
    public bool CapacityMode { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool JustMine { get; set; }

    /// <summary>When true, the by-shift/by-user calendar renders the viewer's private draft overlay (Epic 4).</summary>
    [BindProperty(SupportsGet = true)]
    public bool DraftMode { get; set; }

    /// <summary>The active draft session id for the current viewer+molecule+week (null when not drafting).</summary>
    public int? ActiveDraftId { get; set; }

    /// <summary>
    /// CSV of selected distribution-list IDs (e.g. "1,2,3"). When non-empty, the by-user view is filtered
    /// to those lists' members and grouped into one collapsible section per list. Persists across navigation.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? DistributionListIds { get; set; }

    /// <summary>
    /// Selected calendar tab (לשונית). Bound from ?Tab=. After OnGet resolution this holds the EFFECTIVE
    /// tab: <c>null</c> = the synthetic "All" pseudo-tab (all molecule+jobtype shift types, all companies,
    /// no prioritization); otherwise a real ShiftTab id in this (molecule, jobtype). <c>?Tab=0</c> or a
    /// deleted/foreign id resolves to All. Downstream view filters + prioritization key off it.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public int? Tab { get; set; }

    /// <summary>Parsed, de-duplicated selected distribution-list IDs (defensive int.TryParse per item).</summary>
    public List<int> SelectedDistributionListIds =>
        string.IsNullOrWhiteSpace(DistributionListIds)
            ? new List<int>()
            : DistributionListIds
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, out var v) ? v : (int?)null)
                .Where(v => v.HasValue)
                .Select(v => v!.Value)
                .Distinct()
                .ToList();

    // Page properties
    public ExcelCalendarTableViewModel CalendarData { get; set; } = new();
    public bool CanEdit { get; set; }
    // Grant NameKeys that would unlock editing when the calendar is read-only; empty when CanEdit.
    // Surfaced by the read-only banner's "?" help button so the user knows which grant to request.
    public List<string> RequiredGrantNameKeys { get; set; } = new();
    // Controls visibility of the quick-entry toggle button. True if user can assign (CanEdit) OR has
    // WriteOverviewNotes grant (company-scoped, every role has it). Lets non-assigning roles type
    // free-text notes on calendar cells. Slash commands still require CanEdit via data-can-assign.
    public bool CanWriteNote { get; set; }
    // Distribution lists for the by-user "Lists" control. Filtering is open to all; CanManageLists gates the "+".
    public bool CanManageLists { get; set; }
    public List<DistributionListSummary> AvailableDistributionLists { get; set; } = new();
    public List<Molecule> AvailableMolecules { get; set; } = new();
    public List<JobType> AvailableJobTypes { get; set; } = new();
    /// <summary>The molecule's admin-defined tabs (לשונית) for the calendar tab strip. Empty = no strip.</summary>
    public List<ShiftTab> AvailableTabs { get; set; } = new();

    /// <summary>True when the active tab is a real tab whose PrioritizeCompanyUsers is on AND it has ≥1
    /// company. Drives client picker prioritization + off-tab warnings. False for "All"/zero-company tabs.</summary>
    public bool TabPrioritizeActive { get; set; }

    /// <summary>Membership-aware set of picker-candidate user ids that belong to the active tab's companies.
    /// Emitted as data-in-tab on the hidden trainee/assignee selects for client grouping. Empty unless
    /// <see cref="TabPrioritizeActive"/>.</summary>
    public HashSet<int> InTabUserIds { get; set; } = new();
    public Molecule? SelectedMolecule { get; set; }
    public JobType? SelectedJobType { get; set; }
    public int CurrentUserId { get; set; }
    public List<AppUser> Users { get; set; } = new();
    public List<AppUser> Trainees { get; set; } = new();
    public List<ShiftType> ShiftTypes { get; set; } = new();
    public Dictionary<int, string> LocalizedShiftTypeNames { get; set; } = new();
    public List<ChoreType> ChoreTypes { get; set; } = new();
    public List<OnDutyTypeConfig> DutyTypes { get; set; } = new();

    public bool IsTechMolecule { get; set; }

    /// <summary>3b: when true (per-company flag), the assign user-picker filters by DoesShifts + ShiftCategory.
    /// When false, the picker keeps its legacy behavior exactly (zero-risk default-off rollout).</summary>
    public bool CategoryEligibilityEnabled { get; set; }

    // Navigation
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string PreviousStart { get; set; } = string.Empty;
    public string NextStart { get; set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync()
    {
        // Get current user ID
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            _logger.LogError("Invalid or missing NameIdentifier claim");
            return RedirectToPage("/Error");
        }
        CurrentUserId = currentUserId;

        // Resolve the ACTIVE company (switcher-aware) so an Owner/member who switched desks defaults
        // to THAT company's molecule — not their home-company claim. Previously this read the raw
        // CompanyId claim, so a switched user landed on their HOME molecule while the rest of the
        // page (calendar body, day-notes, trainees) followed the switch.
        var companyId = _tenantResolver.GetCurrentTenantId();
        if (companyId <= 0)
        {
            _logger.LogWarning("User {UserId} has no company context", currentUserId);
            return RedirectToPage("/Error");
        }

        var userCompany = await _db.Companies
            .Include(c => c.Molecule)
            .FirstOrDefaultAsync(c => c.Id == companyId);

        if (userCompany?.MoleculeId == null)
        {
            _logger.LogWarning("User's company {CompanyId} has no molecule", companyId);
            return RedirectToPage("/Error");
        }

        // Get user's job type
        var currentUser = await _db.Users
            .Include(u => u.JobType)
            .FirstOrDefaultAsync(u => u.Id == currentUserId);

        // Set defaults for MoleculeId and JobTypeId
        if (!MoleculeId.HasValue)
        {
            MoleculeId = userCompany.MoleculeId;
        }

        if (!JobTypeId.HasValue && currentUser?.JobTypeId != null)
        {
            JobTypeId = currentUser.JobTypeId;
        }

        // Load available molecules (user has access to via grants or their own)
        await LoadAvailableMoleculesAsync(currentUserId, userCompany.MoleculeId.Value);

        // Validate selected molecule is accessible
        if (!AvailableMolecules.Any(m => m.Id == MoleculeId))
        {
            MoleculeId = userCompany.MoleculeId;
        }

        SelectedMolecule = AvailableMolecules.FirstOrDefault(m => m.Id == MoleculeId);
        IsTechMolecule = SelectedMolecule?.Type == MoleculeType.Tech;

        // 3b: resolve the per-company eligibility flag (switcher-aware tenant). Default OFF keeps the
        // assign picker byte-identical to today; ON switches the 3 UIs to category-filtered candidates.
        CategoryEligibilityEnabled = await _featureFlags.IsEnabledAsync(
            ShiftManager.Data.SeedData.FeatureFlagSeed.Flags.CategoryBasedShiftEligibility,
            userId: null, companyId: _tenantResolver.GetCurrentTenantId());

        // Tech molecules don't use JobType for shift filtering — their shift types have JobTypeId = null.
        // Force null to prevent the user's personal JobTypeId (e.g., Hakam) from filtering out Tech shifts.
        if (IsTechMolecule)
        {
            JobTypeId = null;
        }

        // Load available job types for selected molecule
        await LoadAvailableJobTypesAsync(SelectedMolecule?.Id);

        // Validate selected job type (Workforce only — Tech already set to null above)
        if (!IsTechMolecule && (!JobTypeId.HasValue || !AvailableJobTypes.Any(jt => jt.Id == JobTypeId)))
        {
            JobTypeId = AvailableJobTypes.FirstOrDefault()?.Id;
        }

        SelectedJobType = AvailableJobTypes.FirstOrDefault(jt => jt.Id == JobTypeId);

        // Calendar tabs (לשונית): (molecule, jobtype)-scoped strip + synthetic "All" pseudo-tab.
        // After this block, Tab is the EFFECTIVE tab (null = All; otherwise a real tab id in this scope).
        if (MoleculeId.HasValue)
        {
            AvailableTabs = await _tabService.GetTabsForMoleculeAsync(MoleculeId.Value, JobTypeId);
            var tabParamPresent = Request.Query.ContainsKey("Tab");
            var remembered = tabParamPresent
                ? (int?)null
                : await _tabService.GetLastTabAsync(currentUserId, MoleculeId.Value, JobTypeId);
            Tab = ResolveActiveTab(AvailableTabs, tabParamPresent, Tab, remembered);
            // Persist ONLY an explicit choice (incl. explicit All = null) so the strip remembers it.
            if (tabParamPresent)
                await _tabService.SetLastTabAsync(currentUserId, MoleculeId.Value, JobTypeId, Tab);

            // Prioritization is active only for a real tab that opts in AND has ≥1 company.
            if (Tab.HasValue)
            {
                var activeTab = AvailableTabs.FirstOrDefault(t => t.Id == Tab.Value);
                var tabCompanies = await _tabService.GetCompanyIdsForTabAsync(Tab.Value);
                TabPrioritizeActive = activeTab?.PrioritizeCompanyUsers == true && tabCompanies.Count > 0;
            }
        }
        else
        {
            AvailableTabs = new List<ShiftTab>();
            Tab = null;
        }

        // Calculate date range
        CalculateDateRange();

        // Check edit permission scoped to the selected molecule and job type (unified AssignShifts grant)
        CanEdit = await _grantService.HasGrantWithScopeAsync(currentUserId, "AssignShifts", moleculeId: MoleculeId, jobTypeId: JobTypeId);

        // Note-writing is broader than assignment: any user with WriteOverviewNotes (every role has it)
        // can type free-text on calendar cells. Check is unscoped — grant 110 is company-wide by default.
        CanWriteNote = CanEdit || await _grantService.HasGrantAsync(currentUserId, "WriteOverviewNotes");

        // When read-only, resolve which assignment grant(s) the user is missing so the calendar's
        // read-only banner can tell them exactly what to request from an administrator.
        RequiredGrantNameKeys = CanEdit
            ? new List<string>()
            : await _grantService.GetGrantNameKeysAsync("AssignShifts");

        // Distribution lists for the by-user "Lists" control. Filtering by a list needs no grant (open to all
        // viewers); CanManageLists (scoped to this molecule) gates the "+" manage button.
        if (MoleculeId.HasValue)
        {
            AvailableDistributionLists = await _distributionListService.GetListsForMoleculeAsync(MoleculeId.Value);
            CanManageLists = await _grantService.HasGrantWithScopeAsync(currentUserId, "ManageDistributionLists", moleculeId: MoleculeId);
        }

        // Build calendar data based on mode
        // JobTypeId may be null for Tech molecules — service handles nullable jobTypeId
        if (MoleculeId.HasValue)
        {
            if (Mode == "user")
            {
                await BuildUserBasedCalendarAsync(MoleculeId.Value, JobTypeId);
            }
            else
            {
                await BuildShiftBasedCalendarAsync(MoleculeId.Value, JobTypeId);
            }
        }

        // Day-scoped notes for the date-column headers, keyed to the CALENDAR this page is showing —
        // molecule + job type + tab — so every viewer sees the same notes whichever desk or molecule
        // they sit in, in both shift-mode and user-mode. MoleculeId was validated against
        // AvailableMolecules above, which is the same ShiftCalendarAccess rule both note endpoints
        // enforce; JobTypeId was validated against AvailableJobTypes, and Tab against AvailableTabs.
        //
        // Tab is already the EFFECTIVE tab after the block above (null = the synthetic "All" view), and
        // a null tab makes the read union every note of this (molecule, job type) calendar.
        if (MoleculeId.HasValue)
        {
            CalendarData.DayNotes = await _dayNoteService.GetDayNotesForCalendarAsync(
                new CalendarScope(MoleculeId.Value, JobTypeId, Tab), StartDate, EndDate);
            CalendarData.DayNotesScopeIsAllTab = !Tab.HasValue;
            // Adding a note needs CanWriteNote, not CanEdit — see the view model's remarks.
            CalendarData.CanWriteNote = CanWriteNote;
            CalendarData.CurrentUserId = currentUserId;
        }

        // Expose users for bottom-sheet dropdown (same query as BuildUserBasedCalendarAsync)
        if (MoleculeId.HasValue)
        {
            Users = await _calendarService.GetUsersForCalendarAsync(MoleculeId.Value, JobTypeId);
        }

        // Trainee picker is molecule + jobtype wide (PF12 / origin-bug fix), gated by the same molecule access
        // the calendar body already validated. Null jobtype (Tech) ⇒ every molecule trainee.
        Trainees = MoleculeId.HasValue
            ? await _traineeService.GetMoleculeTraineesAsync(MoleculeId.Value, JobTypeId)
            : new List<AppUser>();

        // Membership-aware "in this tab's companies" set for the trainee/assignee picker grouping (PF5).
        // Only computed when the active tab actually prioritizes (else every list is flat).
        if (TabPrioritizeActive && Tab.HasValue)
        {
            var pickerUserIds = Users.Select(u => u.Id)
                .Concat(Trainees.Select(t => t.Id))
                .Distinct()
                .ToList();
            InTabUserIds = await _tabService.GetInTabUserIdsAsync(Tab.Value, pickerUserIds);
        }

        // Load chore types and duty types for Quick Entry autocomplete
        if (MoleculeId.HasValue)
        {
            ChoreTypes = await _choreTypeService.GetChoreTypesForMoleculeAsync(MoleculeId.Value);
        }
        DutyTypes = await _db.OnDutyTypeConfigs
            .Where(d => d.IsActive)
            .OrderBy(d => d.TypeValue)
            .ToListAsync();

        _logger.LogInformation(
            "Shifts calendar loaded for User {UserId}, Molecule {MoleculeId}, JobType {JobTypeId}, Mode {Mode}, ViewMode {ViewMode}",
            currentUserId, MoleculeId, JobTypeId, Mode, ViewMode);

        return Page();
    }

    /// <summary>
    /// SH-01 (DEF-ROWLESS, AC 3): whether a calendar WITHOUT rows still draws its grid (the date headers only), so the
    /// header annotations stay reachable. Only with the annotation switch on (<paramref name="annotationConfig"/> is null
    /// while it is off, and then the page is exactly today's empty state) and only for a calendar the caller may view (the
    /// mode builder names no scope otherwise) — and only when the page built a calendar at all (a page without a molecule
    /// has no dates). A calendar with rows never comes here: it draws its grid as always. Static and pure so the rule is
    /// tested without rendering the page.
    /// </summary>
    public static bool RendersRowlessGrid(ExcelCalendarTableViewModel? calendar, AnnotationConfig? annotationConfig) =>
        calendar is not null
        && calendar.Rows.Count == 0
        && calendar.StartDate != default
        && calendar.EndDate >= calendar.StartDate
        && annotationConfig is { Enabled: true }
        && !string.IsNullOrEmpty(annotationConfig.ScopeKey);

    /// <summary>
    /// FX-6 (QA-02b1 D1, NT-35): whether the page says "no job types are configured for this molecule" ABOVE a grid that has rows.
    /// A Workforce molecule without job types still draws its HOME / OFFLINE rows (they belong to the molecule, not to a job type),
    /// but it has no job-type calendar, so no annotation scope exists for it: without the hint the page shows rows and nothing
    /// explains why no text or note can be added. The row-less page already carries the same message in its empty state. Only
    /// with the annotation switch on (<paramref name="annotationConfig"/> is null while it is off: today's page, byte for byte)
    /// and never for a Tech molecule (its calendar is keyed without a job type). "On" is "the page has a mode configuration", not
    /// <c>Enabled</c>: the grid component rewrites <c>Enabled</c> on that same object once it runs (false for a calendar without a
    /// scope), and this rule is asked before it. Static and pure, tested without rendering.
    /// </summary>
    public static bool ShowsNoJobTypesHint(AnnotationConfig? annotationConfig, int? moleculeId, bool isTechMolecule, int offeredJobTypes) =>
        annotationConfig is not null
        && moleculeId.HasValue
        && !isTechMolecule
        && offeredJobTypes == 0;

    /// <summary>
    /// Resolves the effective active tab. Pure + static so it is unit-testable without the DB (PF10).
    /// null = the synthetic "All" pseudo-tab. Rules:
    ///   • no tabs in scope            → All (no strip).
    ///   • ?Tab= present: real id      → that tab; 0 / deleted / foreign id → All.
    ///   • ?Tab= absent: remembered valid → restore; else (no pref / dangling / deleted) → All (UD2 default).
    /// (LTM-2's literal "first-available" is reconciled to "All" per UD2 — All is always valid + non-empty.)
    /// </summary>
    internal static int? ResolveActiveTab(
        IReadOnlyList<ShiftTab> availableTabs, bool tabParamPresent, int? requestedTab, int? rememberedTab)
    {
        if (availableTabs.Count == 0) return null;
        if (tabParamPresent)
            return (requestedTab.HasValue && requestedTab.Value != 0
                    && availableTabs.Any(t => t.Id == requestedTab.Value))
                ? requestedTab
                : (int?)null;
        return (rememberedTab.HasValue && availableTabs.Any(t => t.Id == rememberedTab.Value))
            ? rememberedTab
            : (int?)null;
    }

    private void CalculateDateRange()
    {
        // Parse start date or default to start of current week
        var today = DateOnly.FromDateTime(DateTime.Today);

        // "Next 7 days" is anchored to TODAY (today .. today+6), ignoring the Start param so it
        // always shows the coming week regardless of prior navigation. Nav arrows are inert here
        // (Prev/Next both point at today) since it is a fixed "from today" window.
        if (ViewMode == "next7")
        {
            StartDate = today;
            EndDate = today.AddDays(6);
            PreviousStart = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            NextStart = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return;
        }

        if (!string.IsNullOrEmpty(Start) && DateOnly.TryParse(Start, out var parsedDate))
        {
            StartDate = parsedDate;
        }
        else
        {
            // Default to Sunday of current week
            StartDate = GetStartOfWeek(today);
        }

        // Calculate end date based on view mode
        EndDate = ViewMode switch
        {
            "2weeks" => StartDate.AddDays(13),
            "month" => StartDate.AddDays(DateTime.DaysInMonth(StartDate.Year, StartDate.Month) - 1),
            _ => StartDate.AddDays(6) // week
        };

        // Calculate navigation dates
        var daysToMove = ViewMode switch
        {
            "2weeks" => 14,
            "month" => DateTime.DaysInMonth(StartDate.Year, StartDate.Month),
            _ => 7
        };

        PreviousStart = StartDate.AddDays(-daysToMove).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        NextStart = StartDate.AddDays(daysToMove).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static DateOnly GetStartOfWeek(DateOnly date)
    {
        int daysFromSunday = (int)date.DayOfWeek;
        return date.AddDays(-daysFromSunday);
    }

    private async Task LoadAvailableMoleculesAsync(int userId, int userMoleculeId)
    {
        // Grant-based scope resolution (Project → Area → Molecule → Company → Self) plus the user's own
        // molecule, active only. Shared with the day-note write endpoint so the calendars a user can
        // see and the calendars they can annotate are decided by one rule.
        var moleculeIds = await ShiftCalendarAccess.GetViewableMoleculeIdsAsync(
            _db, _grantService, userId, userMoleculeId);

        AvailableMolecules = await _db.Molecules
            .Where(m => moleculeIds.Contains(m.Id))
            .OrderBy(m => m.DisplayName)
            .ToListAsync();
    }

    private async Task LoadAvailableJobTypesAsync(int? moleculeId)
    {
        if (!moleculeId.HasValue)
        {
            AvailableJobTypes = new List<JobType>();
            return;
        }

        AvailableJobTypes = await _jobTypeService.GetJobTypesForMoleculeAsync(moleculeId.Value);
    }

    private static readonly IReadOnlySet<int> NoShiftTypeIds = new HashSet<int>();

    /// <summary>
    /// PT-07: the ids of the shift types the viewer's CURRENT desk hides from its calendars ("Hide from my calendar", PD-4). Empty - and
    /// the store is not even read - unless the annotations switch is on and the visibility service is wired, so with the switch off the
    /// page is exactly what it was before the feature existed.
    /// </summary>
    private async Task<IReadOnlySet<int>> HiddenShiftTypeIdsAsync()
    {
        if (_deskVisibility is null || _annotationFeature is null || !await _annotationFeature.IsEnabledAsync())
            return NoShiftTypeIds;
        return await _deskVisibility.GetHiddenShiftTypeIdsAsync();
    }

    /// <summary>
    /// PT-07: the shift types that must still render although the desk hides them: those with a person assigned in the (draft-overlaid)
    /// assignments of the viewed period, and those the viewer's draft stages a cell of (even a cleared one: the staged removal of the
    /// last assignment must not make the row vanish under the draft).
    /// </summary>
    private HashSet<int> ShiftTypeIdsWithAnAssignment(IEnumerable<ShiftAssignment> assignments)
        => assignments
            .Where(a => a.UserId.HasValue || a.TraineeUserId.HasValue)
            .Select(a => a.ShiftInstance.ShiftTypeId)
            .Concat(_stagedShiftTypeIds)
            .ToHashSet();

    // internal (not private) so ShiftsShiftTypeParityTests can compare its rows with the annotation anchor
    // validator's (FND-01) — same precedent as BuildUserRow / BuildCategoryGroupedRowsAsync below.
    internal async Task BuildShiftBasedCalendarAsync(int moleculeId, int? jobTypeId)
    {
        // Resolve areaId for area-scoped shift inclusion
        var areaId = await _db.Molecules
            .Where(m => m.Id == moleculeId)
            .Select(m => m.AreaId)
            .FirstOrDefaultAsync();

        // Get shift types: molecule-scoped + area-scoped overlay, the calendar's job type or shared (null) —
        // the one rule in ShiftCalendarQueries, shared with the annotation anchor validator (FND-01).
        // No query filter on ShiftType — scope-based visibility now
        var shiftTypeQuery = ShiftCalendarQueries.ShiftTypesForCalendar(_db.ShiftTypes, moleculeId, areaId, jobTypeId);
        var wholeCalendarQuery = shiftTypeQuery; // F-A (D23): the calendar's full set, before a tab narrows it

        // Tab (לשונית): a real tab shows its selected shift types; empty selection = all job-type shifts.
        // "All" (Tab == null) applies no restriction. HOME/OFFLINE presence ALWAYS renders on every tab (PF7);
        // so do the shared null-JobTypeId rows on a job-typed calendar (not on Tech, where the explicit set
        // governs). That rule lives once, in IShiftTabService.GetShiftTypeTabMapAsync; Tab is an active tab of
        // this (molecule, jobtype) here (resolved against AvailableTabs in OnGetAsync), so the map holds it.
        if (Tab.HasValue)
        {
            var tabShiftTypeIds = ShiftCalendarQueries.ShiftTypeIdsOnTab(
                await _tabService.GetShiftTypeTabMapAsync(moleculeId, jobTypeId), Tab.Value);
            shiftTypeQuery = shiftTypeQuery.Where(st => tabShiftTypeIds.Contains(st.Id));
        }

        var shiftTypes = (await shiftTypeQuery
            .OrderBy(st => st.Start)
            .ToListAsync())
            .OrderBy(st => st.Start)
            .ThenBy(st => st.NameEn ?? st.Key)
            .ToList();

        // Expose shift types for user-mode bottom-sheet dropdown
        ShiftTypes = shiftTypes;

        // Get shift instances and assignments
        var instances = await _calendarService.GetShiftInstancesAsync(moleculeId, jobTypeId, StartDate, EndDate);
        var assignments = await _calendarService.GetAssignmentsAsync(moleculeId, jobTypeId, StartDate, EndDate);
        // Draft Mode: overlay the viewer's private staged changes onto the live assignments for rendering.
        assignments = await ApplyDraftOverlayAsync(assignments, instances, moleculeId, jobTypeId);

        // PT-07 (R164): the viewer's desk hides some shift types: they are not rows here unless they carry an assignment in the viewed period
        // (live or staged in the draft just overlaid). Only this page's grid is narrowed: the annotation validators and the tab map read
        // the unfiltered set above, so a note on a hidden row stays valid. Empty set (switch off, nothing hidden) = no change at all.
        var shiftTypesOfTheTab = shiftTypes; // F-A (D23): before the desk hide and Just mine narrow it below
        var hiddenShiftTypeIds = await HiddenShiftTypeIdsAsync();
        if (hiddenShiftTypeIds.Count > 0)
        {
            var carriesAnAssignment = ShiftTypeIdsWithAnAssignment(assignments);
            shiftTypes = shiftTypes
                .Where(st => !hiddenShiftTypeIds.Contains(st.Id) || carriesAnAssignment.Contains(st.Id))
                .ToList();
            ShiftTypes = shiftTypes;
        }

        // "Just mine" (PT-04; the by-person view filters its people, here the unit is the chip). It runs AFTER the Draft overlay, which
        // puts everybody staged into a touched cell back. A shift type with none of the viewer's chips this period has no row, so the
        // rows, the category groups (built from the rows below) and their counts follow; a cell keeps its real head-count (Capacity
        // mode counts the people on it, not the chips drawn), so that count is read from the unfiltered list.
        var capacityAssignments = assignments;
        if (JustMine)
        {
            assignments = ShiftsCalendarFilters.MineOnly(assignments, CurrentUserId).ToList();
            var shiftTypeIdsWithMine = assignments.Select(a => a.ShiftInstance.ShiftTypeId).ToHashSet();
            shiftTypes = shiftTypes.Where(st => shiftTypeIdsWithMine.Contains(st.Id)).ToList();
        }

        // Get text entries + overview notes for overlay badges in shift-based view (cross-company via IgnoreQueryFilters)
        var assignedUserIds = assignments.Where(a => a.UserId.HasValue).Select(a => a.UserId!.Value).Distinct();
        var allEntriesWithType = await _textEntryService.GetForUsersAndDateRangeWithTypeAsync(assignedUserIds, StartDate, EndDate);
        // Split into text entries (for existing 📝 badge) and overview notes (for new 📋 badge)
        var textEntries = allEntriesWithType.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value
                .Where(e => e.EntryType == CalendarTextEntryType.QuickEntry)
                .Select(e => (e.Id, e.Text))
                .ToList())
            .Where(kvp => kvp.Value.Count > 0)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        // SECURITY: Only show overview notes from the viewer's own company (notes are company-scoped)
        var viewerCompanyId = _tenantResolver.GetCurrentTenantId();
        // LEG-02: the rule lives in one place now (the viewer's desk, the first on a duplicate) and names the id of that entry too.
        var loadedOverviewNotes = LegacyOverviewNotes.Collect(allEntriesWithType, viewerCompanyId);
        var overviewNotes = loadedOverviewNotes.Texts;
        OverviewNoteIds = loadedOverviewNotes.Ids;

        // Look up company names for company-scoped shift types (molecule mode shows cross-company shifts)
        var companyIds = shiftTypes
            .Where(st => st.CompanyId.HasValue)
            .Select(st => st.CompanyId!.Value)
            .Distinct()
            .ToList();
        var companyNames = companyIds.Count > 0
            ? (await _db.Companies.IgnoreQueryFilters()
                .Where(c => companyIds.Contains(c.Id))
                .ToListAsync())
                .ToDictionary(c => c.Id, c => c.LocalizedName)
            : new Dictionary<int, string>();

        // Build rows - one per shift type
        var rows = new List<ExcelCalendarRow>();
        var companyId = _tenantResolver.GetCurrentTenantId();
        var currentCulture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        var localizedNames = new Dictionary<int, string>();
        var typeColorLegend = new List<ShiftTypeLegendEntry>();
        foreach (var shiftType in shiftTypes)
        {
            var localizedName = await _companyLocalizationService.ResolveShiftTypeNameAsync(
                shiftType, companyId, currentCulture);
            localizedNames[shiftType.Id] = localizedName;

            // Plan 11 (A2): a CUSTOM type that carries a colour fills its name cell and every chip with it (null for every other type, whatever
            // RowColor holds: HOME, the built-in keys, OFFLINE and the Tech types keep their look).
            var typeColor = ShiftTypeColors.CustomColor(shiftType);
            if (typeColor is not null)
                typeColorLegend.Add(new ShiftTypeLegendEntry(localizedName, typeColor));

            var row = new ExcelCalendarRow
            {
                Id = $"shift-{shiftType.Id}",
                Label = FormattableString.Invariant($"{localizedName} ({shiftType.Start:HH:mm}-{shiftType.End:HH:mm})"),
                Color = shiftType.RowColor,
                TypeColor = typeColor,
                TypeText = ShiftTypeColors.TextOn(typeColor),
                CompanyName = shiftType.CompanyId.HasValue ? companyNames.GetValueOrDefault(shiftType.CompanyId.Value) : null,
                // Functional category grouping (e.g. "Yekev"); null = uncategorized.
                GroupId = shiftType.CategoryId.HasValue ? $"category-{shiftType.CategoryId.Value}" : null,
                // SH-01 (PDR-10): this row is ALSO drawn by another Shifts calendar — a type without a job type on a
                // job-typed calendar (every job-type calendar of the molecule draws it; a Tech calendar is its molecule's
                // only one), or an area-wide type (every molecule of the area draws it). Its annotations are per calendar
                // and per tab; the grid marks the row so the editor can say "this calendar" / "this tab". Rendered only
                // inside the annotation surface: with the switch off it changes nothing.
                SharedAcrossCalendars = shiftType.Scope == ShiftScope.Area || (jobTypeId.HasValue && shiftType.JobTypeId == null)
            };

            // Build cells for each date
            row.Cells = BuildCellsForShiftType(shiftType.Id, instances, assignments, textEntries, overviewNotes, capacityAssignments);
            // Every chip of the row is a shift of this type (a staged draft chip included: the overlay puts it into the same cell).
            if (typeColor is not null)
            {
                foreach (var chip in row.Cells.Values.SelectMany(c => c.Assignments))
                {
                    chip.TypeFill = typeColor;
                    chip.TypeText = row.TypeText;
                }
            }
            rows.Add(row);
        }
        LocalizedShiftTypeNames = localizedNames;

        // Group the by-shift view by category — but only when at least one shift type is actually
        // categorized, so molecules not yet using categories keep the flat layout.
        // The tab's OWN categories (not shared with other tabs) group the rows its shift types are put in; a row in one belongs to it, not to the
        // shift type's shared category. No tab, or a tab without own categories = exactly the shared grouping.
        var tabOwnCategories = Tab.HasValue
            ? await _tabService.GetOwnCategoriesForTabAsync(Tab.Value) ?? new List<TabOwnCategory>()
            : new List<TabOwnCategory>();
        ApplyTabOwnCategories(rows, tabOwnCategories);
        var shiftGroups = await BuildShiftCategoryGroupsAsync(moleculeId, rows, tabOwnCategories);

        CalendarData = new ExcelCalendarTableViewModel
        {
            StartDate = StartDate,
            EndDate = EndDate,
            ViewMode = ViewMode,
            IsReadOnly = !CanEdit,
            CanEnterTimeOff = CanEdit,
            CalendarType = "shifts",
            Rows = rows,
            Groups = shiftGroups,
            RequiredGrantNameKeys = RequiredGrantNameKeys
        };
        // Plan 11 (A2, A.3.7): the colour key = the coloured custom types whose row is drawn (the desk-hidden and Just-mine-narrowed set), in row order.
        CalendarData.TypeColorLegend = typeColorLegend;
        CalendarData.RowOrderDefaults = await ShiftRowOrderDefaultsAsync(moleculeId, wholeCalendarQuery, shiftTypesOfTheTab, rows, shiftGroups, tabOwnCategories);
        CalendarData.RowMode = "Shifts";
        CalendarData.AnnotationConfig = AnnotationConfig.ForShifts(moleculeId, jobTypeId, Tab);
        CalendarData.DraftSessionId = ActiveDraftId;
        // +1 for the <thead> column-header row so aria-rowcount matches ARIA 1.2 §6.6.4
        // (rowcount includes ALL <tr> elements, not just <tbody> rows).
        CalendarData.TotalRows = CalendarData.Rows.Count + (CalendarData.Groups?.Count ?? 0) + 1;
        CalendarData.RowOrderContextKey = $"shifts:{moleculeId}:{jobTypeId}:shift";
        // Deliberately WITHOUT the row-mode suffix: the date columns are the same columns in both
        // modes, so a width the user set in shift mode should still apply in user mode.
        CalendarData.ColumnWidthContextKey = $"shifts:{moleculeId}:{jobTypeId}";
    }

    // internal (not private) for ShiftsShiftTypeParityTests (FND-01), like BuildShiftBasedCalendarAsync above.
    internal async Task BuildUserBasedCalendarAsync(int moleculeId, int? jobTypeId)
    {
        // Resolve areaId for area-scoped shift inclusion
        var userAreaId = await _db.Molecules
            .Where(m => m.Id == moleculeId)
            .Select(m => m.AreaId)
            .FirstOrDefaultAsync();

        // Load shift types: molecule-scoped + area-scoped overlay (ShiftCalendarQueries, as by-shift).
        var shiftTypeQuery = ShiftCalendarQueries.ShiftTypesForCalendar(_db.ShiftTypes, moleculeId, userAreaId, jobTypeId);

        // The tab map (shift type → active tabs it renders on) drives the tab's shift-type list, the cross-over
        // roster and per-cell ghosting below. It is always built so per-cell ghosting resolves; when Tab is
        // null/All, ShiftIsOnActiveTab short-circuits to true.
        _tabOfShiftType = await _tabService.GetShiftTypeTabMapAsync(moleculeId, jobTypeId);

        // Categories the active tab ticks: the By Person accordions follow them (only those categories draw an accordion; everybody else
        // stays under their desk). A view setting only - the roster, the cross-over rule and who may be assigned are unchanged. Null
        // (no tab, or a tab that ticks no category) = every category, as before.
        IReadOnlySet<int>? tabCategoryIds = null;
        if (Tab.HasValue)
        {
            var ticked = await _tabService.GetCategoryIdsForTabAsync(Tab.Value);
            if (ticked.Count > 0)
                tabCategoryIds = ticked;
        }

        // Tab (לשונית): the assign bottom-sheet's shift-type dropdown offers the tab's + shared/HOME/OFFLINE
        // shifts (empty selection = all) — the same tab view as by-shift, from the same map.
        HashSet<int>? tabShiftTypeIds = null;
        if (Tab.HasValue)
        {
            tabShiftTypeIds = ShiftCalendarQueries.ShiftTypeIdsOnTab(_tabOfShiftType, Tab.Value);
            shiftTypeQuery = shiftTypeQuery.Where(st => tabShiftTypeIds.Contains(st.Id));
        }

        var shiftTypesOfTheCalendar = (await shiftTypeQuery
            .OrderBy(st => st.Start)
            .ToListAsync())
            .OrderBy(st => st.Start)
            .ThenBy(st => st.NameEn ?? st.Key)
            .ToList();

        // PT-07 (R164): the types the viewer's desk hides leave the list that feeds the assign suggestions and Quick Entry; the chips of
        // their existing assignments are untouched (their names below are still resolved from the full list). Empty set = no change.
        var hiddenShiftTypeIds = await HiddenShiftTypeIdsAsync();
        ShiftTypes = hiddenShiftTypeIds.Count == 0
            ? shiftTypesOfTheCalendar
            : shiftTypesOfTheCalendar.Where(st => !hiddenShiftTypeIds.Contains(st.Id)).ToList();

        // Get users for this molecule/job type
        var users = await _calendarService.GetUsersForCalendarAsync(moleculeId, jobTypeId);
        var wholeRoster = users; // F-A (D23): before Just mine and the tab roster narrow it

        // Filter to just current user if "Just Mine" is enabled
        if (JustMine)
        {
            users = users.Where(u => u.Id == CurrentUserId).ToList();
        }

        // Get shift instances and assignments
        var instances = await _calendarService.GetShiftInstancesAsync(moleculeId, jobTypeId, StartDate, EndDate);
        var assignments = await _calendarService.GetAssignmentsAsync(moleculeId, jobTypeId, StartDate, EndDate);
        // Draft Mode: overlay the viewer's private staged changes onto the live assignments for rendering.
        assignments = await ApplyDraftOverlayAsync(assignments, instances, moleculeId, jobTypeId);

        // Tab (לשונית) roster: base = the tab's companies (empty selection = whole molecule) ∪ cross-over
        // (anyone assigned to a shift type the active tab shows, INCLUDING staged draft assignments — computed
        // AFTER the draft overlay). A person can appear on multiple tabs. The tab NEVER narrows
        // conflict/rest/hours/fairness — those see the full shift set. The membership rule is
        // ShiftCalendarQueries.IsOnTabRoster, shared with the annotation anchor validator (FND-01); a person also
        // counts on the tab of a desk they hold a live membership of, as in the tab picker (plan 11 C2, gap 5).
        if (Tab is int activeTab && tabShiftTypeIds != null)
        {
            var tabCompanies = await _tabService.GetCompanyIdsForTabAsync(activeTab);
            // L31: only a type the tab can choose pulls a person onto it; HOME, OFFLINE and the shared types show on every tab (PF7) but
            // pull nobody (a generated home rotation would otherwise list every person of a home type on every tab).
            var pullingTypeIds = shiftTypesOfTheCalendar
                .Where(st => ShiftCalendarQueries.PullsOntoTab(jobTypeId, st.JobTypeId, st.Key))
                .Select(st => st.Id)
                .ToHashSet();
            var crossOver = assignments
                .Where(a => a.UserId.HasValue && a.ShiftInstance != null
                    && pullingTypeIds.Contains(a.ShiftInstance.ShiftTypeId))
                .Select(a => a.UserId!.Value)
                .ToHashSet();
            // One read for the whole roster, only the tab's desks (none to read when the tab names no desk: everyone stays).
            var memberDesks = new Dictionary<int, HashSet<int>>();
            if (tabCompanies.Count > 0)
            {
                // SECURITY-AUDITED: SAFE — CompanyMembership carries no tenant filter (it is read before a desk is chosen);
                // the read is bounded to the roster's own user ids (people already on this molecule's roster) and to the
                // active tab's desks, live rows only, so it can neither add a person to the molecule nor read another desk.
                var memberships = await ShiftCalendarQueries
                    .LiveMembershipsInDesks(_db.CompanyMemberships.IgnoreQueryFilters(), users.Select(u => u.Id).ToList(), tabCompanies)
                    .Select(m => new { m.UserId, m.CompanyId })
                    .ToListAsync();
                memberDesks = memberships
                    .GroupBy(m => m.UserId)
                    .ToDictionary(g => g.Key, g => g.Select(m => m.CompanyId).ToHashSet());
            }
            var noDesks = new HashSet<int>();
            users = users
                .Where(u => ShiftCalendarQueries.IsOnTabRoster(tabCompanies, u.CompanyId,
                    memberDesks.GetValueOrDefault(u.Id, noDesks), crossOver.Contains(u.Id)))
                .ToList();
        }

        // Get overlays (vacation, chores, on-duty)
        var overlays = await _calendarService.GetOverlaysAsync(moleculeId, StartDate, EndDate);

        // Get text entries + overview notes for user-mode cells (cross-company via IgnoreQueryFilters)
        var userIds = users.Select(u => u.Id);
        var allUserEntriesWithType = await _textEntryService.GetForUsersAndDateRangeWithTypeAsync(userIds, StartDate, EndDate);
        // Split into text entries (chips with ×) and overview notes (read-only 📋 chips)
        var textEntries = allUserEntriesWithType.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value
                .Where(e => e.EntryType == CalendarTextEntryType.QuickEntry)
                .Select(e => (e.Id, e.Text))
                .ToList())
            .Where(kvp => kvp.Value.Count > 0)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        // SECURITY: Only show overview notes from the viewer's own company (notes are company-scoped)
        var companyId = _tenantResolver.GetCurrentTenantId();
        // LEG-02: the rule lives in one place now (the viewer's desk, the first on a duplicate) and names the id of that entry too.
        var loadedOverviewNotes = LegacyOverviewNotes.Collect(allUserEntriesWithType, companyId);
        var overviewNotes = loadedOverviewNotes.Texts;
        OverviewNoteIds = loadedOverviewNotes.Ids;

        // Pre-resolve localized names for all shift types (used in user-mode cells)
        var culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        var localizedShiftNames = new Dictionary<int, string>();
        foreach (var st in shiftTypesOfTheCalendar)
        {
            localizedShiftNames[st.Id] = await _companyLocalizationService.ResolveShiftTypeNameAsync(st, companyId, culture);
        }
        LocalizedShiftTypeNames = localizedShiftNames;

        // Build rows - one per user
        var rows = new List<ExcelCalendarRow>();
        List<ExcelCalendarGroup>? groups = null;

        if (SelectedDistributionListIds.Any())
        {
            // Distribution lists are a SEPARATE, user-driven arrangement tool. When lists are selected they
            // override category grouping: one collapsible section per selected list (cross-company), + "Other".
            (rows, groups) = await BuildListGroupedRowsAsync(
                users, SelectedDistributionListIds, moleculeId, instances, assignments, overlays, localizedShiftNames, textEntries, overviewNotes);
        }
        else
        {
            // Default (all molecule types): group by ShiftCategory. Users with DoesShifts=true appear under
            // EACH of their categories (mirrored rows); everyone else falls under their Company header. This
            // is the single grouping engine that superseded the old PrimaryShiftType/tech + flat paths.
            (rows, groups) = await BuildCategoryGroupedRowsAsync(
                users, moleculeId, instances, assignments, overlays, localizedShiftNames, textEntries, overviewNotes, tabCategoryIds);
        }

        CalendarData = new ExcelCalendarTableViewModel
        {
            StartDate = StartDate,
            EndDate = EndDate,
            ViewMode = ViewMode,
            IsReadOnly = !CanEdit,
            CanEnterTimeOff = CanEdit,
            CalendarType = "shifts",
            Rows = rows,
            Groups = groups,
            RequiredGrantNameKeys = RequiredGrantNameKeys
        };
        // Plan 11 (A2, A.3.7): the colour key = the coloured custom types that have a chip on the grid (a person's row can mirror under several
        // categories: one entry per type), in the order of the calendar's shift types, named exactly as their chips are.
        var typeOrder = shiftTypesOfTheCalendar.Select((st, index) => (st.Id, index)).ToDictionary(x => x.Id, x => x.index);
        CalendarData.TypeColorLegend = rows
            .SelectMany(r => r.Cells.Values).SelectMany(c => c.Assignments)
            .Where(a => a.ShiftTypeId.HasValue && a.TypeFill is not null)
            .GroupBy(a => a.ShiftTypeId!.Value)
            .Select(g => (Order: typeOrder.GetValueOrDefault(g.Key, int.MaxValue), Entry: new ShiftTypeLegendEntry(g.First().Name, g.First().TypeFill!)))
            .OrderBy(x => x.Order).ThenBy(x => x.Entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.Entry)
            .ToList();
        // BuildUserBasedCalendarAsync only runs when Mode == "user" (see OnGet routing).
        if (users.Count != wholeRoster.Count)
            CalendarData.RowOrderDefaults = await UserRowOrderDefaultsAsync(wholeRoster, moleculeId, rows, groups, tabCategoryIds);
        CalendarData.RowMode = "Users";
        CalendarData.AnnotationConfig = AnnotationConfig.ForShifts(moleculeId, jobTypeId, Tab);
        CalendarData.DraftSessionId = ActiveDraftId;
        // +1 for the <thead> column-header row (ARIA 1.2 §6.6.4).
        CalendarData.TotalRows = CalendarData.Rows.Count + (CalendarData.Groups?.Count ?? 0) + 1;
        CalendarData.RowOrderContextKey = $"shifts:{moleculeId}:{jobTypeId}:user";
        CalendarData.ColumnWidthContextKey = $"shifts:{moleculeId}:{jobTypeId}";
    }

    /// <summary>
    /// F-A (D23): the full default order of the By Shift grid when the view that is shown is narrower than the calendar (Just mine, a tab, a
    /// shift type the desk hides), else null. The rows and groups of the whole calendar are the page's own category grouping over its whole
    /// set of shift types (only ids and order are read, so the rows are bare); the shown view is whatever the page drew.
    /// </summary>
    private async Task<Dictionary<string, List<string>>?> ShiftRowOrderDefaultsAsync(
        int moleculeId, IQueryable<ShiftType> wholeCalendarQuery, List<ShiftType> shiftTypesOfTheTab,
        List<ExcelCalendarRow> shownRows, List<ExcelCalendarGroup>? shownGroups, IReadOnlyList<TabOwnCategory>? tabOwnCategories = null)
    {
        // With a tab the rows it leaves out are loaded here: the same query and order, without the tab.
        var whole = Tab.HasValue
            ? (await wholeCalendarQuery.OrderBy(st => st.Start).ToListAsync())
                .OrderBy(st => st.Start).ThenBy(st => st.NameEn ?? st.Key).ToList()
            : shiftTypesOfTheTab;
        if (whole.Count == shownRows.Count)
            return null; // one row per shift type: every one is shown

        var wholeRows = whole.Select(st => new ExcelCalendarRow
        {
            Id = $"shift-{st.Id}",
            GroupId = st.CategoryId.HasValue ? $"category-{st.CategoryId.Value}" : null
        }).ToList();
        ApplyTabOwnCategories(wholeRows, tabOwnCategories);
        var wholeGroups = await BuildShiftCategoryGroupsAsync(moleculeId, wholeRows, tabOwnCategories);
        return CalendarRowOrderDefaults.WhenPartial(wholeRows, wholeGroups, shownRows, shownGroups);
    }

    /// <summary>
    /// F-A (D23): the full default order of the By Person grid when Just mine or the tab roster narrows it, else null: the rows and groups the
    /// page's own grouping (distribution lists or categories) builds for the WHOLE roster, with no cell data (only ids and order are read).
    /// </summary>
    private async Task<Dictionary<string, List<string>>?> UserRowOrderDefaultsAsync(
        List<AppUser> wholeRoster, int moleculeId, List<ExcelCalendarRow> shownRows, List<ExcelCalendarGroup>? shownGroups,
        IReadOnlySet<int>? tabCategoryIds = null)
    {
        var (wholeRows, wholeGroups) = SelectedDistributionListIds.Any()
            ? await BuildListGroupedRowsAsync(wholeRoster, SelectedDistributionListIds, moleculeId,
                new(), new(), new(), new(), new(), new())
            : await BuildCategoryGroupedRowsAsync(wholeRoster, moleculeId,
                new(), new(), new(), new(), new(), new(), tabCategoryIds);
        return CalendarRowOrderDefaults.WhenPartial(wholeRows, wholeGroups, shownRows, shownGroups);
    }

    /// <summary>
    /// Builds collapsible sections for the by-user calendar — one section per selected distribution list,
    /// filtered to that list's members present in the loaded (molecule + jobType) <paramref name="users"/> set.
    /// A user in multiple selected lists appears once per section; the duplicate data-row-id is intentional and
    /// safe (the calendar resolves interactions from the data-row-id attribute on the clicked cell, not a DOM id).
    /// Reuses the same ExcelCalendarGroup rendering as the by-company / by-shift-type sections.
    /// </summary>
    // internal (not private) so UserRowExtrasWiringTests can pin the hometype sub-label / qualification chip on both sections.
    internal async Task<(List<ExcelCalendarRow> rows, List<ExcelCalendarGroup> groups)> BuildListGroupedRowsAsync(
        List<AppUser> users,
        List<int> selectedListIds,
        int moleculeId,
        List<ShiftInstance> instances,
        List<ShiftAssignment> assignments,
        Dictionary<(int UserId, DateOnly Date), FyiOverlayData> overlays,
        Dictionary<int, string> localizedShiftNames,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> textEntries,
        Dictionary<(int UserId, DateOnly Date), string> overviewNotes)
    {
        var rows = new List<ExcelCalendarRow>();
        var groups = new List<ExcelCalendarGroup>();

        // Lists with their member IDs (molecule-scoped, ordered by name). Cross-company members are expected.
        var lists = await _distributionListService.GetListsWithMembersAsync(selectedListIds, moleculeId);
        if (lists.Count == 0)
            return (rows, groups);

        // Only members present in the loaded user set are shown (respects active + jobType filtering upstream).
        var usersById = users.ToDictionary(u => u.Id);

        // The hometype sub-label and the qualification chip of every row, in one query for the whole grid.
        var extrasMap = await UserRowExtrasBuilder.BuildAsync(_db, users, moleculeId);

        // Company names for the per-row company badge (lists span companies within the molecule).
        // SECURITY-AUDITED: SAFE — scoped to CompanyIds of the molecule-derived user set.
        var companyIds = users.Select(u => u.CompanyId).Distinct().ToList();
        var companyLookup = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => companyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.LocalizedName);

        // Tracks every user already placed under a selected list, so the trailing "Other" group can hold
        // everyone else. The view is a PARTITION of all loaded users (selected lists + Other), not a filter
        // down to list members — selecting lists divides the calendar, it never hides non-members. (Issue: lists)
        var placedUserIds = new HashSet<int>();

        int sortOrder = 0;
        foreach (var list in lists)
        {
            var groupId = $"dl-{list.Id}";

            // Members present in this view, ordered by display name (consistent with GetUsersForCalendarAsync).
            var members = list.MemberUserIds
                .Where(usersById.ContainsKey)
                .Select(id => usersById[id])
                .OrderBy(u => u.DisplayName)
                .ToList();

            foreach (var m in members)
                placedUserIds.Add(m.Id);

            groups.Add(new ExcelCalendarGroup
            {
                Id = groupId,
                Name = list.Name,
                SortOrder = sortOrder++,
                MemberCount = members.Count
            });

            foreach (var user in members)
            {
                // Keep Id = "user-{id}" so calendar interactions resolve the user correctly even when the same
                // user appears under multiple selected lists (duplicate data-row-id is safe — attribute, not DOM id).
                var extras = UserRowExtrasBuilder.For(extrasMap, user.Id);
                var row = new ExcelCalendarRow
                {
                    Id = $"user-{user.Id}",
                    Label = user.DisplayName,
                    SubLabel = extras.HomeTypeLabel,
                    Qualification = extras.Qualification,
                    GroupId = groupId,
                    CompanyName = companyLookup.GetValueOrDefault(user.CompanyId)
                };
                row.Cells = BuildCellsForUser(user.Id, instances, assignments, overlays, localizedShiftNames, textEntries, overviewNotes);

                var userShiftWindows = assignments
                    .Where(a => a.UserId == user.Id && a.ShiftInstance.WorkDate >= StartDate && a.ShiftInstance.WorkDate <= EndDate && !a.ShiftInstance.ShiftType.IsHome && !a.ShiftInstance.ShiftType.IsOffline)
                    .Select(a => TimeHelpers.GetShiftWindow(a.ShiftInstance.ShiftType, a.ShiftInstance.WorkDate))
                    .OrderBy(w => w.start)
                    .ToList();
                row.WeeklyHours = TimeHelpers.MergeAndSumHours(userShiftWindows);
                // #8: Total column now shows a shift COUNT, not summed hours. Same IsHome/IsOffline
                // exclusion as WeeklyHours above (WeeklyHours retained, no longer rendered by the column).
                row.ShiftCount = assignments.Count(a => a.UserId == user.Id
                    && a.ShiftInstance.WorkDate >= StartDate && a.ShiftInstance.WorkDate <= EndDate
                    && !a.ShiftInstance.ShiftType.IsHome && !a.ShiftInstance.ShiftType.IsOffline);
                rows.Add(row);
            }
        }

        // Trailing "Other" section: every loaded user not in any selected list, so the calendar shows ALL
        // users divided by lists rather than filtering down to list members. Omitted when everyone is listed.
        var otherUsers = users
            .Where(u => !placedUserIds.Contains(u.Id))
            .OrderBy(u => u.DisplayName)
            .ToList();
        if (otherUsers.Count > 0)
        {
            const string otherGroupId = "dl-other";
            groups.Add(new ExcelCalendarGroup
            {
                Id = otherGroupId,
                Name = _localizer["DistributionList_OtherGroup"],
                SortOrder = sortOrder++,
                MemberCount = otherUsers.Count
            });

            foreach (var user in otherUsers)
            {
                var extras = UserRowExtrasBuilder.For(extrasMap, user.Id);
                var row = new ExcelCalendarRow
                {
                    Id = $"user-{user.Id}",
                    Label = user.DisplayName,
                    SubLabel = extras.HomeTypeLabel,
                    Qualification = extras.Qualification,
                    GroupId = otherGroupId,
                    CompanyName = companyLookup.GetValueOrDefault(user.CompanyId)
                };
                row.Cells = BuildCellsForUser(user.Id, instances, assignments, overlays, localizedShiftNames, textEntries, overviewNotes);

                var userShiftWindows = assignments
                    .Where(a => a.UserId == user.Id && a.ShiftInstance.WorkDate >= StartDate && a.ShiftInstance.WorkDate <= EndDate && !a.ShiftInstance.ShiftType.IsHome && !a.ShiftInstance.ShiftType.IsOffline)
                    .Select(a => TimeHelpers.GetShiftWindow(a.ShiftInstance.ShiftType, a.ShiftInstance.WorkDate))
                    .OrderBy(w => w.start)
                    .ToList();
                row.WeeklyHours = TimeHelpers.MergeAndSumHours(userShiftWindows);
                // #8: Total column now shows a shift COUNT, not summed hours. Same IsHome/IsOffline
                // exclusion as WeeklyHours above (WeeklyHours retained, no longer rendered by the column).
                row.ShiftCount = assignments.Count(a => a.UserId == user.Id
                    && a.ShiftInstance.WorkDate >= StartDate && a.ShiftInstance.WorkDate <= EndDate
                    && !a.ShiftInstance.ShiftType.IsHome && !a.ShiftInstance.ShiftType.IsOffline);
                rows.Add(row);
            }
        }

        return (rows, groups);
    }

    /// <summary>
    /// Builds a single by-user calendar row (cells + weekly hours), shared by every by-user grouping
    /// strategy. <paramref name="groupId"/> places it under a collapsible section; <paramref name="companyName"/>
    /// drives the per-row company badge (null to suppress, e.g. inside a company group where it is redundant).
    /// </summary>
    // internal (not private) so the by-user ShiftCount unit test can invoke it directly
    // (InternalsVisibleTo configured) — same precedent as BuildChoreCategoryGroupedRowsAsync in Chores.cshtml.cs.
    internal ExcelCalendarRow BuildUserRow(
        AppUser user,
        string? groupId,
        string? companyName,
        string? subLabel,
        List<ShiftInstance> instances,
        List<ShiftAssignment> assignments,
        Dictionary<(int UserId, DateOnly Date), FyiOverlayData> overlays,
        Dictionary<int, string> localizedShiftNames,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> textEntries,
        Dictionary<(int UserId, DateOnly Date), string> overviewNotes,
        UserRowExtras? extras = null)
    {
        var row = new ExcelCalendarRow
        {
            Id = $"user-{user.Id}",
            Label = user.DisplayName,
            SubLabel = subLabel ?? extras?.HomeTypeLabel,
            Qualification = extras?.Qualification,
            GroupId = groupId,
            CompanyName = companyName
        };
        row.Cells = BuildCellsForUser(user.Id, instances, assignments, overlays, localizedShiftNames, textEntries, overviewNotes);

        var userShiftWindows = assignments
            .Where(a => a.UserId == user.Id && a.ShiftInstance.WorkDate >= StartDate && a.ShiftInstance.WorkDate <= EndDate && !a.ShiftInstance.ShiftType.IsHome && !a.ShiftInstance.ShiftType.IsOffline)
            .Select(a => TimeHelpers.GetShiftWindow(a.ShiftInstance.ShiftType, a.ShiftInstance.WorkDate))
            .OrderBy(w => w.start)
            .ToList();
        row.WeeklyHours = TimeHelpers.MergeAndSumHours(userShiftWindows);
        // #8: Total column now shows a shift COUNT, not summed hours. Same IsHome/IsOffline
        // exclusion as WeeklyHours above (WeeklyHours retained, no longer rendered by the column).
        row.ShiftCount = assignments.Count(a => a.UserId == user.Id
            && a.ShiftInstance.WorkDate >= StartDate && a.ShiftInstance.WorkDate <= EndDate
            && !a.ShiftInstance.ShiftType.IsHome && !a.ShiftInstance.ShiftType.IsOffline);
        return row;
    }

    /// <summary>
    /// Default by-user grouping (replaces the legacy PrimaryShiftType/tech + flat paths). Users with
    /// DoesShifts = true render under EACH ShiftCategory they belong to — the same user appears as a
    /// MIRRORED row under multiple category accordions (duplicate data-row-id is safe; the calendar
    /// resolves interactions from the cell's data-row-id attribute, not a DOM id). Everyone else — and
    /// any participant who is not mapped to a category — falls under their Company header.
    /// </summary>
    // internal (not private) so ShiftsCategoryFallbackTests can pin the company-header fallback,
    // mirroring the chores twin BuildChoreCategoryGroupedRowsAsync.
    internal async Task<(List<ExcelCalendarRow> rows, List<ExcelCalendarGroup> groups)> BuildCategoryGroupedRowsAsync(
        List<AppUser> users,
        int moleculeId,
        List<ShiftInstance> instances,
        List<ShiftAssignment> assignments,
        Dictionary<(int UserId, DateOnly Date), FyiOverlayData> overlays,
        Dictionary<int, string> localizedShiftNames,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> textEntries,
        Dictionary<(int UserId, DateOnly Date), string> overviewNotes,
        IReadOnlySet<int>? onlyCategoryIds = null)
    {
        var rows = new List<ExcelCalendarRow>();
        var groups = new List<ExcelCalendarGroup>();

        // Company names (per-row badge for cross-company category members + company-group headers).
        // SECURITY-AUDITED: SAFE — scoped to the molecule-derived user set's CompanyIds.
        var companyIds = users.Select(u => u.CompanyId).Distinct().ToList();
        var companyLookup = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => companyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.LocalizedName);

        // The hometype sub-label (the person's active rotation, in the UI language) and the qualification chip, one query for the grid.
        var extrasMap = await UserRowExtrasBuilder.BuildAsync(_db, users, moleculeId);

        // Categories (active, ordered) + memberships restricted to participants in this view.
        var categories = await _categoryService.GetCategoriesForMoleculeAsync(moleculeId);
        var participantIds = users.Where(u => u.DoesShifts).Select(u => u.Id).ToHashSet();
        var byCategory = new Dictionary<int, HashSet<int>>();
        if (participantIds.Count > 0)
        {
            var memberships = await _db.UserShiftCategories
                .Where(m => participantIds.Contains(m.UserId))
                .Select(m => new { m.ShiftCategoryId, m.UserId })
                .ToListAsync();
            byCategory = memberships
                .GroupBy(m => m.ShiftCategoryId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.UserId).ToHashSet());
        }

        var placedParticipants = new HashSet<int>();
        int sortOrder = 0;

        // Category accordions in service order; the same participant can appear under several (mirrored rows).
        foreach (var cat in categories)
        {
            // A tab that ticks categories draws accordions for those only; the others fall to the desk groups below (nobody is lost).
            if (onlyCategoryIds != null && !onlyCategoryIds.Contains(cat.Id))
                continue;
            if (!byCategory.TryGetValue(cat.Id, out var memberIdSet))
                continue;
            var members = users.Where(u => memberIdSet.Contains(u.Id)).OrderBy(u => u.DisplayName).ToList();
            if (members.Count == 0)
                continue;

            var groupId = $"category-{cat.Id}";
            groups.Add(new ExcelCalendarGroup
            {
                Id = groupId,
                Name = cat.DisplayName,
                SortOrder = sortOrder++,
                Color = cat.Color,
                MemberCount = members.Count
            });
            foreach (var user in members)
            {
                placedParticipants.Add(user.Id);
                rows.Add(BuildUserRow(user, groupId, companyLookup.GetValueOrDefault(user.CompanyId), null,
                    instances, assignments, overlays, localizedShiftNames, textEntries, overviewNotes,
                    UserRowExtrasBuilder.For(extrasMap, user.Id)));
            }
        }

        // Company groups: non-participants + any participant not mapped to a category (so nobody is lost).
        var companyGrouped = users
            .Where(u => !u.DoesShifts || !placedParticipants.Contains(u.Id))
            .GroupBy(u => u.CompanyId)
            .OrderBy(g => companyLookup.GetValueOrDefault(g.Key, ""));
        foreach (var grp in companyGrouped)
        {
            var groupId = $"company-{grp.Key}";
            var members = grp.OrderBy(u => u.DisplayName).ToList();
            groups.Add(new ExcelCalendarGroup
            {
                Id = groupId,
                Name = companyLookup.GetValueOrDefault(grp.Key, $"Company #{grp.Key}"),
                SortOrder = sortOrder++,
                MemberCount = members.Count
            });
            foreach (var user in members)
            {
                // Company badge is redundant inside a company group — suppress it.
                rows.Add(BuildUserRow(user, groupId, null, null,
                    instances, assignments, overlays, localizedShiftNames, textEntries, overviewNotes,
                    UserRowExtrasBuilder.For(extrasMap, user.Id)));
            }
        }

        return (rows, groups);
    }

    /// <summary>The by-shift group id of a tab's own category (never collides with <c>category-{id}</c> or <c>category-other</c>).</summary>
    internal static string TabOwnGroupId(int ownCategoryId) => $"tabgroup-{ownCategoryId}";

    /// <summary>Moves the rows of the shift types a tab put in one of its OWN categories into that category's group (an own category wins over the
    /// shift type's shared category on this tab). Rows are <c>shift-{shiftTypeId}</c>; nothing else is touched.</summary>
    internal static void ApplyTabOwnCategories(List<ExcelCalendarRow> rows, IReadOnlyList<TabOwnCategory>? tabOwnCategories)
    {
        if (tabOwnCategories is null || tabOwnCategories.Count == 0)
            return;
        var groupOfShiftType = new Dictionary<int, string>();
        foreach (var own in tabOwnCategories)
            foreach (var shiftTypeId in own.ShiftTypeIds)
                groupOfShiftType[shiftTypeId] = TabOwnGroupId(own.Id);
        const string prefix = "shift-";
        foreach (var row in rows)
            if (row.Id.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(row.Id.AsSpan(prefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)
                && groupOfShiftType.TryGetValue(id, out var groupId))
                row.GroupId = groupId;
    }

    /// <summary>
    /// Groups the by-shift view rows by their owning ShiftCategory. Returns null (flat layout) when no shift
    /// type in the molecule is categorized, so molecules not yet using categories are unaffected. Shift rows
    /// already carry their GroupId ("category-{id}" or null); uncategorized rows collect under an "Other" group.
    /// </summary>
    private async Task<List<ExcelCalendarGroup>?> BuildShiftCategoryGroupsAsync(
        int moleculeId, List<ExcelCalendarRow> rows, IReadOnlyList<TabOwnCategory>? tabOwnCategories = null)
    {
        var categories = await _categoryService.GetCategoriesForMoleculeAsync(moleculeId);
        var ownCategories = tabOwnCategories ?? Array.Empty<TabOwnCategory>();

        // A row whose category is not one of this molecule's active categories (an area-wide shift type that carries ANOTHER molecule's
        // category, or an inactive one) has no accordion to sit in and would render nowhere: treat it as uncategorized so it lands in the
        // trailing "Other" group.
        var knownGroupIds = categories.Select(c => $"category-{c.Id}")
            .Concat(ownCategories.Select(oc => TabOwnGroupId(oc.Id))).ToHashSet();
        foreach (var r in rows)
            if (!string.IsNullOrEmpty(r.GroupId) && !knownGroupIds.Contains(r.GroupId))
                r.GroupId = null;

        if ((categories.Count == 0 && ownCategories.Count == 0) || rows.All(r => string.IsNullOrEmpty(r.GroupId)))
            return null;

        var groups = new List<ExcelCalendarGroup>();
        int sortOrder = 0;
        foreach (var cat in categories)
        {
            var groupId = $"category-{cat.Id}";
            var count = rows.Count(r => r.GroupId == groupId);
            if (count == 0)
                continue;
            groups.Add(new ExcelCalendarGroup
            {
                Id = groupId,
                Name = cat.DisplayName,
                SortOrder = sortOrder++,
                Color = cat.Color,
                MemberCount = count
            });
        }

        // The tab's own categories follow the shared ones, in the order the tab lists them.
        foreach (var own in ownCategories.OrderBy(oc => oc.SortOrder).ThenBy(oc => oc.Id))
        {
            var ownGroupId = TabOwnGroupId(own.Id);
            var ownCount = rows.Count(r => r.GroupId == ownGroupId);
            if (ownCount == 0)
                continue;
            groups.Add(new ExcelCalendarGroup
            {
                Id = ownGroupId,
                Name = own.Name,
                SortOrder = sortOrder++,
                Color = ColorUtilities.SanitizeHexColor(own.Color),
                MemberCount = ownCount
            });
        }

        // Uncategorized shift rows → trailing "Other" group so grouped + ungrouped rows don't render mixed.
        var uncategorized = rows.Where(r => string.IsNullOrEmpty(r.GroupId)).ToList();
        if (uncategorized.Count > 0)
        {
            const string otherId = "category-other";
            foreach (var r in uncategorized)
                r.GroupId = otherId;
            groups.Add(new ExcelCalendarGroup
            {
                Id = otherId,
                Name = _localizer["Calendar_UncategorizedGroup"],
                SortOrder = sortOrder++,
                MemberCount = uncategorized.Count
            });
        }

        return groups;
    }

    /// <summary>
    /// Draft Mode (Epic 4): overlays the viewer's active draft onto the live assignments for rendering —
    /// touched cells show their STAGED assignees (synthetic, in-memory <see cref="ShiftAssignment"/>s)
    /// instead of the live ones. Sets <see cref="ActiveDraftId"/>. Returns the live list unchanged when
    /// not in draft mode or no active draft exists.
    /// </summary>
    internal async Task<List<ShiftAssignment>> ApplyDraftOverlayAsync(List<ShiftAssignment> live, List<ShiftInstance> instances, int moleculeId, int? jobTypeId)
    {
        if (!DraftMode)
            return live;

        var draft = await _draftService.GetActiveDraftAsync(CurrentUserId, moleculeId, jobTypeId, StartDate);
        if (draft == null)
            return live;
        ActiveDraftId = draft.Id;

        var overlay = await _draftService.GetOverlayAsync(draft.Id);
        if (overlay.Count == 0)
            return live;

        var touched = overlay.ToDictionary(o => (o.ShiftTypeId, o.WorkDate), o => o.UserIds);
        _stagedShiftTypeIds = touched.Keys.Select(k => k.ShiftTypeId).ToHashSet();
        // Sub-project A: the staged primary→trainee map per cell, so synthetic assignments render a 2nd cube.
        var touchedTrainees = overlay.ToDictionary(o => (o.ShiftTypeId, o.WorkDate), o => o.Trainees);
        var stById = ShiftTypes.ToDictionary(s => s.Id);

        // A staged cell may reference a shift type not in this view's ShiftTypes set (e.g. company-scoped).
        // Resolve any such types from the DB so their staged chips still render in the overlay.
        var missingStIds = touched.Keys.Select(k => k.ShiftTypeId).Where(id => !stById.ContainsKey(id)).Distinct().ToList();
        if (missingStIds.Count > 0)
        {
            // SECURITY-AUDITED: SAFE — shift types are not tenant-filtered; loaded by explicit ids.
            var extra = await _db.ShiftTypes.IgnoreQueryFilters().Where(s => missingStIds.Contains(s.Id)).ToListAsync();
            foreach (var s in extra)
                stById[s.Id] = s;
        }

        // Resolve DisplayNames for the staged users. Shift-mode chips render a.User.DisplayName, so a
        // synthetic assignment with no User nav would show the "Unassigned" fallback. Loaded by explicit
        // ids (staged users may be cross-company in molecule mode).
        // SECURITY-AUDITED: SAFE — AppUsers fetched by the exact staged ids only; the draft itself is
        // molecule-scoped and gated by the shift-assignment grant, so no tenant boundary is widened here.
        // Resolve both staged primaries AND staged trainees in one query — the 2nd cube renders the trainee's
        // DisplayName off the Trainee nav (BuildCellsForShiftType reads a.Trainee?.DisplayName).
        var stagedUserIds = touched.Values.SelectMany(ids => ids)
            .Concat(touchedTrainees.Values.SelectMany(m => m.Values))
            .Distinct().ToList();
        var stagedUsersById = stagedUserIds.Count > 0
            ? (await _db.Users.IgnoreQueryFilters().Where(u => stagedUserIds.Contains(u.Id)).ToListAsync())
                .ToDictionary(u => u.Id)
            : new Dictionary<int, AppUser>();

        // Keep live assignments for untouched cells. For touched cells, resolve the ShiftInstance against
        // the authoritative `instances` list — BuildCellsForShiftType looks each cell's instance up THERE
        // (by type+date), so a staged assignment must hang off an instance that list contains or the cell
        // renders nothing. Resolving here (instead of from live assignments) also covers a live-but-empty
        // instance — one defined with no assignments — which the old assignment-derived map missed.
        var result = live.Where(a => !touched.ContainsKey((a.ShiftInstance.ShiftTypeId, a.ShiftInstance.WorkDate))).ToList();
        var instanceByCell = instances
            .GroupBy(i => (i.ShiftTypeId, i.WorkDate))
            .ToDictionary(g => g.Key, g => g.First());

        int synthId = -1;
        foreach (var (key, userIds) in touched)
        {
            if (!stById.TryGetValue(key.ShiftTypeId, out var st))
                continue;

            if (!instanceByCell.TryGetValue(key, out var instance))
            {
                // Empty cell with no live instance: synthesize one and register it in `instances` so the
                // shift-mode cell builder can find it. (The by-user builder reads a.ShiftInstance off each
                // assignment directly and never consults this list, so it is unaffected.)
                instance = new ShiftInstance
                {
                    Id = synthId--,
                    ShiftTypeId = key.ShiftTypeId,
                    WorkDate = key.WorkDate,
                    ShiftType = st,
                    CompanyId = st.CompanyId ?? 0,
                    StaffingRequired = Math.Max(1, userIds.Count)
                };
                instances.Add(instance);
                instanceByCell[key] = instance;
            }
            else if (instance.ShiftType == null)
            {
                instance.ShiftType = st;
            }

            touchedTrainees.TryGetValue(key, out var cellTrainees);
            foreach (var uid in userIds)
            {
                var synthetic = new ShiftAssignment
                {
                    Id = synthId--,
                    ShiftInstanceId = instance.Id,
                    ShiftInstance = instance,
                    UserId = uid,
                    User = stagedUsersById.GetValueOrDefault(uid)
                };
                // Sub-project A: a staged trainee shadowing this primary renders as the 2nd cube.
                if (cellTrainees != null && cellTrainees.TryGetValue(uid, out var traineeId))
                {
                    synthetic.TraineeUserId = traineeId;
                    synthetic.Trainee = stagedUsersById.GetValueOrDefault(traineeId);
                }
                result.Add(synthetic);
            }
        }

        return result;
    }

    /// <summary>
    /// LEG-02: the ids of the legacy overview notes ("C") behind the <c>overviewNotes</c> texts, by (person, day) — filled by the
    /// page's loader next to that dictionary, read by the cell builders so a note chip or badge can say which note it is (the
    /// row partial writes it only with the annotation switch on). A (person, day) without an entry = no id = plain text.
    /// </summary>
    internal Dictionary<(int UserId, DateOnly Date), int> OverviewNoteIds { get; set; } = new();

    internal Dictionary<DateOnly, ExcelCalendarCell> BuildCellsForShiftType(
        int shiftTypeId,
        List<ShiftInstance> instances,
        List<ShiftAssignment> assignments,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> textEntries,
        Dictionary<(int UserId, DateOnly Date), string> overviewNotes,
        List<ShiftAssignment>? capacityAssignments = null)
    {
        var cells = new Dictionary<DateOnly, ExcelCalendarCell>();

        for (var date = StartDate; date <= EndDate; date = date.AddDays(1))
        {
            var instance = instances.FirstOrDefault(i => i.ShiftTypeId == shiftTypeId && i.WorkDate == date);
            var cell = new ExcelCalendarCell();

            if (instance != null)
            {
                var instanceAssignments = assignments
                    .Where(a => a.ShiftInstanceId == instance.Id)
                    .ToList();

                cell.Assignments = instanceAssignments
                    .Where(a => a.UserId != null)
                    .Select(a => new ExcelCalendarAssignment
                    {
                        Id = a.Id,
                        Name = a.User?.DisplayName ?? _localizer["Unassigned"].Value,
                        IsTrainee = false, // Shift-mode rows are primary employees, never trainees
                        UserId = a.UserId,
                        ShiftTypeId = a.ShiftInstance.ShiftTypeId,
                        // EVT-04: a live assignment opens its read-only details (a staged draft row has no real id).
                        DetailsType = a.Id > 0 ? ShiftManager.Services.Annotations.AssignmentDetailsTypes.Shift : null,
                        TraineeUserId = a.TraineeUserId,
                        TraineeName = a.Trainee?.DisplayName,
                        // HOME unification (Task 22): expose source-of-truth so renderer can pick
                        // repeat (rotation) / plane (vacation) / sunrise (after) icons. Shift-mode
                        // doesn't normally show HOME (HOME is JobTypeId=null), but stay consistent.
                        IsHome = a.ShiftInstance.ShiftType?.IsHome == true,
                        ShiftStart = a.ShiftInstance.ShiftType?.Start.ToString("HH:mm", CultureInfo.InvariantCulture),
                        ShiftEnd = a.ShiftInstance.ShiftType?.End.ToString("HH:mm", CultureInfo.InvariantCulture),
                        SourceTimeOffRequestId = a.SourceTimeOffRequestId,
                        SourceTimeOffRequestType = a.SourceTimeOffRequest != null
                            ? (int?)a.SourceTimeOffRequest.Type
                            : null
                    }).ToList();

                if (CapacityMode)
                {
                    // PT-04: with Just mine the drawn chips are the viewer's only; the head-count is the cell's (capacityAssignments, the
                    // unfiltered list; null = the drawn ones, as before).
                    cell.Capacity = (capacityAssignments ?? assignments)
                        .Count(a => a.ShiftInstanceId == instance.Id && a.UserId != null);
                    cell.DefaultCapacity = instance.StaffingRequired;
                }

                // Check if any assigned user has text entries for this date (overlay badge)
                var assignedUserIds = instanceAssignments
                    .Where(a => a.UserId != null)
                    .Select(a => a.UserId!.Value)
                    .Distinct();
                var cellTextEntryTexts = new List<string>();
                var cellTextEntryIds = new List<int>();
                // LEG-03 (review M-1): the note endpoint answers for a holder with a LIVE assignment on this shift. One who is
                // only staged in the viewer's Draft (a synthetic row with a non-positive id) would open a badge that can only
                // 404, so that holder's notes stay plain text (id 0 = no details), as they were before the feature.
                var liveUserIds = instanceAssignments
                    .Where(a => a.UserId != null && a.Id > 0)
                    .Select(a => a.UserId!.Value)
                    .ToHashSet();
                foreach (var uid in assignedUserIds)
                {
                    if (textEntries.TryGetValue((uid, date), out var entries))
                    {
                        cellTextEntryTexts.AddRange(entries.Select(e => e.Text));
                        cellTextEntryIds.AddRange(entries.Select(e => liveUserIds.Contains(uid) ? e.Id : 0));
                    }
                }
                if (cellTextEntryTexts.Count > 0)
                {
                    cell.Overlay ??= new ExcelCalendarOverlay();
                    cell.Overlay.HasTextEntry = true;
                    cell.Overlay.TextEntryTexts = cellTextEntryTexts;
                    // LEG-03: which entry each badge is (parallel to the texts), so a badge can open its note's details.
                    cell.Overlay.TextEntryIds = cellTextEntryIds;
                }

                // Check if any assigned user has overview notes (📋 badge with aggregated tooltip)
                var cellNoteTexts = new List<string>();
                var cellNoteIds = new List<int>();
                foreach (var uid in assignedUserIds)
                {
                    if (overviewNotes.TryGetValue((uid, date), out var noteText))
                    {
                        cellNoteTexts.Add(noteText);
                        // LEG-02: which note it is (parallel to the texts) so a badge can open its details. Like the person notes
                        // above, only a holder with a LIVE assignment on this shift gets an id: a holder staged in the viewer's
                        // Draft only (a synthetic row) would open a badge the endpoint can only answer 404 for.
                        cellNoteIds.Add(liveUserIds.Contains(uid) && OverviewNoteIds.TryGetValue((uid, date), out var noteId) ? noteId : 0);
                    }
                }
                if (cellNoteTexts.Count > 0)
                {
                    cell.Overlay ??= new ExcelCalendarOverlay();
                    cell.Overlay.HasOverviewNote = true;
                    cell.Overlay.OverviewNoteText = string.Join("\n", cellNoteTexts);
                    cell.Overlay.OverviewNoteTexts = cellNoteTexts;
                    cell.Overlay.OverviewNoteIds = cellNoteIds;
                }
            }

            cells[date] = cell;
        }

        return cells;
    }

    /// <summary>
    /// True if a shift type is on the active tab (or "All"/no tabs). Drives by-user "busy elsewhere"
    /// ghosting: a shift NOT on the active tab shows greyed + non-interactive, but is NEVER hidden from
    /// conflict/rest/hours (those see the full shift set). A shift type can be on multiple tabs (STR-3).
    /// </summary>
    private bool ShiftIsOnActiveTab(int shiftTypeId)
    {
        if (!Tab.HasValue) return true; // "All" (or no tabs) → nothing is "elsewhere"
        return _tabOfShiftType.TryGetValue(shiftTypeId, out var tset) && tset.Contains(Tab.Value);
    }

    internal Dictionary<DateOnly, ExcelCalendarCell> BuildCellsForUser(
        int userId,
        List<ShiftInstance> instances,
        List<ShiftAssignment> assignments,
        Dictionary<(int UserId, DateOnly Date), FyiOverlayData> overlays,
        Dictionary<int, string> localizedShiftNames,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> textEntries,
        Dictionary<(int UserId, DateOnly Date), string> overviewNotes)
    {
        var cells = new Dictionary<DateOnly, ExcelCalendarCell>();

        for (var date = StartDate; date <= EndDate; date = date.AddDays(1))
        {
            var cell = new ExcelCalendarCell();

            // Get user's assignments for this date
            var userAssignments = assignments
                .Where(a => (a.UserId == userId || a.TraineeUserId == userId) && a.ShiftInstance.WorkDate == date)
                .ToList();

            cell.Assignments = userAssignments.Select(a => new ExcelCalendarAssignment
            {
                Id = a.Id,
                Name = localizedShiftNames.GetValueOrDefault(a.ShiftInstance.ShiftTypeId,
                    a.ShiftInstance.ShiftType?.Name ?? _localizer["Shift"].Value),
                SubLabel = a.Note,
                Role = a.ShiftInstance.ShiftType?.RowColor,
                // Plan 11 (A2): the solid fill of a CUSTOM type that carries a colour, with its text colour (Role above stays: By Person draws its 3px edge from it).
                TypeFill = ShiftTypeColors.FillOf(a.ShiftInstance.ShiftType),
                TypeText = ShiftTypeColors.InkOf(a.ShiftInstance.ShiftType),
                IsTrainee = a.TraineeUserId == userId,
                IsTraineeShift = a.IsTraineeShift,
                UserId = a.UserId,
                ShiftTypeId = a.ShiftInstance.ShiftTypeId,
                // Ghost this chip when it's a shift on another tab (view-only; still counts for conflicts/hours).
                IsBusyElsewhere = !ShiftIsOnActiveTab(a.ShiftInstance.ShiftTypeId),
                // EVT-04: a live, assigned shift on the shown tab opens its read-only details. A ghost is view-only
                // and not a row of this level; the chore and duty badges below (EVT-02) are typed without an id, a note chip
                // has no details.
                DetailsType = a.Id > 0 && a.UserId != null && ShiftIsOnActiveTab(a.ShiftInstance.ShiftTypeId)
                    ? ShiftManager.Services.Annotations.AssignmentDetailsTypes.Shift
                    : null,
                TraineeUserId = a.TraineeUserId,
                TraineeName = a.Trainee?.DisplayName,
                // HOME unification (Task 22): user-mode chips render with source icons
                // (repeat/plane/sunrise) + house icon + time range when ShiftType.IsHome.
                IsHome = a.ShiftInstance.ShiftType?.IsHome == true,
                ShiftStart = a.ShiftInstance.ShiftType?.Start.ToString("HH:mm", CultureInfo.InvariantCulture),
                ShiftEnd = a.ShiftInstance.ShiftType?.End.ToString("HH:mm", CultureInfo.InvariantCulture),
                SourceTimeOffRequestId = a.SourceTimeOffRequestId,
                SourceTimeOffRequestType = a.SourceTimeOffRequest != null
                    ? (int?)a.SourceTimeOffRequest.Type
                    : null
            }).ToList();

            // Add overlay data: render chore/duty items as non-removable assignment chips
            if (overlays.TryGetValue((userId, date), out var overlay))
            {
                // Chore items rendered as colored assignment chips (Id=0 → non-removable)
                foreach (var chore in overlay.ChoreItems)
                {
                    cell.Assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = 0,
                        Name = chore.Name,
                        Role = chore.Color ?? "chore",
                        // EVT-02: the full name as tooltip (the overlay sets it only with the annotation switch on), and
                        // the kind of this context badge: its body opens the read-only chore details of this person and
                        // day (EVT-04). The grid writes the attribute only with the switch on.
                        AssignmentTooltip = chore.Tooltip,
                        DetailsType = ShiftManager.Services.Annotations.AssignmentDetailsTypes.Chore
                    });
                }

                // On-duty items rendered as colored assignment chips
                foreach (var duty in overlay.OnDutyItems)
                {
                    cell.Assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = 0,
                        Name = duty.Name,
                        Role = duty.Color ?? "duty",
                        // EVT-02: a context badge opening the read-only duty details of this person and day.
                        DetailsType = ShiftManager.Services.Annotations.AssignmentDetailsTypes.Duty
                    });
                }

                cell.Overlay = new ExcelCalendarOverlay
                {
                    HasVacation = overlay.HasVacation,
                    DayAtLabel = overlay.DayAtLabel,
                    HasChore = overlay.HasChore,
                    HasOnDuty = overlay.HasOnDuty,
                    OtherItems = overlay.OtherShifts
                };
            }

            // Text entries rendered as visually distinct chips (real Id enables deletion)
            if (textEntries.TryGetValue((userId, date), out var entries))
            {
                foreach (var entry in entries)
                {
                    cell.Assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = entry.Id,
                        Name = entry.Text,
                        Role = "text-entry"
                    });
                }
            }

            // Overview note rendered as read-only 📋 chip (Id=0 → non-removable)
            if (overviewNotes.TryGetValue((userId, date), out var noteText))
            {
                cell.Assignments.Add(new ExcelCalendarAssignment
                {
                    Id = 0,
                    Name = noteText,
                    Role = "overview-note",
                    // LEG-02: which note it is, so the chip can open its details (the row partial writes it with the switch on only).
                    OverviewNoteId = OverviewNoteIds.TryGetValue((userId, date), out var overviewNoteId) ? overviewNoteId : 0
                });
            }

            cells[date] = cell;
        }

        return cells;
    }

    // ===============================================================================
    // Justice analytics — the drawer's candidate helper (plan 10, 4.9 / 6.3)
    // ===============================================================================
    // The drawer's own content is the Analytics fragment (/Admin/Analytics?handler=Fragment). The two JSON handlers below only rank the
    // people a hole may be given to and preview one assignment; both gate on the viewer's ViewJusticeTable molecules first.

    /// <summary>
    /// JSON endpoint that ranks candidate users to fill a specific shift hole.
    /// Accepts either:
    ///   - <c>rowId</c> + <c>date</c> (cell click: rowId is the ShiftType id), or
    ///   - <c>shiftInstanceId</c> + <c>date</c> (focus-list click: instance already known).
    /// <c>from</c> / <c>to</c> (optional, both or neither) are the drawer's period; without them the calendar's own visible range is used.
    /// </summary>
    public async Task<IActionResult> OnGetJusticeEligibilityAsync(int? rowId, int? shiftInstanceId, string? date, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var currentUserId))
            return Forbid();

        if (!MoleculeId.HasValue)
            return new JsonResult(new { error = "no_scope" });

        var allowedMoleculeIds = await _grantService.GetAccessibleMoleculeIdsForGrantAsync(currentUserId, "ViewJusticeTable");
        if (!allowedMoleculeIds.Contains(MoleculeId.Value))
            return Forbid();

        if (string.IsNullOrEmpty(date) || !DateOnly.TryParse(date, out var workDate))
            return BadRequest(new { error = "invalid_date" });

        // SECURITY-AUDITED: SAFE — instance lookup by either composite (ShiftTypeId, WorkDate)
        // or by primary key. Page-level grant gates Justice access on this molecule; the
        // instance's molecule is re-verified below before any candidate data is exposed.
        var instanceQuery = _db.ShiftInstances.IgnoreQueryFilters();
        var instance = shiftInstanceId.HasValue
            ? await instanceQuery
                .Where(si => si.Id == shiftInstanceId.Value && si.WorkDate == workDate)
                .Select(si => new { si.Id, si.CompanyId, si.ShiftTypeId })
                .FirstOrDefaultAsync(ct)
            : (rowId.HasValue
                ? await instanceQuery
                    .Where(si => si.ShiftTypeId == rowId.Value && si.WorkDate == workDate)
                    .Select(si => new { si.Id, si.CompanyId, si.ShiftTypeId })
                    .FirstOrDefaultAsync(ct)
                : null);

        if (instance is null)
            return new JsonResult(new { error = "no_instance" });

        // Defense in depth: caller has grant on MoleculeId; verify the instance's company is in
        // that molecule (ShiftInstance has no MoleculeId column — go through Company).
        var instanceMoleculeId = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => c.Id == instance.CompanyId)
            .Select(c => c.MoleculeId)
            .FirstOrDefaultAsync(ct);

        if (instanceMoleculeId != MoleculeId.Value)
            return Forbid();

        var hole = await BuildJusticeHoleAsync(instance.Id, workDate, instance.CompanyId, instance.ShiftTypeId, from, to, ct);
        var result = await _justiceService.GetEligibleCandidatesAsync(hole, ct);
        return new JsonResult(BuildEligibilityJson(result, instance.Id, instance.ShiftTypeId, workDate));
    }

    /// <summary>
    /// JSON endpoint that previews the candidate's figures in their group before and after the assignment.
    /// Pure in-memory recompute; never writes to the DB. The hole is filled exactly like eligibility fills it.
    /// SECURITY-AUDITED: <c>userId</c> is re-verified against the hole's reach (the people the eligibility list offers) before the service is asked.
    /// </summary>
    public async Task<IActionResult> OnGetJusticePreviewAsync(int userId, int shiftInstanceId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var currentUserId))
            return Forbid();

        if (!MoleculeId.HasValue)
            return new JsonResult(new { error = "no_scope" });

        var allowedMoleculeIds = await _grantService.GetAccessibleMoleculeIdsForGrantAsync(currentUserId, "ViewJusticeTable");
        if (!allowedMoleculeIds.Contains(MoleculeId.Value))
            return Forbid();

        // SECURITY-AUDITED: SAFE — ShiftInstance lookup by unique id; molecule re-verified below.
        var instance = await _db.ShiftInstances
            .IgnoreQueryFilters()
            .Where(si => si.Id == shiftInstanceId)
            .Select(si => new { si.Id, si.CompanyId, si.ShiftTypeId, si.WorkDate })
            .FirstOrDefaultAsync(ct);

        if (instance is null)
            return new JsonResult(new { error = "no_instance" });

        var instanceMoleculeId = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => c.Id == instance.CompanyId)
            .Select(c => c.MoleculeId)
            .FirstOrDefaultAsync(ct);

        if (instanceMoleculeId != MoleculeId.Value)
            return Forbid();

        var hole = await BuildJusticeHoleAsync(instance.Id, instance.WorkDate, instance.CompanyId, instance.ShiftTypeId, from, to, ct);

        // The candidate's id comes from the query string: it has to be one of the people the helper would list for this instance (its desk's reach,
        // the job-type cut included). Anyone else is refused before the service reads a figure.
        if (!await _justiceService.IsWithinReachAsync(hole, userId, ct))
            return Forbid();

        var preview = await _justiceService.PreviewImpactAsync(new SimulatedAssignment(userId, hole, null), ct);
        return new JsonResult(JusticeHelperJson.Preview(preview, "shift", key => _localizer[key].Value));
    }

    /// <summary>
    /// The hole both handlers hand the service: the reach desk and job type of the instance (the shift type's own job type, exactly as
    /// eligibility always did), and the comparison group (the shift type's job type, else the calendar's own when this molecule offers it).
    /// </summary>
    private async Task<HoleSelector> BuildJusticeHoleAsync(int instanceId, DateOnly workDate, int instanceDeskId, int shiftTypeId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var moleculeId = MoleculeId!.Value;

        // SECURITY-AUDITED: SAFE — ShiftType lookup by unique id; only its JobTypeId is read for filtering.
        var shiftTypeJobTypeId = await _db.ShiftTypes
            .IgnoreQueryFilters()
            .Where(st => st.Id == shiftTypeId)
            .Select(st => st.JobTypeId)
            .FirstOrDefaultAsync(ct);

        var molecule = await _db.Molecules.AsNoTracking().FirstOrDefaultAsync(m => m.Id == moleculeId, ct);

        // The calendar's job type only names the comparison group of an untyped shift type, and only when the molecule offers it.
        // SECURITY-AUDITED: SAFE — the job types the page's own (already authorized) molecule offers; only a membership test on the calendar's job type id.
        int? groupJobTypeId = shiftTypeJobTypeId;
        if (groupJobTypeId is null && JobTypeId is int calendarJobTypeId && molecule is not null && molecule.Type != MoleculeType.Tech
            && await JobTypeService.JobTypesOfMolecule(_db.JobTypes.IgnoreQueryFilters(), molecule).AnyAsync(jt => jt.Id == calendarJobTypeId, ct))
        {
            groupJobTypeId = calendarJobTypeId;
        }

        CalculateDateRange();
        var today = DateOnly.FromDateTime(DateTime.Today);
        return new HoleSelector(
            Kind: "shift",
            ShiftInstanceId: instanceId,
            Date: workDate,
            CompanyId: instanceDeskId,
            JobTypeId: shiftTypeJobTypeId,
            GroupJobTypeId: groupJobTypeId,
            DutyTypeValue: null,
            MoleculeId: moleculeId,
            AreaId: molecule?.AreaId,
            TargetUserId: null,
            Period: JusticeHelperJson.Period(from, to, StartDate, EndDate, today));
    }

    private object BuildEligibilityJson(EligibleCandidatesViewModel result, int shiftInstanceId, int shiftTypeId, DateOnly date)
    {
        return new
        {
            shiftInstanceId,
            shiftTypeId,
            date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            kind = "shift",
            candidates = result.Candidates.Select(c => JusticeHelperJson.Candidate(c, c.Eligibility.WarningKeys.Select(k => _localizer[k].Value))),
            hardBlocked = result.HardBlocked.Select(JusticeHelperJson.Blocked)
        };
    }
}
