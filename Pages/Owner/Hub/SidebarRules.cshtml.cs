using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Helpers;
using ShiftManager.Models.Navigation;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;

namespace ShiftManager.Pages.Owner.Hub;

/// <summary>
/// Sidebar rules (R167, PT-19/PT-20): the Owner-only page, in the Access hub, where the rules that hide navigation items per
/// role template, job type, molecule and desk are edited, with "covers N people" and "preview as user".
///
/// <para><b>Who.</b> The whole page - every handler - sits behind <c>Grant:AdminAccess</c> (held only by the Owner template), the
/// same policy as its navigation link. The handlers that read across desks (coverage count, person search, preview) rely on that
/// gate; each says so where it bypasses the tenant filter.</para>
///
/// <para><b>Writes.</b> Save and delete are POST handlers (antiforgery on, as for every Razor Page post) and answer with
/// POST-redirect-GET. A refused save (a never-hide page in the set, a bad name or key, nothing to hide) answers HTTP 400 and shows
/// the editor again with the Owner's choices; nothing is stored and no audit row is written. A saved or deleted rule writes
/// <c>SidebarRuleSaved</c> / <c>SidebarRuleDeleted</c> with the filters and item keys in <c>Details</c>
/// (<see cref="SidebarRuleAuditDetails"/>). Hiding is cosmetic: no grant, role or page policy changes.</para>
/// </summary>
[Authorize(Policy = "Grant:AdminAccess")]
public class SidebarRulesModel : PageModel
{
    private const string EntityType = nameof(SidebarHideRule);
    private const int SearchLimit = 20;
    private const int SearchMinLength = 2;

    private readonly ISidebarRuleService _rules;
    private readonly INavPreviewService _preview;
    private readonly AppDbContext _db;
    private readonly IAuditLogService _audit;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly ILogger<SidebarRulesModel> _logger;

    public SidebarRulesModel(
        ISidebarRuleService rules,
        INavPreviewService preview,
        AppDbContext db,
        IAuditLogService audit,
        IStringLocalizer<SharedResources> localizer,
        ILogger<SidebarRulesModel> logger)
    {
        _rules = rules;
        _preview = preview;
        _db = db;
        _audit = audit;
        _localizer = localizer;
        _logger = logger;
    }

    /// <summary>What the view renders; set by the GET handler and by a refused save.</summary>
    public SidebarRulesViewModel View { get; private set; } = new();

    /// <summary>The form of one rule, as the editor posts it (field names <c>input.*</c>).</summary>
    public sealed class RuleInput
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public int? RoleTemplateId { get; set; }
        public int? JobTypeId { get; set; }
        public int? MoleculeId { get; set; }
        public int? DeskCompanyId { get; set; }

