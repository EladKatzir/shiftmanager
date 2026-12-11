using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

[Authorize]
[IgnoreAntiforgeryToken]
public class FreeTextHistoryModel : AnnotationEndpointModel
{
    public FreeTextHistoryModel(AnnotationEndpointServices services) : base(services) { }

    public Task<IActionResult> OnGetAsync() => Task.FromResult<IActionResult>(NotFound()); // RED stub
}
