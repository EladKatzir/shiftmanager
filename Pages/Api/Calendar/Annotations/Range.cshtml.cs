using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

[Authorize]
[IgnoreAntiforgeryToken]
public class RangeModel : AnnotationEndpointModel
{
    public RangeModel(AnnotationEndpointServices services) : base(services) { }

    public Task<IActionResult> OnGetAsync() => Task.FromResult<IActionResult>(NotFound()); // RED stub
}