        /// <summary>The ticked eye boxes: <c>NavNode.LocKey</c> values (unknown stored keys included).</summary>
        public List<string>? HiddenKeys { get; set; }
    }

    // ---- editor (GET) -------------------------------------------------------------------------------------------------

    public async Task<IActionResult> OnGetAsync(int? ruleId)
    {
        SidebarHideRule? rule = null;
        if (ruleId is int id)
        {
            rule = await _rules.GetRuleAsync(id);
            if (rule is null)
            {
                // A stale link (another Owner deleted the rule): back to the list, with a message.
                TempData["ErrorMessage"] = _localizer["SidebarRules_NotFound"].Value;
                return RedirectToPage();
            }
        }

        var hidden = rule is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : rule.Items.Select(i => i.NavKey).ToHashSet(StringComparer.Ordinal);
        var editor = await BuildEditorAsync(
            rule?.Id, rule?.Name ?? string.Empty, rule?.RoleTemplateId, rule?.JobTypeId, rule?.MoleculeId, rule?.DeskCompanyId, hidden);
        View = await BuildViewAsync(editor);
        return Page();
    }

    // ---- writes (POST) ------------------------------------------------------------------------------------------------

    public async Task<IActionResult> OnPostSaveRuleAsync(RuleInput input)
    {
        input ??= new RuleInput();
        var keys = input.HiddenKeys ?? new List<string>();

        var result = await _rules.SaveRuleAsync(
            new SidebarRuleInput(input.Id, input.Name, input.RoleTemplateId, input.JobTypeId, input.MoleculeId, input.DeskCompanyId, keys),
            CurrentUserId());

        switch (result.Status)
        {
            case SidebarRuleSaveStatus.Saved:
            {
                var after = result.After!;
                var created = result.Before is null;
                // PT-22: an AuditEntry with no CompanyId, so the row belongs to the desk the SERVER resolves (the viewed desk), never to
                // a value from the request (the rule's own desk filter is data, not the audit desk).
                await _audit.LogAsync(new AuditEntry(
                    "SidebarRuleSaved", EntityType, after.Id,
                    string.Create(CultureInfo.InvariantCulture, $"Sidebar rule {RuleLabel(after.Id, after.Name)} {(created ? "created" : "updated")}"),
                    SidebarRuleAuditDetails.ForSave(result.Before, after)));
                TempData["SuccessMessage"] = _localizer["SidebarRules_Saved"].Value;
                return RedirectToPage(new { ruleId = after.Id });
            }

            case SidebarRuleSaveStatus.NotFound:
                TempData["ErrorMessage"] = _localizer["SidebarRules_NotFound"].Value;
                return RedirectToPage();

            default:
                return await RefuseAsync(input, keys, result);
        }
    }

    public async Task<IActionResult> OnPostDeleteRuleAsync(int ruleId)
    {
        var deleted = await _rules.DeleteRuleAsync(ruleId);
        if (deleted is null)
        {
            TempData["ErrorMessage"] = _localizer["SidebarRules_NotFound"].Value;
            return RedirectToPage();
        }

        await _audit.LogAsync(new AuditEntry(
            "SidebarRuleDeleted", EntityType, deleted.Id,
            string.Create(CultureInfo.InvariantCulture, $"Sidebar rule {RuleLabel(deleted.Id, deleted.Name)} deleted"),
            SidebarRuleAuditDetails.ForDelete(deleted)));
        TempData["SuccessMessage"] = _localizer["SidebarRules_Deleted"].Value;
        return RedirectToPage();
    }

    /// <summary>"'name' (id)" on one line (a posted name may hold line breaks; an audit description is one line).</summary>
    private static string RuleLabel(int id, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"'{string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}' ({id})");

    /// <summary>A refused save: HTTP 400, the editor again with what the Owner chose, the reason on top. Nothing was written.</summary>
    private async Task<IActionResult> RefuseAsync(RuleInput input, List<string> postedKeys, SidebarRuleSaveResult result)
    {
        _logger.LogInformation("Sidebar rule save refused: {Status} (rule {RuleId})", result.Status, input.Id);

        // The Owner's choices, as posted: keys the registry knows tick their boxes; a key the rule already stores stays listed as an
        // unknown item. Anything else (a forged key, one too long to be stored) is not echoed back as a row.
        var stored = input.Id is int ruleId && await _rules.GetRuleAsync(ruleId) is { } existing
            ? existing.Items.Select(i => i.NavKey).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var hidden = postedKeys.Select(k => k?.Trim())
            .Where(k => !string.IsNullOrEmpty(k) && k.Length <= SidebarRuleService.MaxKeyLength
                && (SidebarRuleService.IsRegistryKey(k) || stored.Contains(k)))
            .Select(k => k!).ToHashSet(StringComparer.Ordinal);
        var editor = await BuildEditorAsync(
            input.Id, input.Name ?? string.Empty,
            PositiveOrNull(input.RoleTemplateId), PositiveOrNull(input.JobTypeId), PositiveOrNull(input.MoleculeId), PositiveOrNull(input.DeskCompanyId),
            hidden);

        View = await BuildViewAsync(
            editor,
            errorKey: ErrorKeyFor(result.Status),
            errorItemKeys: result.RefusedKeys ?? Array.Empty<string>());
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return Page();
    }

    private static string ErrorKeyFor(SidebarRuleSaveStatus status) => status switch
    {
        SidebarRuleSaveStatus.NameRequired => "SidebarRules_Err_NameRequired",
        SidebarRuleSaveStatus.NameTooLong => "SidebarRules_Err_NameTooLong",
        SidebarRuleSaveStatus.BadFilter => "SidebarRules_Err_BadFilter",
        SidebarRuleSaveStatus.KeyTooLong => "SidebarRules_Err_KeyTooLong",
        SidebarRuleSaveStatus.NeverHideKey => "SidebarRules_Err_NeverHide",
        SidebarRuleSaveStatus.NoItems => "SidebarRules_Err_NoItems",
        SidebarRuleSaveStatus.UnknownKey => "SidebarRules_Err_UnknownKey",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Not a refusal"),
    };

    // ---- reads for the script (GET, JSON) -----------------------------------------------------------------------------

    /// <summary>"Covers N people" for the filters on screen (the rule need not be saved). A number, never a person.</summary>
    public async Task<IActionResult> OnGetCoverageAsync(int? roleTemplateId, int? jobTypeId, int? moleculeId, int? deskCompanyId)
    {
        var count = await _rules.CountCoveredUsersAsync(new SidebarHideRule
        {
            RoleTemplateId = roleTemplateId,
            JobTypeId = jobTypeId,
            MoleculeId = moleculeId,
            DeskCompanyId = deskCompanyId,
        });
        return new JsonResult(new { count });
    }

    /// <summary>People of every desk, by name or email, for the preview's picker (active people only, at most 20).</summary>
    public async Task<IActionResult> OnGetSearchUsersAsync(string? query)
    {
        var text = (query ?? string.Empty).Trim();
        if (text.Length < SearchMinLength) return new JsonResult(Array.Empty<object>());

        var pattern = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

        // SECURITY-AUDITED: IgnoreQueryFilters is SAFE here. The Owner picks any person of any desk, so the viewed-desk tenant
        // filter must not apply. The whole page is Grant:AdminAccess (Owner template only); the query returns at most 20
        // ACTIVE people and only the fields the picker shows (id, name, email, desk).
        var people = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.IsActive
                && (EF.Functions.Like(u.DisplayName, pattern, "\\") || EF.Functions.Like(u.Email, pattern, "\\")))
            .OrderBy(u => u.DisplayName).ThenBy(u => u.Id)
            .Take(SearchLimit)
            .Select(u => new { u.Id, u.DisplayName, u.Email, u.CompanyId })
            .ToListAsync();

        var desks = await DeskNamesAsync(people.Select(p => p.CompanyId));
        return new JsonResult(people.Select(p => new
        {
            id = p.Id,
            name = p.DisplayName,
            email = p.Email,
            desk = desks.GetValueOrDefault(p.CompanyId),
        }));
    }

    /// <summary>The sidebar of the chosen person (the grants and the rules of THAT person, never the caller's), as a JSON tree.</summary>
    public async Task<IActionResult> OnGetPreviewAsync(int userId)
    {
        // SECURITY-AUDITED: IgnoreQueryFilters is SAFE here: bounded to the ONE id the Owner chose, Grant:AdminAccess page,
        // and only the display name and home desk are read (shown in the preview's heading).
        var target = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.DisplayName, u.CompanyId })
            .FirstOrDefaultAsync();
        if (target is null) return NotFound();

        var tree = await _preview.PreviewForUserAsync(userId);
        var desks = await DeskNamesAsync(new[] { target.CompanyId });
        return new JsonResult(new
        {
            user = new { id = target.Id, name = target.DisplayName, desk = desks.GetValueOrDefault(target.CompanyId) },
            items = tree.Select(PreviewItem).ToList(),
        });
    }

    private object PreviewItem(NavNode node) => new
    {
        key = node.LocKey,
        label = PreviewLabel(node),
        route = node.Route,
        children = node.ChildNodes.Select(PreviewItem).ToList(),
    };

    /// <summary>The label the sidebar shows: a person who sees only the Calendars subgroup of Scheduling gets "My Schedule"
    /// (the same rule as <c>_NavSidebar.cshtml</c>, which is byte-pinned and so is not shared).</summary>
    private string PreviewLabel(NavNode node)
    {
        var viewerScheduling = node.LocKey == "Nav2_Scheduling"
            && !node.ChildNodes.Any(c => c.LocKey is "Nav2_Sched_Planning" or "Nav2_Sched_Definitions" or "Nav2_Eligibility" or "Nav2_Rules");
        return _localizer[viewerScheduling ? "Nav2_MyScheduleLabel" : node.LocKey].Value;
    }

    // ---- view building ------------------------------------------------------------------------------------------------

    private async Task<SidebarRuleEditor> BuildEditorAsync(
        int? ruleId, string name, int? roleTemplateId, int? jobTypeId, int? moleculeId, int? deskCompanyId, IReadOnlySet<string> hidden)
    {
        var covers = await _rules.CountCoveredUsersAsync(new SidebarHideRule
        {
            RoleTemplateId = roleTemplateId,
            JobTypeId = jobTypeId,
            MoleculeId = moleculeId,
            DeskCompanyId = deskCompanyId,
        });

        var tree = new List<SidebarTreeEntry>();
        var registryKeys = new HashSet<string>(StringComparer.Ordinal);
        void Walk(NavNode node, string parent, int depth)
        {
            registryKeys.Add(node.LocKey);
            var neverHide = NavTreeFilter.IsNeverHide(node);
            tree.Add(new SidebarTreeEntry
            {
                Key = node.LocKey,
                ParentKey = parent,
                Depth = depth,
                IsGroup = node.IsGroup,
                Route = node.Route,
                NeverHide = neverHide,
                PartlyHideable = node.IsGroup && !neverHide && Descendants(node).Any(NavTreeFilter.IsNeverHide),
                Checked = !neverHide && hidden.Contains(node.LocKey),
            });
            foreach (var child in node.ChildNodes) Walk(child, node.LocKey, depth + 1);
        }
        foreach (var root in NavRegistry.Root) Walk(root, string.Empty, 0);

        return new SidebarRuleEditor
        {
            RuleId = ruleId,
            Name = name,
            RoleTemplateId = roleTemplateId,
            JobTypeId = jobTypeId,
            MoleculeId = moleculeId,
            DeskCompanyId = deskCompanyId,
            Covers = covers,
            Tree = tree,
            UnknownKeys = hidden.Where(k => !registryKeys.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList(),
        };
    }

    private static IEnumerable<NavNode> Descendants(NavNode node)
    {
        foreach (var child in node.ChildNodes)
        {
            yield return child;
            foreach (var grandChild in Descendants(child)) yield return grandChild;
        }
    }

    private async Task<SidebarRulesViewModel> BuildViewAsync(
        SidebarRuleEditor editor, string? errorKey = null, IReadOnlyList<string>? errorItemKeys = null)
    {
        // Role templates, job types, molecules and desks carry no tenant filter (they are the organisation's own structure).
        var roleTemplates = await _db.RoleTemplates.AsNoTracking().OrderBy(r => r.SortOrder).ThenBy(r => r.Key).ToListAsync();
        var roleOptions = roleTemplates
            .Select(r => new FilterOption(r.Id, RoleDisplayHelper.GetRoleDisplayName(_localizer, r)))
            .ToList();

        var jobRows = await (
            from j in _db.JobTypes.AsNoTracking()
            join a in _db.Areas.AsNoTracking() on j.AreaId equals a.Id into areas
            from a in areas.DefaultIfEmpty()
            orderby j.SortOrder, j.Name
            select new { j.Id, j.Name, j.DisplayName, AreaName = a == null ? null : (a.DisplayName != "" ? a.DisplayName : a.Name) })
            .ToListAsync();
        var jobOptions = jobRows.Select(j =>
        {
            var text = string.IsNullOrWhiteSpace(j.DisplayName) ? j.Name : j.DisplayName;
            // The same job type name can exist in several areas (job types are area-scoped); name the area then.
            var clash = jobRows.Count(o => string.Equals(o.DisplayName.Length > 0 ? o.DisplayName : o.Name, text, StringComparison.Ordinal)) > 1;
            return new FilterOption(j.Id, clash && !string.IsNullOrEmpty(j.AreaName) ? $"{text} ({j.AreaName})" : text);
        }).ToList();

        var molecules = await _db.Molecules.AsNoTracking().OrderBy(m => m.SortOrder).ThenBy(m => m.Name).ToListAsync();
        var moleculeOptions = molecules
            .Select(m => new FilterOption(m.Id, string.IsNullOrWhiteSpace(m.DisplayName) ? m.Name : m.DisplayName))
            .ToList();

        var companies = await _db.Companies.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync();
        var deskOptions = companies.Select(c => new FilterOption(c.Id, c.LocalizedName)).ToList();

        var stored = await _rules.ListRulesAsync();
        var creators = await CreatorNamesAsync(stored.Select(r => r.CreatedByUserId));
        var roleNames = roleOptions.ToDictionary(o => o.Id, o => o.Text);
        var jobNames = jobOptions.ToDictionary(o => o.Id, o => o.Text);
        var moleculeNames = moleculeOptions.ToDictionary(o => o.Id, o => o.Text);
        var deskNames = deskOptions.ToDictionary(o => o.Id, o => o.Text);

        // One query for every rule's "covers N people" (not one per rule).
        var coverCounts = await _rules.CountCoveredUsersForRulesAsync(stored);
        var rows = new List<SidebarRuleRow>();
        for (var i = 0; i < stored.Count; i++)
        {
            var rule = stored[i];
            rows.Add(new SidebarRuleRow
            {
                Id = rule.Id,
                Name = rule.Name,
                Role = Describe(rule.RoleTemplateId, roleNames),
                Job = Describe(rule.JobTypeId, jobNames),
                Molecule = Describe(rule.MoleculeId, moleculeNames),
                Desk = Describe(rule.DeskCompanyId, deskNames),
                ItemCount = rule.Items.Count,
                Covers = coverCounts[i],
                CreatorName = rule.CreatedByUserId is int by && creators.TryGetValue(by, out var creator) ? creator : null,
            });
        }

        return new SidebarRulesViewModel
        {
            Rules = rows,
            Editor = editor,
            RoleTemplates = roleOptions,
            JobTypes = jobOptions,
            Molecules = moleculeOptions,
            Desks = deskOptions,
            ErrorKey = errorKey,
            ErrorItemKeys = errorItemKeys ?? Array.Empty<string>(),
        };
    }

    private static FilterText Describe(int? id, IReadOnlyDictionary<int, string> names) =>
        id is null
            ? new FilterText(FilterTextKind.All, null)
            : names.TryGetValue(id.Value, out var text)
                ? new FilterText(FilterTextKind.Named, text)
                // A dangling id (its target was deleted) matches nobody: shown as unknown, never as "all".
                : new FilterText(FilterTextKind.Unknown, null);

    private async Task<Dictionary<int, string>> CreatorNamesAsync(IEnumerable<int?> ids)
    {
        var wanted = ids.Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        if (wanted.Count == 0) return new Dictionary<int, string>();

        // SECURITY-AUDITED: IgnoreQueryFilters is SAFE here: bounded to the creator ids stored on the rules, Grant:AdminAccess
        // page, display names only. A creator on another desk (or deleted: then absent) must still be named or shown unknown.
        return await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => wanted.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName);
    }

    private async Task<Dictionary<int, string>> DeskNamesAsync(IEnumerable<int> ids)
    {
        var wanted = ids.Distinct().ToList();
        // Company carries no tenant filter; the names are read for the desks of the people just found.
        var rows = await _db.Companies.AsNoTracking().Where(c => wanted.Contains(c.Id)).ToListAsync();
        return rows.ToDictionary(c => c.Id, c => c.LocalizedName);
    }

    private static int? PositiveOrNull(int? id) => id is > 0 ? id : null;

    private int? CurrentUserId() =>
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
}
