namespace ShiftManager.ViewComponents;

public class ExcelCalendarRowViewModel
{
    public ExcelCalendarRow Row { get; set; } = new();
    public List<DateOnly> Days { get; set; } = new();
    public DateOnly Today { get; set; }
    public bool IsReadOnly { get; set; }
    public bool CanEnterTimeOff { get; set; }
    public bool IsCollapsed { get; set; }
    public bool HasWeeklyHours { get; set; }
    public bool HasShiftCount { get; set; }
    public int RowIndex { get; set; } = -1;   // -1 sentinel: forces the partial to omit aria-rowindex if not set by caller

    /// <summary>Active Draft Mode session id (Epic 4); non-null → render shift-chip × as a draft-clear.</summary>
    public int? DraftSessionId { get; set; }

    /// <summary>Passed down from <see cref="ExcelCalendarTableViewModel.RenderNoteAttribute"/>: when true, a cell with
    /// a legacy overview note also renders it as <c>data-legacy-overview-note</c> on its <c>&lt;td&gt;</c>.</summary>
    public bool RenderNoteAttribute { get; set; }

    /// <summary>EVT-04: passed down from <see cref="ExcelCalendarTableViewModel.AnnotationConfig"/> (enabled): only then
    /// does a chip whose builder named its kind (<see cref="ExcelCalendarAssignment.DetailsType"/>) also carry
    /// <c>data-details-type</c> / <c>data-details-id</c>. False renders exactly the markup of before the feature.</summary>
    public bool AnnotationsEnabled { get; set; }

    /// <summary>LEG-03: passed down from <see cref="ExcelCalendarTableViewModel.LegacyNotesEnabled"/>: only then does a
    /// text-entry chip or badge that knows its entry id carry <c>data-legacy-note="B"</c> / <c>data-legacy-id</c>. False
    /// renders exactly the markup of before the feature.</summary>
    public bool LegacyNotesEnabled { get; set; }

    /// <summary>UI-02: the grid's annotations (null = none loaded: no previews, markers or row anchor attributes).</summary>
    public CalendarAnnotationGrid? Annotations { get; set; }

    /// <summary>UI-02: the month view (60 px columns): annotations render in their compact variant.</summary>
    public bool IsCompact { get; set; }

    /// <summary>UI-02: <see cref="ExcelCalendarTableViewModel.CalendarType"/> ("shifts", "chores", "oncall", "overview"):
    /// which chips link to which anchor for the contextual indicators.</summary>
    public string CalendarType { get; set; } = "shifts";
}
