using ShiftManager.Models;

namespace ShiftManager.Services;

public interface IGrantService
{
    // Grant checking
    Task<bool> HasGrantAsync(int userId, string grantKey);
    Task<bool> HasGrantAsync(int userId, string grantKey, GrantScope scope);
    Task<bool> HasGrantWithScopeAsync(int userId, string grantKey, int? projectId = null, int? areaId = null,
        int? moleculeId = null, int? departmentId = null, int? companyId = null, int? jobTypeId = null,
        int? targetUserId = null);

    /// <summary>
    /// OC-PERF: the batched form of <c>HasGrantWithScopeAsync(userId, grantKey, companyId: CompanyId, targetUserId: TargetUserId)</c>
    /// for many requests: returns exactly the requests for which that call answers true. <see cref="GrantService"/> reads the
    /// grant rows and the desks' hierarchy once for the whole batch (and decides with the same matcher); this default body is
    /// the definition - one call per request - and is what any other implementation (a test double) gets.
    /// <para><b>Test doubles (Moq):</b> Moq does NOT run a default interface method unless the mock has
    /// <c>CallBase = true</c>; without it this member returns null and <c>OnDutyService</c>'s per-target rule
    /// (<c>EvaluateDutyScopeAsync</c>) throws a NullReferenceException. Every <c>Mock&lt;IGrantService&gt;</c> that reaches
    /// OnDutyService with an on-call grant set up must therefore be created as
    /// <c>new Mock&lt;IGrantService&gt; { CallBase = true }</c>, so this body reaches the mock's <c>HasGrantWithScopeAsync</c>
    /// setups and Verifies. Do not null-coalesce the result in OnDutyService: that would hide a broken double.</para>
    /// </summary>
    async Task<IReadOnlySet<(int CompanyId, int? TargetUserId)>> GetCompanyScopeMatchesAsync(int userId, string grantKey,
        IEnumerable<(int CompanyId, int? TargetUserId)> requests)
    {
        var matched = new HashSet<(int CompanyId, int? TargetUserId)>();
        foreach (var request in requests.Distinct())
        {
            if (await HasGrantWithScopeAsync(userId, grantKey, companyId: request.CompanyId, targetUserId: request.TargetUserId))
                matched.Add(request);
        }
        return matched;
    }

    /// <summary>
    /// Checks if the user has any calendar editing grant (shift, chore, or on-duty assignment).
    /// Used by text entry endpoints where multiple grant types authorize the same action.
    /// </summary>
    Task<bool> HasCalendarEditPermissionAsync(int userId);

    /// <summary>
    /// Gate for free-text QuickEntry creation/deletion on calendar cells. Broader than
    /// HasCalendarEditPermissionAsync: also accepts WriteOverviewNotes (grant 110) which every
    /// role has. Assignment actions still use HasCalendarEditPermissionAsync.
    /// </summary>
    Task<bool> HasCalendarNotePermissionAsync(int userId);

    /// <summary>
    /// Verifies note-writing access to the target user's company.
    /// Note tier (WriteOverviewNotes) → the grant's resolved accessible-company set. Molecule members
    ///   hold it at molecule scope (Issue 3), so they reach any company in their molecule; a purely
    ///   company-scoped note grant reaches only its own company.
    /// Manager tier (any assign grant) → additionally the accessible-company set from assign grants
    ///   (can extend beyond the note scope, e.g. an AreaAdmin's area-wide reach).
    /// Self-target (callerId == targetUserId) always allowed.
    /// </summary>
    Task<bool> CanReachUserForNoteAsync(int callerId, int targetUserId);

    // Grant queries
    Task<List<Grant>> GetUserGrantsAsync(int userId);
    Task<List<Grant>> GetUserGrantsByTypeAsync(int userId, int grantTypeId);
    Task<Grant?> GetGrantAsync(int grantId);
    Task<GrantType?> GetGrantTypeByKeyAsync(string key);
    Task<List<GrantType>> GetAllGrantTypesAsync();

    // Scope resolution - determines which entities a user can access based on their grants
    Task<List<int>> GetAccessibleCompanyIdsForGrantAsync(int userId, string grantKey);
    Task<List<int>> GetAccessibleMoleculeIdsForGrantAsync(int userId, string grantKey);

    /// <summary>The grants a role template says a user should hold, at their resolved scope.
    /// Shared by auto-grant application and the back-fill preview so they cannot disagree.</summary>
    Task<List<ExpectedAutoGrant>> GetExpectedAutoGrantsAsync(int roleTemplateId, GrantScope roleScope);

