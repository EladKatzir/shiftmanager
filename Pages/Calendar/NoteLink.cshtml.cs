using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Data;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Calendar;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class NoteLinkModel : PageModel
{
    public NoteLinkModel(IAnnotationFeature feature, ICalendarScopeResolver resolver, ICalendarAnnotationAuthorizer authorizer,
        ITeamProjectionRoster teamRoster, AppDbContext db)
    {
    }

    public Task<IActionResult> OnGetAsync() => Task.FromResult<IActionResult>(NotFound());
}
