using ShiftManager.Models;

namespace ShiftManager.Services.Annotations;

// LEG-01 RED scaffold: compiles, decides nothing. The rule is added in the GREEN commit.
public static class LegacyDayNoteScope
{
    public static bool IsDisplayedIn(CalendarDayNote? note, CalendarRef scope) => false;

    public static CalendarScope ServiceScope(CalendarRef scope) => throw new NotImplementedException();
}
