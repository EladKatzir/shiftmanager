using ShiftManager.Services.Annotations;

namespace ShiftManager.ViewComponents;

/// <summary>How <c>_CellAnnotation</c> renders one anchor (UI-02): <see cref="Cell"/> — preview under a two-line clamp
/// plus controls; <see cref="Compact"/> — month view (60 px columns): glyph and count only, the preview lives in the
/// popover; <see cref="Header"/> — a date header: real buttons, the one-line preview <c>aria-hidden</c>.</summary>
public enum CellAnnotationVariant
{
    Cell = 0,
    Compact = 1,
    Header = 2
}

/// <summary>The other level of a cell, read-only: "calendar" (All, seen from a tab) or "tab" (seen from All).
/// <paramref name="Name"/> is the tab's name in the request culture (null for the calendar level, which the partial
/// names "All"); <paramref name="TabColor"/> is the tab's stored colour, which the partial sanitises through
/// <c>ColorUtilities.SanitizeHexColor</c> before it reaches a style attribute.</summary>
public sealed record InheritedAnnotationView(
    string Level,
    int? TabId,
    string? Name,
    bool Removed,
    string? Preview,
    bool HasMore,
    int NoteCount,
    string? TabColor = null)
{
    /// <summary>The calendar level (what All shows, seen from a tab).</summary>
    public bool IsCalendarLevel => string.Equals(Level, "calendar", StringComparison.Ordinal);
}

/// <summary>A Free Text value the viewer's own active draft stages for the cell (UI-06 supplies it): rendered with a
/// "draft" marker. An empty <paramref name="Text"/> is a staged clear. <paramref name="LiveChanged"/> (UI-06): the live
/// Free Text is no longer the version the value was staged on — someone changed it live meanwhile. The staged value stays
/// on display (it is never overwritten by the live one) and the marker says "changed live"; the commit asks which to keep.</summary>
public sealed record StagedFreeTextView(string Text, int ChangeId = 0, bool LiveChanged = false);

/// <summary>
/// What one anchor shows (05 §9, UI-02): the viewed level's Free Text preview (server-built, FND-03) and live note
/// count, the other level(s) read-only, what the caller may do, and a staged draft value when there is one. Pure data:
/// every rule behind <see cref="CanWrite"/> / <see cref="CanAddNote"/> is the authorizer's (never inferred from CSS
/// state), and every string is HTML-encoded by the partial that renders it.
/// </summary>
public sealed class CellAnnotationView
{
    /// <summary>The viewed level's Free Text preview (at most 200 characters), null/empty when there is none.</summary>
    public string? Preview { get; init; }

    /// <summary>The text has more than the preview shows (cut, or more than two lines): the expand control renders.</summary>
    public bool HasMore { get; init; }

    /// <summary>The viewed level's stored Free Text version (0 = it never had one) — also while the text is cleared (the row
    /// and its version are kept), so a live clear reads as newer than the text it cleared (<c>data-annot-v</c>, the
    /// patcher's drop rule). An editor takes its base version from <c>GET Cell</c>.</summary>
    public int Version { get; init; }

    /// <summary>Live Cell Notes of the viewed level only (inherited notes never count here; deleted ones never count — R106).</summary>
    public int NoteCount { get; init; }

    /// <summary>The caller may write this cell's Free Text (the authorizer's pure rule).</summary>
    public bool CanWrite { get; init; }

    /// <summary>The caller may add a Cell Note here (the authorizer's pure rule).</summary>
    public bool CanAddNote { get; init; }

    /// <summary>The other level(s), read-only.</summary>
    public IReadOnlyList<InheritedAnnotationView> Inherited { get; init; } = Array.Empty<InheritedAnnotationView>();

    /// <summary>The viewer's staged draft Free Text, when a draft session supplies one.</summary>
    public StagedFreeTextView? Staged { get; init; }

    /// <summary>UI-06: how many Cell Note changes (adds, edits, deletions) the viewer's own active draft stages on this cell
    /// and level. They are not live notes: <see cref="NoteCount"/> and <see cref="HasOwnContent"/> do not count them; the
    /// cell only carries the "draft" marker, and the notes panel lists them.</summary>
    public int StagedNoteChanges { get; init; }

    /// <summary>The viewer's draft stages something here (a Free Text value or a note change): the "draft" marker renders.</summary>
    public bool HasStaged => Staged is not null || StagedNoteChanges > 0;

