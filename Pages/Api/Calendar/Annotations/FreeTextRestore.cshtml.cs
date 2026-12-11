using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

[Authorize]
[IgnoreAntiforgeryToken]
public class FreeTextRestoreModel : AnnotationEndpointModel
{
    public FreeTextRestoreModel(AnnotationEndpointServices services) : base(services) { }

    public IActionResult OnGet() => NotFound();

    public Task<IActionResult> OnPostAsync() => Task.FromResult<IActionResult>(NotFound()); // RED stub
}
