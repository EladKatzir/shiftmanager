using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.ViewComponents;
using System.Globalization;
using System.Security.Claims;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// Excel-style Chores Calendar page - Shows chore assignments by user across dates.
/// Chores are molecule-scoped (cross-company within molecule).
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires [Authorize];
// chores are molecule-scoped (cross-company within molecule); users filtered by companyIds in molecule
[Authorize]
public class ChoresModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IChoreService _choreService;
    private readonly IChoreTypeService _choreTypeService;
    private readonly IChoreCategoryService _choreCategoryService;
    private readonly IGrantService _grantService;
    private readonly ICompanyContext _companyContext;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly ILogger<ChoresModel> _logger;
    private readonly ICalendarTextEntryService _textEntryService;
    private readonly IShiftCalendarService _calendarService;
    private readonly IJusticeService _justiceService;
    private readonly IDraftChoreService _draftChoreService;
    private readonly IDraftLifecycle _draftLifecycle;
    // FND-07: FF_CALENDAR_ANNOTATIONS — annotationResolutions on a draft commit are read only while it is on.
    private readonly ShiftManager.Services.Annotations.IAnnotationFeature? _annotationFeature;
    // R93: the caller's ACTIVE desk (Owner selector, a member's validated switcher cookie, else the home desk).
    private readonly ITenantResolver? _tenantResolver;

    public ChoresModel(
        AppDbContext db,
        IChoreService choreService,
        IChoreTypeService choreTypeService,
        IChoreCategoryService choreCategoryService,
        IGrantService grantService,
        ICompanyContext companyContext,
        IStringLocalizer<SharedResources> localizer,
        ILogger<ChoresModel> logger,
        ICalendarTextEntryService textEntryService,
        IShiftCalendarService calendarService,
        IJusticeService justiceService,
        IDraftChoreService draftChoreService,
        IDraftLifecycle draftLifecycle,
        ShiftManager.Services.Annotations.IAnnotationFeature? annotationFeature = null,
        ITenantResolver? tenantResolver = null)
    {
        _db = db;
        _annotationFeature = annotationFeature;
        _tenantResolver = tenantResolver;
        _choreService = choreService;
        _choreTypeService = choreTypeService;
        _choreCategoryService = choreCategoryService;
        _grantService = grantService;
        _companyContext = companyContext;
        _localizer = localizer;
        _logger = logger;
        _textEntryService = textEntryService;
        _calendarService = calendarService;
        _justiceService = justiceService;
        _draftChoreService = draftChoreService;
        _draftLifecycle = draftLifecycle;
    }

    // Query parameters
    [BindProperty(SupportsGet = true)]
    public int? MoleculeId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Start { get; set; }

    [BindProperty(SupportsGet = true)]
    public string ViewMode { get; set; } = "week"; // week, 2weeks, month

    [BindProperty(SupportsGet = true)]
    public int? ChoreTypeFilter { get; set; }

    // Phase 5: optional ChoreCategory narrowing for the in-context Justice drawer (null = all categories).
    [BindProperty(SupportsGet = true)]
    public int? ChoreCategoryFilter { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool JustMine { get; set; }

    // Draft Mode (Spec C): when true (and the caller has an Active chores draft for this molecule+week), the
    // grid renders the viewer's private staged descriptor overlay instead of the live chores.
    [BindProperty(SupportsGet = true)]
    public bool DraftMode { get; set; }

    // The resolved Active chores draft id for (CurrentUser, MoleculeId, StartDate); null when not drafting.
    public int? ActiveDraftId { get; set; }

    // Touched cells for the active draft (staged descriptor sets), keyed by (userId, date). Null off draft mode.
    private Dictionary<(int UserId, DateOnly Date), List<ShiftManager.Models.DraftChoreDescriptor>>? _draftTouchedCells;

    // Page properties
    public ExcelCalendarTableViewModel CalendarData { get; set; } = new();
    public bool CanEdit { get; set; }
    // Grant NameKeys that would unlock editing when read-only; empty when CanEdit. Drives the "?" help.
    public List<string> RequiredGrantNameKeys { get; set; } = new();
    // See Shifts.cshtml.cs for rationale: quick-entry toggle visible to any user with WriteOverviewNotes.
    public bool CanWriteNote { get; set; }
    public List<Molecule> AvailableMolecules { get; set; } = new();
    public Molecule? SelectedMolecule { get; set; }
    public List<ChoreType> ChoreTypes { get; set; } = new();
    // Phase 5: active chore categories for the Justice-drawer category selector (empty when none).
    public List<ChoreCategory> ChoreCategories { get; set; } = new();
    public int CurrentUserId { get; set; }
    public List<AppUser> Users { get; set; } = new();

    // Navigation
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string PreviousStart { get; set; } = string.Empty;
    public string NextStart { get; set; } = string.Empty;

    /// <summary>
    /// FX-7 (QA-02b2 D-A, S3): whether a Chores calendar WITHOUT rows (a molecule with no chore participants) still draws its
    /// grid (the date headers only), so the header Free Text and notes stay reachable. The same rule as the Shifts page's
    /// (SH-01, <see cref="ShiftsModel.RendersRowlessGrid"/>), kept in one place: only with the annotation switch on
    /// (<paramref name="annotationConfig"/> is null while it is off, and then the page is exactly today's empty state), only
    /// for a calendar the caller may view (no scope otherwise), and only when the page built a calendar with dates. A calendar
    /// with rows never comes here: it draws its grid as always. Static and pure so it is tested without rendering the page.
    /// </summary>
    public static bool RendersRowlessGrid(ExcelCalendarTableViewModel? calendar, AnnotationConfig? annotationConfig) =>
        ShiftsModel.RendersRowlessGrid(calendar, annotationConfig);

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

        // Get user's company and molecule. R93 (always on): "the caller's own molecule" is the ACTIVE desk's - the desk the
        // tenant resolver names (Owner selector, a multi-desk member's switcher cookie validated against the login's
        // membership claim, else the home desk) - exactly as the annotation scope resolver reads it (05 section 3), and
        // no longer the login claim's desk. A member who switched to a desk of another molecule gets that molecule's
        // Chores calendar; the home molecule is then offered only through a ViewChores / AssignChores grant.
        var companyId = ActiveDeskId();
        if (!companyId.HasValue)
        {
            _logger.LogWarning("User {UserId} has no company context", currentUserId);
            return RedirectToPage("/Error");
        }

        var userCompany = await _db.Companies
            .Include(c => c.Molecule)
            .FirstOrDefaultAsync(c => c.Id == companyId.Value);

        if (userCompany?.MoleculeId == null)
        {
            _logger.LogWarning("User's company {CompanyId} has no molecule", companyId.Value);
            return RedirectToPage("/Error");
        }

        // Set default MoleculeId if not provided
        if (!MoleculeId.HasValue)
        {
            MoleculeId = userCompany.MoleculeId;
        }

        // Load available molecules (user has access to via grants or their own)
        await LoadAvailableMoleculesAsync(currentUserId, userCompany.MoleculeId.Value);

        // Validate selected molecule is accessible
        if (!AvailableMolecules.Any(m => m.Id == MoleculeId))
        {
            MoleculeId = userCompany.MoleculeId;
        }

        SelectedMolecule = AvailableMolecules.FirstOrDefault(m => m.Id == MoleculeId);

        // Load chore types for the selected molecule
        if (MoleculeId.HasValue)
        {
            ChoreTypes = await _choreTypeService.GetChoreTypesForMoleculeAsync(MoleculeId.Value);
            // Phase 5: active chore categories drive the Justice-drawer category selector.
            ChoreCategories = await _choreCategoryService.GetCategoriesForMoleculeAsync(MoleculeId.Value);
        }

        // Calculate date range
        CalculateDateRange();

        // Check edit permission
        CanEdit = await _grantService.HasGrantAsync(currentUserId, "AssignChores");
        CanWriteNote = CanEdit || await _grantService.HasGrantAsync(currentUserId, "WriteOverviewNotes");

        // When read-only, surface the grant the user is missing in the calendar's "?" help button.
        RequiredGrantNameKeys = CanEdit
            ? new List<string>()
            : await _grantService.GetGrantNameKeysAsync("AssignChores");

        // Draft Mode (Spec C): resolve the caller's Active chores draft for this molecule+week and load its
        // staged descriptor overlay so BuildCellsForUser renders the private sandbox instead of the live chores.
        if (DraftMode && CanEdit && MoleculeId.HasValue)
        {
            var draft = await _draftChoreService.GetActiveChoreDraftAsync(currentUserId, MoleculeId.Value, StartDate);
            if (draft != null)
            {
                ActiveDraftId = draft.Id;
                var overlay = await _draftChoreService.GetChoreOverlayAsync(draft.Id);
                _draftTouchedCells = overlay.ToDictionary(o => (o.UserId, o.WorkDate), o => o.Descriptors);
            }
        }

        // Build calendar data
        if (MoleculeId.HasValue)
        {
            await BuildUserBasedCalendarAsync(MoleculeId.Value);
        }

        _logger.LogInformation(
            "Chores calendar loaded for User {UserId}, Molecule {MoleculeId}, ViewMode {ViewMode}",
            currentUserId, MoleculeId, ViewMode);

        return Page();
    }

    /// <summary>
    /// R93: the desk the request acts in. The tenant resolver is always registered in the application; a page model
    /// built by hand without one (older unit tests of the roster and the grouping) keeps the login claim's desk.
    /// </summary>
    private int? ActiveDeskId()
    {
        if (_tenantResolver is null)
            return _companyContext.CompanyId;
        var active = _tenantResolver.GetCurrentTenantId();
        return active > 0 ? active : null;
    }

    private void CalculateDateRange()
    {
        // Parse start date or default to start of current week
        var today = DateOnly.FromDateTime(DateTime.Today);

        // "Next 7 days" is anchored to TODAY (today..today+6), ignoring Start; nav is inert.
        if (ViewMode == "next7")
        {
            StartDate = today;
            EndDate = today.AddDays(6);
            PreviousStart = today.ToString("yyyy-MM-dd");
            NextStart = today.ToString("yyyy-MM-dd");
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
        // Grant-based scope resolution (Project → Area → Molecule → Company → Self) for ViewChores and AssignChores, plus
        // the user's own molecule, active only. Shared with the Chores data endpoints (ScopeFilterService, FX-1) and the
        // annotation scope resolver, so the calendars a user can see and refresh are decided by one rule.
        var moleculeIds = await ChoreCalendarAccess.GetViewableMoleculeIdsAsync(
            _db, _grantService, userId, userMoleculeId);

        AvailableMolecules = await _db.Molecules
            .Where(m => moleculeIds.Contains(m.Id))
            .OrderBy(m => m.DisplayName)
            .ToListAsync();
    }

    private async Task BuildUserBasedCalendarAsync(int moleculeId)
    {
        // Get all users in companies belonging to this molecule
        var users = await GetUsersForMoleculeAsync(moleculeId);

        // Expose full user list for bottom-sheet dropdown (before JustMine filter)
        Users = users;

        // Filter to just current user if "Just Mine" is enabled
        if (JustMine)
        {
            users = users.Where(u => u.Id == CurrentUserId).ToList();
        }

        // Get chores for the date range and molecule
        var chores = await _choreService.GetChoresForMoleculeAsync(moleculeId, StartDate, EndDate);

        // Apply chore type filter if set
        if (ChoreTypeFilter.HasValue)
        {
            chores = chores.Where(c => c.ChoreTypeId == ChoreTypeFilter.Value).ToList();
        }

        // Get overlays (vacation, on-duty, other shifts) — same pattern as Calendar/Shifts
        var overlays = await _calendarService.GetOverlaysAsync(moleculeId, StartDate, EndDate);

        // Task 24: Load HOME shift assignments for the same molecule. Rendered as
        // read-only chips on the user row so admins can see when a user is unavailable.
        var homeShifts = await LoadHomeShiftsAsync(Users.Select(u => u.Id).ToList());

        // Load text entries + overview notes for all users (cross-company via IgnoreQueryFilters)
        var allUserIds = Users.Select(u => u.Id);
        var allEntriesWithType = await _textEntryService.GetForUsersAndDateRangeWithTypeAsync(allUserIds, StartDate, EndDate);
        var textEntries = allEntriesWithType.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value
                .Where(e => e.EntryType == CalendarTextEntryType.QuickEntry)
                .Select(e => (e.Id, e.Text))
                .ToList())
            .Where(kvp => kvp.Value.Count > 0)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        // SECURITY: Only show overview notes from the viewer's own company (notes are company-scoped).
        // CH-01 (switch on): "own company" for this desk-scoped projection is the ACTIVE desk (the tenant resolver's, the
        // desk whose Overview the caller is working in), as on the Overview page; with the switch off it stays the login
        // claim's desk, as it always was.
        var viewerCompanyId = _annotationFeature is not null && await _annotationFeature.IsEnabledAsync()
            ? ActiveDeskId() ?? 0
            : _companyContext.CompanyId ?? 0;
        // LEG-02: the rule lives in one place now (the viewer's desk, the first on a duplicate) and names the id of that entry too.
        var loadedOverviewNotes = LegacyOverviewNotes.Collect(allEntriesWithType, viewerCompanyId);
        var overviewNotes = loadedOverviewNotes.Texts;
        OverviewNoteIds = loadedOverviewNotes.Ids;

        var isHebrew = CultureInfo.CurrentUICulture.Name.StartsWith("he", StringComparison.Ordinal);

        // Category-accordion + mirrored rows (parity with the shift by-user calendar). Replaces the
        // legacy flat ChoreType grouping. Group id = "chorecategory-{id}"; company-{id} fallback.
        var (rows, groups) = await BuildChoreCategoryGroupedRowsAsync(
            users, moleculeId, chores, overlays, textEntries, overviewNotes, homeShifts, isHebrew);
        await ApplyTextEntryRemovabilityAsync(rows, Users);

        CalendarData = new ExcelCalendarTableViewModel
        {
            StartDate = StartDate,
            EndDate = EndDate,
            ViewMode = ViewMode,
            IsReadOnly = !CanEdit,
            CalendarType = "chores",
            Rows = rows,
            Groups = groups.Any() ? groups : null,
            RequiredGrantNameKeys = RequiredGrantNameKeys,
            DraftSessionId = ActiveDraftId
        };
        CalendarData.RowMode = "Chores";
        // F-A (D23): Just mine narrows the grid to the viewer's row; the full default order of the groups (and rows) is published so the first
        // reorder with nothing stored keeps the hidden ones in their default slots. `Users` is the whole roster (set before the filter).
        // The page's own grouping builds it, with no cell data (only ids and order are read).
        if (users.Count != Users.Count)
        {
            var (wholeRows, wholeGroups) = await BuildChoreCategoryGroupedRowsAsync(
                Users, moleculeId, new(), new(), new(), new(), new(), isHebrew);
            CalendarData.RowOrderDefaults = CalendarRowOrderDefaults.WhenPartial(wholeRows, wholeGroups, rows,
                groups.Any() ? groups : null);
        }
        CalendarData.AnnotationConfig = AnnotationConfig.ForChores(moleculeId);
        // +1 for the <thead> column-header row (ARIA 1.2 §6.6.4).
        CalendarData.TotalRows = CalendarData.Rows.Count + (CalendarData.Groups?.Count ?? 0) + 1;
        CalendarData.RowOrderContextKey = $"chores:{moleculeId}";
        CalendarData.ColumnWidthContextKey = $"chores:{moleculeId}";
    }

    /// <summary>
    /// Category-accordion grouping for the by-user Chores calendar (parity with the shift by-user
    /// calendar's BuildCategoryGroupedRowsAsync). A chore participant renders as a MIRRORED row under
    /// EACH ChoreCategory they belong to (UserChoreCategory); a participant with no category falls
    /// under their Company header so nobody is lost. Group id = "chorecategory-{id}" (spec §7.5);
    /// fallback "company-{id}". Duplicate data-row-id across mirrored rows is safe (the calendar
    /// resolves interactions from the cell's data-row-id, not a DOM id).
    /// </summary>
    internal async Task<(List<ExcelCalendarRow> rows, List<ExcelCalendarGroup> groups)> BuildChoreCategoryGroupedRowsAsync(
        List<AppUser> users,
        int moleculeId,
        List<Chore> chores,
        Dictionary<(int UserId, DateOnly Date), FyiOverlayData> overlays,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> textEntries,
        Dictionary<(int UserId, DateOnly Date), string> overviewNotes,
        Dictionary<(int UserId, DateOnly Date), List<HomeShiftItem>> homeShifts,
        bool isHebrew)
    {
        var rows = new List<ExcelCalendarRow>();
        var groups = new List<ExcelCalendarGroup>();

        // Company names: per-row badge for cross-company category members + company-group headers.
        // SECURITY-AUDITED: SAFE — scoped to the molecule-derived user set's CompanyIds.
        var companyIds = users.Select(u => u.CompanyId).Distinct().ToList();
        var companyLookup = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => companyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.LocalizedName);

        // Categories (active, ordered) + memberships restricted to the participants in this view.
        var categories = await _choreCategoryService.GetCategoriesForMoleculeAsync(moleculeId);
        var participantIds = users.Select(u => u.Id).ToHashSet();
        var byCategory = new Dictionary<int, HashSet<int>>();
        if (participantIds.Count > 0)
        {
            var memberships = await _db.UserChoreCategories
                .Where(m => participantIds.Contains(m.UserId))
                .Select(m => new { m.ChoreCategoryId, m.UserId })
                .ToListAsync();
            byCategory = memberships
                .GroupBy(m => m.ChoreCategoryId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.UserId).ToHashSet());
        }

        var placedParticipants = new HashSet<int>();
        int sortOrder = 0;

        ExcelCalendarRow BuildRow(AppUser user, string groupId, string? companyName)
        {
            var row = new ExcelCalendarRow
            {
                Id = $"user-{user.Id}",
                Label = user.DisplayName,
                GroupId = groupId,
                CompanyName = companyName
            };
            row.Cells = BuildCellsForUser(user.Id, chores, overlays, textEntries, overviewNotes, homeShifts, isHebrew);
            return row;
        }

        // Category accordions in service order; the same participant can appear under several (mirrored rows).
        foreach (var cat in categories)
        {
            if (!byCategory.TryGetValue(cat.Id, out var memberIdSet))
                continue;
            var members = users.Where(u => memberIdSet.Contains(u.Id)).OrderBy(u => u.DisplayName).ToList();
            if (members.Count == 0)
                continue;

            var groupId = $"chorecategory-{cat.Id}";
            groups.Add(new ExcelCalendarGroup
            {
                Id = groupId,
                Name = cat.DisplayName,
                SortOrder = sortOrder++,
                Color = cat.Color,         // rendered as a dot/accent on the header, never a text background (spec §7.7)
                MemberCount = members.Count
            });
            foreach (var user in members)
            {
                placedParticipants.Add(user.Id);
                rows.Add(BuildRow(user, groupId, companyLookup.GetValueOrDefault(user.CompanyId)));
            }
        }

        // Company groups: any participant not mapped to a category (so nobody is lost).
        var companyGrouped = users
            .Where(u => !placedParticipants.Contains(u.Id))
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
            // Company badge is redundant inside a company group — suppress it.
            foreach (var user in members)
                rows.Add(BuildRow(user, groupId, null));
        }

        return (rows, groups);
    }

    internal async Task<List<AppUser>> GetUsersForMoleculeAsync(int moleculeId)
    {
        // Active Standard-account users of a desk of this molecule who participate in chores (D9): Mil + GroupUser
        // excluded; a Standard user appears only if they opted-in via DoesChores OR belong to ≥1 ChoreCategory.
        // Phase-1 backfill set DoesChores=true for existing active Standard users, so the live roster is preserved.
        // The predicate is shared with the annotation anchor validator (CalendarRosterQueries.UsersForChores).
        return await CalendarRosterQueries
            .UsersForChores(_db.Users.IgnoreQueryFilters(), _db.Companies, moleculeId)
            .OrderBy(u => u.DisplayName)
            .Select(u => new AppUser
            {
                Id = u.Id,
                DisplayName = u.DisplayName,
                CompanyId = u.CompanyId
            })
            .ToListAsync();
    }

    /// <summary>One entry of the Chores toolbar legend: the model of <c>_ChoreLegendItem.cshtml</c>.</summary>
    public record LegendItem(string? Color, string PatternClass, string Label);

    /// <summary>
    /// Per-user-per-date HOME shift item used to render the read-only HOME overlay
    /// chip on Chores/OnCall calendars (Task 24). Carries source-icon + time fields.
    /// </summary>
    // internal (not private) so the grouping unit test can name the dictionary value type
    // when invoking BuildChoreCategoryGroupedRowsAsync directly (InternalsVisibleTo configured).
    internal record HomeShiftItem(
        string Name,
        string? ShiftStart,
        string? ShiftEnd,
        int? SourceTimeOffRequestId,
        int? SourceTimeOffRequestType);

    private async Task<Dictionary<(int UserId, DateOnly Date), List<HomeShiftItem>>> LoadHomeShiftsAsync(List<int> userIds)
    {
        if (userIds.Count == 0)
        {
            return new Dictionary<(int UserId, DateOnly Date), List<HomeShiftItem>>();
        }

        // SECURITY-AUDITED: SAFE — userIds were already filtered by molecule membership
        // in GetUsersForMoleculeAsync; date range is bounded; HOME-only filter via Key.
        var assignments = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .Include(sa => sa.ShiftInstance)
                .ThenInclude(si => si.ShiftType)
            .Include(sa => sa.SourceTimeOffRequest)
            .Where(sa => sa.UserId.HasValue
                && userIds.Contains(sa.UserId.Value)
                && sa.ShiftInstance.WorkDate >= StartDate
                && sa.ShiftInstance.WorkDate <= EndDate
                && (sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME
                    || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_PM
                    || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_AM))
            .ToListAsync();

        var result = new Dictionary<(int UserId, DateOnly Date), List<HomeShiftItem>>();
        foreach (var a in assignments)
        {
            if (!a.UserId.HasValue) continue;
            var key = (a.UserId.Value, a.ShiftInstance.WorkDate);
            var st = a.ShiftInstance.ShiftType;
            // Use the computed Name (returns "Home" for KEY_HOME). The HOME chip's
            // visual identity is carried by the source/house icons in the partial,
            // so a localized resource lookup isn't required for the chip label.
            var name = st?.Name ?? _localizer["Shift"].Value;
            var item = new HomeShiftItem(
                name,
                st?.Start.ToString("HH:mm", CultureInfo.InvariantCulture),
                st?.End.ToString("HH:mm", CultureInfo.InvariantCulture),
                a.SourceTimeOffRequestId,
                a.SourceTimeOffRequest != null ? (int?)a.SourceTimeOffRequest.Type : null);

            if (!result.TryGetValue(key, out var list))
            {
                list = new List<HomeShiftItem>();
                result[key] = list;
            }
            list.Add(item);
        }

        return result;
    }

    /// <summary>
    /// Sets IsRemovableByViewer on every note chip so the × follows DeleteTextEntry's rules, in the endpoint's
    /// order: the viewer needs note permission (HasCalendarNotePermissionAsync) first; then must own the row,
    /// have authored the note, or hold an assign-tier grant for the row user's company.
    /// Without this, an ordinary user's grid (read-only) hides the × from the very people who can delete,
    /// and an editor's grid shows an × that 403s. The endpoint still enforces all of it.
    /// LEG-03: the rule itself moved, unchanged, to <see cref="LegacyTextEntryRemovability"/> so every calendar (and the
    /// note details of every view) asks the same question the same way; this method only reads the chips and the rows.
    /// </summary>
    internal async Task ApplyTextEntryRemovabilityAsync(List<ExcelCalendarRow> rows, List<AppUser> users)
    {
        var noteChips = rows
            .SelectMany(r => r.Cells.Values
                .SelectMany(c => c.Assignments)
                .Where(a => a.Role == "text-entry" && a.Id > 0)
                .Select(a => (Row: r, Chip: a)))
            .ToList();
        if (noteChips.Count == 0) return;

        var facts = new List<LegacyTextEntryFact>(noteChips.Count);
        foreach (var (row, chip) in noteChips)
        {
            facts.Add(new LegacyTextEntryFact(chip.Id, TryParseRowId(row.Id, "user", out var rowUserId) ? rowUserId : null));
        }

        var verdicts = await LegacyTextEntryRemovability.ComputeAsync(
            _grantService, _textEntryService, CurrentUserId, facts, users.ToDictionary(u => u.Id, u => u.CompanyId));
        for (var i = 0; i < noteChips.Count; i++)
        {
            noteChips[i].Chip.IsRemovableByViewer = verdicts[i];
        }
    }

    /// <summary>
    /// LEG-02: the ids of the legacy overview notes ("C") behind the <c>overviewNotes</c> texts, by (person, day) — filled by the
    /// page's loader next to that dictionary, read by the cell builders so a note chip or badge can say which note it is (the
    /// row partial writes it only with the annotation switch on). A (person, day) without an entry = no id = plain text.
    /// </summary>
    internal Dictionary<(int UserId, DateOnly Date), int> OverviewNoteIds { get; set; } = new();

    internal Dictionary<DateOnly, ExcelCalendarCell> BuildCellsForUser(
        int userId,
        List<Chore> chores,
        Dictionary<(int UserId, DateOnly Date), FyiOverlayData> overlays,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> textEntries,
        Dictionary<(int UserId, DateOnly Date), string> overviewNotes,
        Dictionary<(int UserId, DateOnly Date), List<HomeShiftItem>> homeShifts,
        bool isHebrew)
    {
        var cells = new Dictionary<DateOnly, ExcelCalendarCell>();

        for (var date = StartDate; date <= EndDate; date = date.AddDays(1))
        {
            var cell = new ExcelCalendarCell();

            // Get user's chores for this date
            var userChores = chores
                .Where(c => c.UserId == userId && c.Date == date)
                .ToList();

            // Draft Mode (Spec C): render the private staged descriptor set (touched cell) or the live chores
            // as staged descriptors (untouched cell) — each chip carries its stable descriptorKey so the ×
            // stages a draft-clear (a staged chore has no Chore.Id). Live rendering is unchanged off draft mode.
            if (_draftTouchedCells != null)
            {
                cell.Assignments = BuildDraftChoreChips(userId, date, userChores, isHebrew);
            }
            else
            {
                cell.Assignments = userChores.Select(c => new ExcelCalendarAssignment
                {
                    Id = c.Id,
                    Name = c.ChoreType != null ? LocalizeChoreTypeName(c.ChoreType, isHebrew) : c.Title,
                    Role = c.ChoreType?.Color, // Use color as role for styling
                    UserId = c.UserId,
                    // EVT-04: a live chore opens its read-only details. The staged draft chips above carry no
                    // type (a staged chore has no row of its own); the context badges below carry their kind but no id.
                    DetailsType = c.Id > 0 ? ShiftManager.Services.Annotations.AssignmentDetailsTypes.Chore : null
                }).ToList();
            }

            // Task 24: HOME shifts as read-only overlay chips. Id=0 makes them
            // non-removable (no × button). Renders via shared partial as full chip
            // with source/house icons + time range.
            if (homeShifts.TryGetValue((userId, date), out var homeList))
            {
                foreach (var home in homeList)
                {
                    cell.Assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = 0,
                        Name = home.Name,
                        Role = "shift",
                        UserId = userId,
                        IsHome = true,
                        ShiftStart = home.ShiftStart,
                        ShiftEnd = home.ShiftEnd,
                        SourceTimeOffRequestId = home.SourceTimeOffRequestId,
                        SourceTimeOffRequestType = home.SourceTimeOffRequestType,
                        // EVT-02: a context badge; its body opens the read-only shift details of this person and day
                        // (EVT-04). The grid writes the attribute only with the annotation switch on.
                        DetailsType = ShiftManager.Services.Annotations.AssignmentDetailsTypes.Shift
                    });
                }
            }

            // Add overlay data: vacation, on-duty, and other shifts as badges
            // NOTE: Chore overlay items are intentionally skipped — chores are the primary content on this page
            if (overlays.TryGetValue((userId, date), out var overlay))
            {
                // On-duty items rendered as colored assignment chips (Id=0 → non-removable)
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

                // Other commitments (shifts) — shown by name + time so the assigner weighs them. HOME shifts are
                // skipped: they already render as their own chip via homeShifts above.
                if (overlay.OtherShiftDetails != null)
                {
                    foreach (var shift in overlay.OtherShiftDetails.Where(s => !s.IsHome))
                    {
                        var range = string.IsNullOrEmpty(shift.StartTime) ? null : $"{shift.StartTime}–{shift.EndTime}";
                        cell.Assignments.Add(new ExcelCalendarAssignment
                        {
                            Id = 0,
                            Name = shift.Name,
                            SubLabel = range,
                            AssignmentTooltip = range == null ? shift.Name : $"{shift.Name} {range}",
                            UserId = userId,
                            IsCommitment = true,
                            // EVT-02: the commitment keeps its name and times; its body opens the read-only shift details.
                            DetailsType = ShiftManager.Services.Annotations.AssignmentDetailsTypes.Shift
                        });
                    }
                }

                cell.Overlay = new ExcelCalendarOverlay
                {
                    HasVacation = overlay.HasVacation,
                    DayAtLabel = overlay.DayAtLabel,
                    HasOnDuty = overlay.HasOnDuty,
                    OtherItems = overlay.OtherShifts
                };
            }

            // Text entries rendered as deletable chips (real Id enables × button)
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

    /// <summary>
    /// Draft Mode (Spec C): build a (user, date) cell's chore chips from the effective descriptor set — the
    /// staged set for a touched cell, else the live chores mapped to descriptors. Each chip carries its stable
    /// <see cref="ExcelCalendarAssignment.DraftChoreKey"/> (the descriptor's canonical Encode()) so the × can
    /// stage a draft-clear of exactly that descriptor. Id=0 (no persisted row); removal is key-driven.
    /// </summary>
    private List<ExcelCalendarAssignment> BuildDraftChoreChips(
        int userId, DateOnly date, List<Chore> liveUserChores, bool isHebrew)
    {
        _draftChoreTypeById ??= ChoreTypes.ToDictionary(ct => ct.Id);

        IEnumerable<ShiftManager.Models.DraftChoreDescriptor> descriptors =
            _draftTouchedCells != null && _draftTouchedCells.TryGetValue((userId, date), out var staged)
                ? staged
                : liveUserChores.Select(ShiftManager.Models.DraftChoreDescriptor.FromChore);

        return descriptors.Select(d =>
        {
            string name = d.Title;
            string? color = null;
            if (d.ChoreTypeId.HasValue && _draftChoreTypeById.TryGetValue(d.ChoreTypeId.Value, out var ct))
            {
                name = LocalizeChoreTypeName(ct, isHebrew);
                color = ct.Color;
            }
            return new ExcelCalendarAssignment
            {
                Id = 0,
                Name = name,
                Role = color,
                UserId = userId,
                DraftChoreKey = d.Encode()
            };
        }).ToList();
    }

    // ChoreType lookup for resolving draft descriptor chip names/colors (built once per request).
    private Dictionary<int, ChoreType>? _draftChoreTypeById;

    private static string LocalizeChoreTypeName(ChoreType ct, bool isHebrew) =>
        isHebrew && !string.IsNullOrWhiteSpace(ct.NameHe) ? ct.NameHe : ct.NameEn ?? ct.DisplayName;

    // ===============================================================================
    // Justice analytics — in-context drawer (Phase 2)
    // ===============================================================================

    public async Task<IActionResult> OnGetJusticeAsync(CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var currentUserId))
            return Forbid();

        if (!MoleculeId.HasValue)
            return new JsonResult(new { error = "no_scope" });

        var allowedMoleculeIds = await _grantService.GetAccessibleMoleculeIdsForGrantAsync(currentUserId, "ViewJusticeTable");
        if (!allowedMoleculeIds.Contains(MoleculeId.Value))
            return Forbid();

        // Period: 30-day window centered on the calendar's anchor.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var anchor = today;
        if (!string.IsNullOrEmpty(Start) && DateOnly.TryParse(Start, out var parsed)) anchor = parsed;
        var periodStart = anchor.AddDays(-15);
        var periodEnd = anchor.AddDays(15);

        var query = new JusticeQuery(
            Scope: JusticeScope.Molecule,
            ScopeId: MoleculeId,
            PeriodStart: periodStart,
            PeriodEnd: periodEnd,
            WorkType: JusticeWorkType.Chore,
            ExcludeExemptShifts: false,                  // chores have no exempt analogue
            Level: JusticeLevel.CompaniesInMolecule,
            ChoreCategoryId: ChoreCategoryFilter);       // Phase 5: optional chore-category narrowing

        var view = await _justiceService.GetInContextViewAsync(query, ct);
        return new JsonResult(BuildJusticeJson(view));
    }

    private object BuildJusticeJson(InContextJusticeViewModel view)
    {
        return new
        {
            query = new
            {
                scope = view.Query.Scope.ToString(),
                scopeId = view.Query.ScopeId,
                level = view.Query.Level.ToString(),
                workType = view.Query.WorkType.ToString(),
                choreCategoryId = view.Query.ChoreCategoryId,
                periodStart = view.Query.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                periodEnd = view.Query.PeriodEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            },
            spreadIndex = view.SpreadIndex,
            spreadSeverity = view.SpreadSeverity,
            spreadLabel = _localizer[view.SpreadLabelKey].Value,
            mostOver = view.MostOver is null ? null : new { name = view.MostOver.Name, deviationPercent = view.MostOver.DeviationPercent },
            mostUnder = view.MostUnder is null ? null : new { name = view.MostUnder.Name, deviationPercent = view.MostUnder.DeviationPercent },
            rows = view.Rows.Select(r => new { id = r.Id, name = r.Name, actual = r.Actual, expected = r.Expected, deviationPercent = r.DeviationPercent, band = r.Band.ToString() }),
            maxRibbonValue = view.MaxRibbonValue,
            whereToFocus = view.WhereToFocus.Select(h => new { kind = h.Kind, shiftInstanceId = h.ShiftInstanceId, date = h.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), label = h.Label, deficit = h.Deficit, companyId = h.CompanyId, jobTypeId = h.JobTypeId, dutyTypeValue = h.DutyTypeValue, userId = h.UserId, moleculeId = MoleculeId }),
            fullViewUrl = view.FullViewUrl,
            noneLabel = _localizer["Justice_None"].Value,
            noHolesLabel = _localizer["Justice_Panel_NoHolesChores"].Value
        };
    }

    // Phase 2d helper: row IDs on chore/onduty calendars are prefixed strings ("user-42", "dutytype-0").
    // The eligibility handler accepts the raw value to keep frontend semantics simple; this helper
    // strips the prefix server-side and rejects mismatches with a 400 to prevent cross-row-kind probes.
    private static bool TryParseRowId(string? raw, string expectedPrefix, out int id)
    {
        id = 0;
        if (string.IsNullOrEmpty(raw)) return false;
        var prefix = expectedPrefix + "-";
        if (!raw.StartsWith(prefix, StringComparison.Ordinal)) return false;
        return int.TryParse(raw.AsSpan(prefix.Length), out id);
    }

    /// <summary>
    /// Phase 2d — JSON endpoint that ranks candidate users to fill a specific chore hole.
    /// Inputs: <paramref name="rowId"/> is the Chore-calendar row identifier ("user-{userId}"),
    /// <paramref name="date"/> is the target date.
    /// SECURITY-AUDITED: MoleculeId is page-model-only — never accepted from query string here
    /// because that would be an IDOR vector (caller could probe unauthorized molecules).
    /// </summary>
    public async Task<IActionResult> OnGetJusticeEligibilityAsync(string? rowId, string? date, CancellationToken ct)
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var currentUserId))
            return Forbid();

        if (!MoleculeId.HasValue)
            return new JsonResult(new { error = "no_scope" });

        var allowedMoleculeIds = await _grantService.GetAccessibleMoleculeIdsForGrantAsync(currentUserId, "ViewJusticeTable");
        if (!allowedMoleculeIds.Contains(MoleculeId.Value))
            return Forbid();

        if (!TryParseRowId(rowId, "user", out var targetUserId))
            return BadRequest(new { error = "invalid_row_id" });

        if (string.IsNullOrEmpty(date) || !DateOnly.TryParse(date, out var workDate))
            return BadRequest(new { error = "invalid_date" });

        // Defense-in-depth: verify the target user's company is in this molecule.
        // SECURITY-AUDITED: Chore.MoleculeId is direct on the entity; this join confirms the
        // candidate user belongs to the requested molecule. MoleculeId is sourced from the page
        // model — never from user input.
        var targetCompanyId = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == targetUserId)
            .Select(u => (int?)u.CompanyId)
            .FirstOrDefaultAsync(ct);
        if (targetCompanyId is null) return BadRequest(new { error = "invalid_user" });

        var targetMoleculeId = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => c.Id == targetCompanyId.Value)
            .Select(c => c.MoleculeId)
            .FirstOrDefaultAsync(ct);
        if (targetMoleculeId != MoleculeId.Value)
            return Forbid();

        DateOnly periodStart, periodEnd;
        ResolveJusticePeriod(out periodStart, out periodEnd);

        var parentScope = new JusticeQuery(
            Scope: JusticeScope.Company,
            ScopeId: targetCompanyId.Value,
            PeriodStart: periodStart,
            PeriodEnd: periodEnd,
            WorkType: JusticeWorkType.Chore,
            ExcludeExemptShifts: false,
            Level: JusticeLevel.UsersInCompany);

        var hole = new HoleSelector(
            Kind: "chore",
            ShiftInstanceId: null,
            Date: workDate,
            CompanyId: targetCompanyId.Value,
            JobTypeId: null,
            DutyTypeValue: null,
            MoleculeId: MoleculeId.Value,
            ParentScope: parentScope);

        var result = await _justiceService.GetEligibleCandidatesAsync(hole, ct);
        return new JsonResult(BuildChoreEligibilityJson(result, workDate, targetUserId));
    }

    /// <summary>
    /// Phase 2d — JSON endpoint previewing impact of a hypothetical chore assignment.
    /// </summary>
    public async Task<IActionResult> OnGetJusticePreviewAsync(int userId, string? date, CancellationToken ct)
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

        var targetCompanyId = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == userId)
            .Select(u => (int?)u.CompanyId)
            .FirstOrDefaultAsync(ct);
        if (targetCompanyId is null) return BadRequest(new { error = "invalid_user" });

        var targetMoleculeId = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => c.Id == targetCompanyId.Value)
            .Select(c => c.MoleculeId)
            .FirstOrDefaultAsync(ct);
        if (targetMoleculeId != MoleculeId.Value)
            return Forbid();

        DateOnly periodStart, periodEnd;
        ResolveJusticePeriod(out periodStart, out periodEnd);

        var parentScope = new JusticeQuery(
            Scope: JusticeScope.Company,
            ScopeId: targetCompanyId.Value,
            PeriodStart: periodStart,
            PeriodEnd: periodEnd,
            WorkType: JusticeWorkType.Chore,
            ExcludeExemptShifts: false,
            Level: JusticeLevel.UsersInCompany);

        var hole = new HoleSelector(
            Kind: "chore",
            ShiftInstanceId: null,
            Date: workDate,
            CompanyId: targetCompanyId.Value,
            JobTypeId: null,
            DutyTypeValue: null,
            MoleculeId: MoleculeId.Value,
            ParentScope: parentScope);

        var preview = await _justiceService.PreviewImpactAsync(new SimulatedAssignment(userId, hole), ct);
        return new JsonResult(BuildPreviewJson(preview));
    }

    private void ResolveJusticePeriod(out DateOnly start, out DateOnly end)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var anchor = today;
        if (!string.IsNullOrEmpty(Start) && DateOnly.TryParse(Start, out var parsed)) anchor = parsed;
        start = anchor.AddDays(-15);
        end = anchor.AddDays(15);
    }

    private object BuildChoreEligibilityJson(EligibleCandidatesViewModel result, DateOnly date, int targetUserId)
    {
        return new
        {
            kind = "chore",
            date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            moleculeId = MoleculeId,
            targetUserId,
            candidates = result.Candidates.Select(c => new
            {
                userId = c.UserId,
                displayName = c.DisplayName,
                avatarUrl = c.AvatarUrl,
                actual = c.Actual,
                expected = c.Expected,
                deviationPercent = c.DeviationPercent,
                band = c.Band.ToString(),
                isHardBlocked = c.Eligibility.IsHardBlocked,
                warnings = c.Eligibility.WarningKeys
            }),
            hardBlocked = result.HardBlocked.Select(c => new
            {
                userId = c.UserId,
                displayName = c.DisplayName,
                avatarUrl = c.AvatarUrl,
                band = c.Band.ToString(),
                hardBlockReason = c.Eligibility.HardBlockReason
            })
        };
    }

    private static object BuildPreviewJson(ImpactPreviewViewModel p) => new
    {
        spreadIndexBefore = p.SpreadIndexBefore,
        spreadSeverityBefore = p.SpreadSeverityBefore,
        spreadIndexAfter = p.SpreadIndexAfter,
        spreadSeverityAfter = p.SpreadSeverityAfter,
        candidateActualBefore = p.CandidateActualBefore,
        candidateActualAfter = p.CandidateActualAfter,
        candidateDeviationBefore = p.CandidateDeviationBefore,
        candidateDeviationAfter = p.CandidateDeviationAfter
    };

    // ===================== Draft Mode (Spec C) — chores draft handlers =====================
    // These mirror the shifts draft handlers on Table.cshtml.cs but are keyed by (userId, date) coordinates and
    // scoped to Surface=Chores. Antiforgery is enforced (the JS sends the RequestVerificationToken header from
    // the layout-rendered token). Commit re-authorizes every touched cell per-surface inside the lifecycle tx.

    private int? CurrentUserIdOrNull()
        => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var uid) ? uid : (int?)null;

    private Task<bool> OwnsActiveChoreDraftAsync(int draftSessionId, int userId)
        => _db.DraftSessions.AnyAsync(d => d.Id == draftSessionId && d.OwnerUserId == userId
            && d.Surface == DraftSurface.Chores && d.Status == DraftSessionStatus.Active);

    public async Task<IActionResult> OnPostEnterChoreDraftAsync([FromBody] EnterChoreDraftRequest request)
    {
        if (CurrentUserIdOrNull() is not int userId)
            return new JsonResult(new { success = false }) { StatusCode = 401 };
        // Draft entry requires the chore-assignment grant (the page hides the button otherwise; re-check here).
        if (!await _grantService.HasGrantAsync(userId, "AssignChores"))
            return new JsonResult(new { success = false }) { StatusCode = 403 };

        var scope = new DraftScope(DraftSurface.Chores, request.MoleculeId, JobTypeId: null,
            AreaId: null, request.WeekStart, request.WeekEnd);
        var draft = await _draftLifecycle.EnterAsync(userId, scope);
        return new JsonResult(new { success = true, draftSessionId = draft.Id });
    }

    public async Task<IActionResult> OnPostDraftChoreStageAsync([FromBody] DraftChoreStageRequest request)
    {
        if (CurrentUserIdOrNull() is not int userId)
            return new JsonResult(new { success = false }) { StatusCode = 401 };
        if (!await OwnsActiveChoreDraftAsync(request.DraftSessionId, userId))
            return new JsonResult(new { success = false, error = _localizer["Calendar_Error_DraftInactive"].Value }) { StatusCode = 409 };
        if (!DateOnly.TryParse(request.Date, out var date))
            return new JsonResult(new { success = false }) { StatusCode = 400 };
        if (string.IsNullOrWhiteSpace(request.Title))
            return new JsonResult(new { success = false }) { StatusCode = 400 };

        var descriptor = ShiftManager.Models.DraftChoreDescriptor.Create(
            request.ChoreTypeId, request.Title, ParseTime(request.StartTime), ParseTime(request.EndTime), request.Notes);
        await _draftChoreService.StageChoreAsync(request.DraftSessionId, request.UserId, date, descriptor);
        return new JsonResult(new { success = true, draft = true });
    }

    public async Task<IActionResult> OnPostDraftChoreClearAsync([FromBody] DraftChoreClearRequest request)
    {
        if (CurrentUserIdOrNull() is not int userId)
            return new JsonResult(new { success = false }) { StatusCode = 401 };
        if (!await OwnsActiveChoreDraftAsync(request.DraftSessionId, userId))
            return new JsonResult(new { success = false, error = _localizer["Calendar_Error_DraftInactive"].Value }) { StatusCode = 409 };
        if (!DateOnly.TryParse(request.Date, out var date))
            return new JsonResult(new { success = false }) { StatusCode = 400 };
        if (string.IsNullOrEmpty(request.DescriptorKey))
            return new JsonResult(new { success = false }) { StatusCode = 400 };

        await _draftChoreService.ClearChoreAsync(request.DraftSessionId, request.UserId, date, request.DescriptorKey);
        return new JsonResult(new { success = true, draft = true });
    }

    public async Task<IActionResult> OnPostCommitChoreDraftAsync([FromBody] DraftChoreActionRequest request)
    {
        if (CurrentUserIdOrNull() is not int userId)
            return new JsonResult(new { success = false }) { StatusCode = 401 };
        if (!await OwnsActiveChoreDraftAsync(request.DraftSessionId, userId))
            return new JsonResult(new { success = false, error = _localizer["Calendar_Error_DraftInactive"].Value }) { StatusCode = 409 };

        // FND-07 (PDR-05): annotationResolutions are read only while the annotation switch is on (switch off: ignored,
        // as before). An unresolved clash or a foreign changeId rolls the WHOLE commit back (scheduling cells included).
        var (resolutionError, annotationResolutions) = await ShiftManager.Pages.Api.Calendar.Annotations.DraftAnnotationWire
            .ReadCommitResolutionsAsync(_annotationFeature, request.AnnotationResolutions);
        if (resolutionError != null)
            return resolutionError;
        DraftCommitResult result;
        try
        {
            result = await _draftLifecycle.CommitAsync(request.DraftSessionId, userId, annotationResolutions);
        }
        catch (ShiftManager.Services.Annotations.AnnotationClashException ex)
        {
            return ShiftManager.Pages.Api.Calendar.Annotations.DraftAnnotationWire.ClashesResult(ex.Clashes);
        }
        catch (ShiftManager.Services.Annotations.AnnotationResolutionException ex)
        {
            return ShiftManager.Pages.Api.Calendar.Annotations.DraftAnnotationWire.InvalidResolutionsResult(ex.ChangeIds);
        }
        // Per-cell policy (Spec F §5): the session commits; some cells may be Skipped (drifted) or Unauthorized.
        var applied = result.Applied.Select(c => new { rowId = c.RowId, date = c.WorkDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), label = c.Label });
        var skipped = result.Skipped.Select(c => new { rowId = c.RowId, date = c.WorkDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), label = c.Label });
        var unauthorized = result.Unauthorized.Select(c => new { rowId = c.RowId, date = c.WorkDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), label = c.Label });
        var issues = result.ValidationIssues.Select(i => new { rowId = i.RowId, date = i.WorkDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), i.UserId, i.Message });
        if (result.Annotations is not { } annotations)
            return new JsonResult(new
            {
                success = result.Committed,
                applied,
                appliedCount = result.Applied.Count,
                skipped,
                unauthorized,
                issues,
                notifiedGroups = result.NotifiedGroups
            });
        // FND-07: + the annotation summary (switch on, or staged annotations dropped by a switch-off commit).
        return new JsonResult(new
        {
            success = result.Committed,
            applied,
            appliedCount = result.Applied.Count,
            skipped,
            unauthorized,
            issues,
            notifiedGroups = result.NotifiedGroups,
            annotationsApplied = annotations.Applied,
            annotationsNotPublished = annotations.NotPublished,
            annotationsKeptLive = annotations.KeptLive,
            annotationsUnauthorized = annotations.Unauthorized.Select(ShiftManager.Pages.Api.Calendar.Annotations.DraftAnnotationWire.Refused),
            annotationsRejected = annotations.Rejected.Select(ShiftManager.Pages.Api.Calendar.Annotations.DraftAnnotationWire.Refused)
        });
    }

    public async Task<IActionResult> OnPostDiscardChoreDraftAsync([FromBody] DraftChoreActionRequest request)
    {
        if (CurrentUserIdOrNull() is not int userId)
            return new JsonResult(new { success = false }) { StatusCode = 401 };
        // Allow discarding any of your own chores sessions (active or stale), not others'.
        var owns = await _db.DraftSessions.AnyAsync(d => d.Id == request.DraftSessionId
            && d.OwnerUserId == userId && d.Surface == DraftSurface.Chores);
        if (!owns)
            return new JsonResult(new { success = false }) { StatusCode = 403 };
        await _draftLifecycle.DiscardAsync(request.DraftSessionId, userId);
        return new JsonResult(new { success = true });
    }

    private static TimeOnly? ParseTime(string? s)
        => TimeOnly.TryParseExact(s, "HH:mm", CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) ? t : (TimeOnly?)null;

    public class EnterChoreDraftRequest
    {
        public int MoleculeId { get; set; }
        public DateOnly WeekStart { get; set; }
        public DateOnly WeekEnd { get; set; }
    }
    public class DraftChoreActionRequest
    {
        public int DraftSessionId { get; set; }
        /// <summary>FND-07: <c>[{ changeId, choice: "keepLive" | "useDraft", liveVersion }]</c> on a commit (liveVersion required for useDraft, R113); read with the annotation
        /// serializer options, and only while the annotation switch is on.</summary>
        public System.Text.Json.JsonElement? AnnotationResolutions { get; set; }
    }
    public class DraftChoreStageRequest
    {
        public int DraftSessionId { get; set; }
        public int UserId { get; set; }
        public string Date { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public int? ChoreTypeId { get; set; }
        public string? StartTime { get; set; }
        public string? EndTime { get; set; }
        public string? Notes { get; set; }
    }
    public class DraftChoreClearRequest
    {
        public int DraftSessionId { get; set; }
        public int UserId { get; set; }
        public string Date { get; set; } = string.Empty;
        public string DescriptorKey { get; set; } = string.Empty;
    }
}