    /// <summary>The viewed level has Free Text or at least one live note: the cell is "annotated" (marker, chip indicators).</summary>
    public bool HasOwnContent => !string.IsNullOrEmpty(Preview) || NoteCount > 0;

    /// <summary>Something to draw at all: own content, another level's text or notes, or a staged value.</summary>
    public bool HasAnything => HasOwnContent || HasStaged
        || Inherited.Any(i => !string.IsNullOrEmpty(i.Preview) || i.NoteCount > 0);
}

/// <summary>The model of <c>_CellAnnotation.cshtml</c>: one anchor, how to draw it, what it shows.</summary>
public sealed class CellAnnotationPartialModel
{
    /// <param name="kind">The anchor's kind.</param>
    /// <param name="date">The anchor's date.</param>
    /// <param name="targetId">The anchor's target (0 for a date header).</param>
    /// <param name="variant">How to draw it.</param>
    /// <param name="annotation">What it shows.</param>
    /// <param name="includeAnchor">Render <c>data-anchor-kind</c> / <c>-target</c> / <c>-writable</c> on the container.
    /// A fragment (<c>GET CellFragment</c>) is standalone and always carries them; a full grid render puts them on the
    /// row and the date header instead, so a cell's container only carries its version (the markup budget, 05 §14).</param>
    public CellAnnotationPartialModel(AnnotationAnchorKind kind, DateOnly date, int targetId,
        CellAnnotationVariant variant, CellAnnotationView annotation, bool includeAnchor = true)
    {
        Kind = kind;
        Date = date;
        TargetId = targetId;
        Variant = variant;
        Annotation = annotation ?? throw new ArgumentNullException(nameof(annotation));
        IncludeAnchor = includeAnchor;
    }

    /// <summary>The container carries the anchor's identity itself (see the constructor).</summary>
    public bool IncludeAnchor { get; }

    public AnnotationAnchorKind Kind { get; }
    public DateOnly Date { get; }
    public int TargetId { get; }
    public CellAnnotationVariant Variant { get; }
    public CellAnnotationView Annotation { get; }
}

/// <summary>What a row of the grid is as an annotation anchor: <see cref="Kind"/> / <see cref="TargetId"/> of its cells
/// (a shift row is a ShiftSlot of its shift type, a person row a PersonDay of its user, a duty row a DutySlot of its
/// TypeValue) and whether the caller may write Free Text there (<see cref="Writable"/> — the authorizer's rule).</summary>
public readonly record struct AnnotationRowAnchor(AnnotationAnchorKind Kind, int TargetId, bool Writable);

/// <summary>UI-02 fix round 2 (N3): the dates a writer may write on, inclusive — the anchor validator's window,
/// <see cref="CalendarAnchorValidator.MinDate"/> .. today + <see cref="CalendarAnchorValidator.MaxYearsAhead"/> years (today
/// from the same <see cref="TimeProvider"/> the validator uses). A row's <c>data-anchor-writable</c> is computed once, at
/// today, so it cannot say that a date is outside the window; the grid root carries these two dates instead
/// (<c>data-annotation-write-from</c> / <c>data-annotation-write-to</c>) for the script that shows the shared pencil.</summary>
public readonly record struct AnnotationWriteWindow(DateOnly From, DateOnly To);

/// <summary>
/// UI-02 / 05 §9: the annotations of one grid render — loaded once per render (two annotation queries, whatever the
/// size of the grid), keyed by anchor. Cells without anything to draw have no entry; <see cref="Rows"/> says which
/// rows are anchors and whether the caller may write them (rendered on the row, so an empty cell costs no markup).
/// </summary>
public sealed class CalendarAnnotationGrid
{
    public static readonly CalendarAnnotationGrid Empty = new(
        new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>(),
        new Dictionary<string, AnnotationRowAnchor>(),
        headerWritable: false);

    private readonly IReadOnlyDictionary<(AnnotationAnchorKind Kind, DateOnly Date, int TargetId), CellAnnotationView> _cells;
    private readonly IReadOnlyDictionary<string, AnnotationRowAnchor> _rows;
    private readonly IReadOnlySet<(AnnotationAnchorKind Kind, DateOnly Date, int TargetId)> _linkedAnnotated;
    private readonly IReadOnlyDictionary<DateOnly, int> _headerClearedVersions;