    /// <summary>
    /// THE single answer to "whose shifts may this user see" — the union of the caller's
    /// <c>ViewShifts</c> scope (company-level for most templates) and their <c>ViewAllShifts</c>
    /// scope (ExpandToMolecule for Lead/BRDirector/Director/MoleculeAdmin, ExpandToArea for
    /// AreaAdmin, ExpandToProject for Owner).
    ///
    /// Exists because <c>ViewAllShifts</c> was seeded, granted, and enforced NOWHERE: every caller
    /// asked <see cref="GetAccessibleCompanyIdsForGrantAsync"/> for "ViewShifts" alone, so a Lead —
    /// who holds ViewAllShifts at molecule scope precisely so they can see across their molecule's
    /// desks (RoleTemplateSeed:310) — resolved to their own single company. Routing every
    /// shift-visibility question through one method is what stops that from silently recurring.
    ///
    /// Callers must still validate any client-supplied company id against this set (anti-IDOR);
    /// this method answers "what may they see", not "is this request allowed".
    /// </summary>
    Task<List<int>> GetShiftVisibleCompanyIdsAsync(int userId);

    /// <summary>
    /// Returns the distinct Area ids the user can access for the given grant. An area is accessible
    /// if the user can access at least one molecule in it (via the molecule cascade) OR the user
    /// holds an Area/Project-scoped grant covering it (so an area with no molecules is still
    /// reported when an explicit area/project grant covers it). Mirrors the IgnoreQueryFilters
    /// cross-tenant semantics of <see cref="GetAccessibleMoleculeIdsForGrantAsync"/>.
    /// </summary>
    Task<List<int>> GetAccessibleAreaIdsForGrantAsync(int userId, string grantKey);

    Task<bool> HasGrantForCompanyAsync(int userId, string grantKey, int targetCompanyId);

    /// <summary>
    /// Company-scoped assign/MANAGER-tier permission (AdminAccess / AssignShifts / AssignChores /
    /// ManageOnDuty) resolved against <paramref name="companyId"/>. Excludes the universal
    /// WriteOverviewNotes note tier AND EditOnCallCalendar (a narrow on-call grant held by base
    /// employees) — used to gate approval-level actions (manual approved time-off entry) that must
    /// NOT be self-servable by every employee.
    /// </summary>
    Task<bool> HasCalendarAssignPermissionForCompanyAsync(int userId, int companyId);

    // Grant management
    Task<Grant?> GrantAsync(int userId, int grantTypeId, GrantScope scope, int? grantedByUserId = null, string? notes = null);
    Task<bool> RevokeAsync(int grantId, int? revokedByUserId = null);
    Task<bool> RevokeAllUserGrantsAsync(int userId, int? revokedByUserId = null);
    Task<bool> CanUserGrantAsync(int granterId, int grantTypeId, GrantScope targetScope);

    /// <summary>
    /// Scope-aware companion to the "you cannot give away more than you hold" rule that the grant pages apply: may
    /// <paramref name="actorUserId"/> hand out grant <paramref name="grantKey"/> at <paramref name="requestedScope"/>?
    ///
    /// True when the actor holds AdminAccess, or when one of the actor's OWN rows of that grant type covers the requested scope
    /// (same hierarchy coverage rules as <see cref="CanUserGrantAsync"/>), so a Lead who holds a grant for their molecule can
    /// pass it on inside that molecule and nowhere else. The requested scope must also be coherent (a desk inside the molecule
    /// inside the area it names; an id that does not exist or contradicts another id is refused), and an all-empty "self" scope
    /// is not delegable, except that with <paramref name="targetUserId"/> a scope that names nothing (the grant's "self only"
    /// form, which still lands on that user) is judged as the target's own desk.
    ///
    /// Unlike <see cref="CanUserGrantAsync"/> this does NOT require the actor's row to be marked CanGive, so it removes only
    /// out-of-reach assignments and leaves every in-reach assignment the pages allowed before. When
    /// <paramref name="requireCanGive"/> is set (the assignee will be allowed to pass the grant on) the covering row must itself
    /// carry CanGive, so nobody can mint more delegation than they were given.
    /// </summary>
    Task<bool> CanAssignAtScopeAsync(int actorUserId, string grantKey, GrantScope requestedScope, bool requireCanGive = false, int? targetUserId = null);

