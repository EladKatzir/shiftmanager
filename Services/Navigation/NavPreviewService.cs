using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <inheritdoc />
public sealed class NavPreviewService : INavPreviewService
{
    private const string GrantPrefix = "Grant:";

    private readonly IGrantService _grants;
    private readonly IFeatureFlagService _flags;
    private readonly ISidebarRuleService _rules;
    private readonly IHierarchyService _hierarchy;
    private readonly AppDbContext _db;

    public NavPreviewService(
        IGrantService grants,
        IFeatureFlagService flags,
        ISidebarRuleService rules,
        IHierarchyService hierarchy,
        AppDbContext db)
    {
        _grants = grants;
        _flags = flags;
        _rules = rules;
        _hierarchy = hierarchy;
        _db = db;
    }

    public async Task<IReadOnlyList<NavNode>> PreviewForUserAsync(int targetUserId)
    {
        // SECURITY-AUDITED: IgnoreQueryFilters on AppUser is SAFE here. The tenant filter shows only the VIEWED desk and the
        // person to preview may live on any desk; the query is bounded to the ONE id the Owner picked and reads a single
        // column (the home desk), which never leaves this method. The only caller is the rules page (Grant:AdminAccess).
        var homeDesk = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == targetUserId)
            .Select(u => (int?)u.CompanyId)
            .FirstOrDefaultAsync();
        if (homeDesk is null) return Array.Empty<NavNode>();

        // The scope GrantAuthorizationHandler builds from the signed-in user's claims, for the target: login derives the
        // claims from this same hierarchy context (project/area/molecule/job type) and from the home desk.
        var context = await _hierarchy.GetUserHierarchyContextAsync(targetUserId);
        var scope = context is null
            ? new GrantScope(CompanyId: homeDesk.Value)
            : new GrantScope(
                ProjectId: context.Path.Project.Id,
                AreaId: context.Path.Area.Id,
                MoleculeId: context.Path.Molecule.Id,
                CompanyId: homeDesk.Value,
                JobTypeId: context.JobType?.Id);

        var hiddenKeys = await _rules.GetHiddenKeysForUserAsync(targetUserId);

        // One answer per grant key (the registry names a few keys on many nodes).
        var answers = new Dictionary<string, bool>(StringComparer.Ordinal);
        async Task<bool> AuthorizedAsync(NavNode node)
        {
            // Null policy = any signed-in person (the AuthorizeFolder("/") default); the target is a person of the system.
            if (node.Policy is null) return true;

            // Only Grant:<key> policies can be answered for another person. Anything else is refused: a preview must never
            // show more than the person really gets (NavPreviewServiceTests pins that the registry holds no other kind).
            if (!node.Policy.StartsWith(GrantPrefix, StringComparison.OrdinalIgnoreCase)) return false;

            var key = node.Policy[GrantPrefix.Length..];
            if (!answers.TryGetValue(key, out var allowed))
            {
                allowed = await _grants.HasGrantAsync(targetUserId, key, scope);
                answers[key] = allowed;
            }
            return allowed;
        }

        return await NavTreeFilter.FilterAsync(
            NavRegistry.Root,
            AuthorizedAsync,
            flag => _flags.IsEnabled(flag, targetUserId, homeDesk.Value),
            hiddenKeys);
    }
}