    /// <param name="cells">Every displayed anchor that has something to draw.</param>
    /// <param name="rows">Row id → the anchor its cells are.</param>
    /// <param name="headerWritable">The caller may write a date header's Free Text.</param>
    /// <param name="linkedAnnotated">UI-02 fix round 1 (I-1): the anchors a chip LINKS to that have Free Text or a live note on
    /// the viewed level and that the caller may read — a person's day (from a By Shift chip) or a shift slot (from a By
    /// Person chip). They are NOT the grid's own cells (a Shifts page draws shift rows or person rows, never both), so
    /// they have no layer to draw; they only light the chips' contextual indicators. Null = none.</param>
    /// <param name="headerClearedVersions">UI-02 fix round 2 (N1): date → the stored version of the VIEWED level's CLEARED date-header
    /// Free Text, for a header that has no cell (nothing to show, so it is not in <paramref name="cells"/>). A writer's header
    /// is drawn anyway and must carry it, as <c>GET Cell</c> and <c>GET CellFragment</c> answer it. Null = none.</param>
    /// <param name="writeWindow">UI-02 fix round 2 (N3): the dates a writer may write on (see <see cref="AnnotationWriteWindow"/>).
    /// Null = unknown (a grid not built by <see cref="ICalendarAnnotationGridBuilder"/>).</param>
    public CalendarAnnotationGrid(
        IReadOnlyDictionary<(AnnotationAnchorKind Kind, DateOnly Date, int TargetId), CellAnnotationView> cells,
        IReadOnlyDictionary<string, AnnotationRowAnchor> rows,
        bool headerWritable,
        IReadOnlySet<(AnnotationAnchorKind Kind, DateOnly Date, int TargetId)>? linkedAnnotated = null,
        IReadOnlyDictionary<DateOnly, int>? headerClearedVersions = null,
        AnnotationWriteWindow? writeWindow = null)
    {
        _cells = cells ?? throw new ArgumentNullException(nameof(cells));
        _rows = rows ?? throw new ArgumentNullException(nameof(rows));
        _linkedAnnotated = linkedAnnotated ?? new HashSet<(AnnotationAnchorKind Kind, DateOnly Date, int TargetId)>();
        _headerClearedVersions = headerClearedVersions ?? new Dictionary<DateOnly, int>();
        WriteWindow = writeWindow;
        HeaderWritable = headerWritable;
        HasWritableRow = _rows.Values.Any(r => r.Writable);
    }

    /// <summary>The caller may write a date header's Free Text (header cells render their controls for writers even when empty).</summary>
    public bool HeaderWritable { get; }

    /// <summary>At least one row of the grid is a writable anchor (the authorizer's verdict): the grid renders its ONE shared,
    /// hidden pencil (<c>button.cal-annot__edit--floating</c>) only then — an empty writable cell has no pencil markup of its own.</summary>
    public bool HasWritableRow { get; }

    /// <summary>The dates a writer may write on (the validator's window); the grid root renders it next to the shared pencil.
    /// Null when the grid was not built by the grid builder.</summary>
    public AnnotationWriteWindow? WriteWindow { get; }

    /// <summary>The stored version of the viewed level's cleared Free Text of the date header of <paramref name="day"/>, for a
    /// header that has no cell; 0 when it never had one.</summary>
    public int HeaderClearedVersion(DateOnly day) => _headerClearedVersions.TryGetValue(day, out var version) ? version : 0;

    /// <summary>Every anchor that has something to draw.</summary>
    public IReadOnlyDictionary<(AnnotationAnchorKind Kind, DateOnly Date, int TargetId), CellAnnotationView> Cells => _cells;

    /// <summary>Row id (<c>shift-12</c>, <c>user-5</c>, <c>dutytype-0</c>) → the anchor its cells are.</summary>
    public IReadOnlyDictionary<string, AnnotationRowAnchor> Rows => _rows;

    public CellAnnotationView? Cell(AnnotationAnchorKind kind, DateOnly date, int targetId) =>
        _cells.TryGetValue((kind, date, targetId), out var view) ? view : null;

    public AnnotationRowAnchor? Row(string rowId) =>
        rowId is not null && _rows.TryGetValue(rowId, out var row) ? row : null;

    /// <summary>The anchor has Free Text or a live note on the viewed level — what a linked chip's indicator shows. True for
    /// a displayed anchor (<see cref="Cells"/>) and for a linked anchor the grid does not display (a person's day on a By
    /// Shift grid, a shift slot on a By Person grid).</summary>
    public bool HasAnnotations(AnnotationAnchorKind kind, DateOnly date, int targetId) =>
        Cell(kind, date, targetId)?.HasOwnContent == true || _linkedAnnotated.Contains((kind, date, targetId));
}
