using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ShiftManager.Pages.Owner.Hub;

/// <summary>
/// Sidebar rules (R167, PT-19): the Owner-only page, in the Access hub, where the rules that hide navigation items per role
/// template, job type, molecule and desk are edited. PT-19 ships the page empty (the empty-editor state) so the navigation link
/// resolves (<c>NavRegistryPolicyParityTests</c>); the editor, the "covers N people" header and "preview as user" arrive with PT-20.
/// Same policy as its navigation link and as every Owner page: <c>Grant:AdminAccess</c>, held only by the Owner template.
/// </summary>
[Authorize(Policy = "Grant:AdminAccess")]
public class SidebarRulesModel : PageModel
{
    public void OnGet()
    {
    }
}
