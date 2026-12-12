using ShiftManager.Services;
using ShiftManager.Tests.UnitTests.ViewComponents;
using ShiftManager.ViewComponents;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// LEG-01: the fixed Shifts grid with legacy day notes (A) the render, pin and delete-rule tests share. One model, one
/// place: the pins are captured from exactly these notes, so a change here is a change of the pins.
///
/// <para>Notes on <see cref="Day1"/> (the grid's first day): #101 plain (author <see cref="Me"/>), #102 on tab 3 "Geo"
/// (author <see cref="Someone"/>, tab colour), #103 on the deactivated tab 4 "Old" whose author was deleted (the service
/// returns the resx KEY as the author, no author id). On <see cref="Day2"/>: #104 (author <see cref="Me"/>). Texts
/// carry markup characters on purpose (Razor must encode them).</para>
/// </summary>
internal static class LegacyDayNoteGridKit
{
    public const int Me = 7, Someone = 8;

    public static readonly DateOnly Day1 = new(2099, 1, 3);
    public static readonly DateOnly Day2 = Day1.AddDays(1);

    public const string UnknownAuthorKey = "Calendar_DayNote_UnknownAuthor";

    public static Dictionary<DateOnly, List<DayNoteView>> Notes() => new()
    {
        [Day1] = new List<DayNoteView>
        {
            new(101, "Gate closed <b>x</b> & more", "Alice", Me, null, null, null, true, null),
            new(102, "Bring ID", "Bob", Someone, 3, "Geo", "גאו", true, "#3366CC"),
            new(103, "Orphaned note", UnknownAuthorKey, null, 4, "Old", "ישן", false, null)
        },
        [Day2] = new List<DayNoteView>
        {
            new(104, "Second day", "Alice", Me, null, null, null, true, null)
        }
    };

    /// <summary>The Shifts grid of <see cref="CalendarGridSwitchOffPinTests.Grid"/> with the notes above.
    /// <paramref name="dayWidth"/> is the saved "day" column width: it decides how many chips render inline
    /// (&lt; 90 → 0, &lt; 140 → 1, otherwise 2); null = the week default of 100.</summary>
    public static ExcelCalendarTableViewModel Grid(bool canWriteNote, bool isReadOnly, bool allTab, int? dayWidth = null,
        int currentUserId = Me, AnnotationConfig? annotationConfig = null)
    {
        var model = CalendarGridSwitchOffPinTests.Grid("shifts");
        model.DayNotes = Notes();
        model.DayNotesScopeIsAllTab = allTab;
        model.CanWriteNote = canWriteNote;
        model.IsReadOnly = isReadOnly;
        model.CurrentUserId = currentUserId;
        if (dayWidth is int width)
            model.ColumnWidths = new Dictionary<string, int> { ["day"] = width };
        model.AnnotationConfig = annotationConfig;
        return model;
    }

    /// <summary>The switch ON for this render, as the grid component sets it (a named scope and calendar).</summary>
    public static AnnotationConfig SwitchOn() => new() { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true };
}