    // Auto-grants from roles
    Task ApplyAutoGrantsAsync(int userId, int roleTemplateId, GrantScope roleScope);

    /// <summary>What <see cref="ApplyAutoGrantsAsync"/> would add, remove and update for this user - computed without writing. The
    /// back-fill preview and the apply share this one calculation.</summary>
    Task<AutoGrantPlan> PlanAutoGrantsAsync(int userId, int roleTemplateId, GrantScope roleScope);

    /// <summary>Writes a plan from <see cref="PlanAutoGrantsAsync"/> (additions, stale-row removals, flag updates) in one save.</summary>
    Task ApplyPlanAsync(int userId, AutoGrantPlan plan);
    Task RemoveAutoGrantsAsync(int userId, int roleTemplateId);

    // Role template grant assignment for onboarding
    Task<int> AssignRoleTemplateGrantsAsync(int userId, string roleTemplateKey, GrantScope scope, int? grantedByUserId = null);
    /// <summary>Builds the GrantScope for a role template key against a target company's hierarchy.</summary>
    Task<GrantScope> BuildRoleTemplateScopeAsync(string roleTemplateKey, int companyId, int? jobTypeId);
    Task<GrantVerificationResult> VerifyUserGrantsAsync(int userId);
    Task<List<GrantVerificationResult>> VerifyAllUserGrantsAsync();
    Task<int> RepairUserGrantsAsync(int userId, int? repairedByUserId = null);
    Task<int> RepairAllUserGrantsAsync(int? repairedByUserId = null);
}

/// <summary>
/// Result of grant verification for a user.
/// </summary>
public class GrantVerificationResult
{
    public int UserId { get; set; }
    public string UserDisplayName { get; set; } = string.Empty;
    public string UserEmail { get; set; } = string.Empty;
    public string UserRole { get; set; } = string.Empty;
    public List<string> ExpectedGrants { get; set; } = new();
    public List<string> ActualGrants { get; set; } = new();
    public List<string> MissingGrants { get; set; } = new();
    public List<string> ExtraGrants { get; set; } = new();
    public bool IsCompliant => MissingGrants.Count == 0;
}

/// <summary>
/// Scope for a grant - defines at what level the grant applies.
/// </summary>
/// <summary>One grant a role template expects a user to hold, already resolved to a concrete scope.</summary>
public sealed record ExpectedAutoGrant(int GrantTypeId, GrantScope EffectiveScope, bool CanOwn, bool CanGive);

/// <summary>A grant row the apply would insert.</summary>
public sealed record PlannedGrantAdd(int GrantTypeId, GrantScope Scope, bool CanOwn, bool CanGive, string TemplateKey);

/// <summary>A stale grant row of the template the apply would delete.</summary>
public sealed record PlannedGrantRemoval(int GrantId, int GrantTypeId, GrantScope Scope);

/// <summary>A row the template still expects whose CanOwn/CanGive the apply would bring in line.</summary>
public sealed record PlannedGrantFlagChange(int GrantId, int GrantTypeId, bool CanOwn, bool CanGive);

/// <summary>The exact effect of applying a role template to one user.</summary>
public sealed record AutoGrantPlan(
    IReadOnlyList<PlannedGrantAdd> ToAdd,
    IReadOnlyList<PlannedGrantRemoval> ToRemove,
    IReadOnlyList<PlannedGrantFlagChange> ToUpdate)
{
    public static readonly AutoGrantPlan Empty = new(Array.Empty<PlannedGrantAdd>(), Array.Empty<PlannedGrantRemoval>(), Array.Empty<PlannedGrantFlagChange>());
    public bool IsEmpty => ToAdd.Count == 0 && ToRemove.Count == 0 && ToUpdate.Count == 0;
}

public record GrantScope(
    int? ProjectId = null,
    int? AreaId = null,
    int? MoleculeId = null,
    int? DepartmentId = null,
    int? CompanyId = null,
    int? JobTypeId = null
)
{
    public static GrantScope Self() => new();
    public static GrantScope Company(int companyId) => new(CompanyId: companyId);
    public static GrantScope Department(int departmentId) => new(DepartmentId: departmentId);
    public static GrantScope Molecule(int moleculeId) => new(MoleculeId: moleculeId);
    public static GrantScope Area(int areaId) => new(AreaId: areaId);
    public static GrantScope Project(int projectId) => new(ProjectId: projectId);
    public static GrantScope JobType(int jobTypeId, int? companyId = null) => new(JobTypeId: jobTypeId, CompanyId: companyId);
}
