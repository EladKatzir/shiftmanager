using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <summary>
/// "Preview as user" of the sidebar rules editor (PT-20): the sidebar a chosen person gets, computed for the Owner who looks.
///
/// <para><b>Why a separate evaluation.</b> <c>GrantAuthorizationHandler</c> authorizes the CURRENT user whatever principal it is
/// handed, so <c>INavigationService.GetVisibleNavAsync(otherPrincipal)</c> would return the Owner's own sidebar. The preview
/// evaluates the target's grants itself through <c>IGrantService.HasGrantAsync(targetUserId, key, scope)</c>, the very call the
/// handler makes, and runs the same single filter step (<see cref="NavTreeFilter"/>). It changes no grant, no rule and no
/// data: it only reads, and it never asks about the caller's own grants. Reach it only from the Owner-only rules page
/// (<c>Grant:AdminAccess</c>): it answers for any person of any desk.</para>
/// </summary>
public interface INavPreviewService
{
    /// <summary>
    /// The sidebar tree <paramref name="targetUserId"/> gets as the signed-in user: every <c>Grant:&lt;key&gt;</c> policy is
    /// answered from the target's grants in the scope the handler builds from their claims (project, area, molecule, home desk,
    /// job type), a null policy means "any signed-in person", feature flags are asked for the target and their home desk, and
    /// the hide rules that apply to the target are applied. An unknown person gives an empty list.
    /// </summary>
    Task<IReadOnlyList<NavNode>> PreviewForUserAsync(int targetUserId);
}
