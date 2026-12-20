using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Pages.Admin;

// One rule for "may I hand this role template to someone?" on every path of /Admin/Users that creates a user or gives a
// membership role: the role-TYPE authority (CanAssignRoleAsync on the template's derived role) and the RANK rule
// (RoleRankGuard.CanAssignTemplateAsync: never more senior than yourself). The role-change handler, Edit Profile and Roles/Assign
// already enforce exactly this pair; create, join approval, membership add/update and bulk import did not, so a forged template id
// could mint an Owner. These helpers only close those paths - nothing at the actor's own rank or below is affected.
public partial class UsersModel
{
    /// <summary>The localization key of why <paramref name="actorUserId"/> may not hand out <paramref name="template"/>, or null when they may.</summary>
    private async Task<string?> TemplateRefusalKeyAsync(int actorUserId, RoleTemplate template)
    {
        if (template.DerivedUserRole.HasValue && !await _directorService.CanAssignRoleAsync(template.DerivedUserRole.Value))
            return "Error_NoPermissionAssignRole";

        if (!await RoleRankGuard.CanAssignTemplateAsync(_db, _grantService, actorUserId, template.Id))
            return "Error_CannotAssignSeniorRole";

        return null;
    }

    /// <summary>
    /// Membership add/update: the localization key of why the requested template may not be given, or null. A template id that
    /// matches no template is refused; an UPDATE that leaves the membership's template unchanged is not a new assignment and is
    /// never refused here (so a Lead can still change the shifts flag of a membership that carries a more senior template).
    /// </summary>
    private async Task<string?> MembershipTemplateRefusalKeyAsync(int actorUserId, int? requestedTemplateId, int? currentTemplateId)
    {
        if (requestedTemplateId == currentTemplateId)
            return null;

        // Replacing or clearing a membership role that is more senior than the actor is acting on someone more senior.
        if (currentTemplateId.HasValue
            && !await RoleRankGuard.CanAssignTemplateAsync(_db, _grantService, actorUserId, currentTemplateId.Value))
            return "Error_CannotActOnHigherRankedUser";

        if (!requestedTemplateId.HasValue)
            return null;

        var template = await _roleService.GetRoleTemplateAsync(requestedTemplateId.Value);
        if (template == null)
            return "Error_InvalidRole";

        return await TemplateRefusalKeyAsync(actorUserId, template);
    }

    /// <summary>The active membership with this id, only when it is the one for this user and desk that the request was authorised for.</summary>
    private async Task<CompanyMembership?> MembershipOfAsync(int membershipId, int userId, int companyId)
    {
        // SECURITY-AUDITED: SAFE - loads one membership by explicit id AND requires it to belong to the user and desk that
        // AuthorizeMembershipActionAsync just authorised, so a forged membership id cannot reach another user's membership.
        return await _db.CompanyMemberships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == membershipId && m.UserId == userId && m.CompanyId == companyId && !m.IsDeleted);
    }
}
