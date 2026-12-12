using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

// LEG-01 RED scaffold: compiles, answers nothing. The behaviour is added in the GREEN commit.
[Authorize]
[IgnoreAntiforgeryToken]
public class LegacyNoteModel : AnnotationEndpointModel
{
    public LegacyNoteModel(AnnotationEndpointServices services, ICalendarDayNoteService dayNotes, IGrantService grants)
        : base(services)
    {
    }

    public Task<IActionResult> OnGetAsync() => Task.FromResult<IActionResult>(NotFound());
}
