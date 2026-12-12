using ShiftManager.Models;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// LEG-01 (owner decision C6): which Shifts calendar level DISPLAYS a legacy day note ("A") — the one place that says it
/// for the <c>LegacyNote</c> endpoint, in the terms <see cref="ICalendarDayNoteService.GetDayNotesForCalendarAsync"/>
/// uses to draw the notes of a calendar:
/// <list type="bullet">
/// <item>Day notes are MOLECULE-scoped: the note's molecule must be the calendar's molecule — there is no desk-level
/// filter, the viewer's desk plays no part.</item>
/// <item>The job type must match, and <b>NULL is a value, not "unkeyed"</b>: a note without a job type is the Tech
/// calendar's note (a Tech molecule names none). A job-typed calendar never shows it and the Tech calendar never shows a
/// note of a job type.</item>
/// <item>The "All" level (no tab) shows the notes of every tab and the notes written on All itself; a real tab shows only
/// its own — a note written on All does not appear on a real tab.</item>
/// <item>A note without a molecule (a legacy row the molecule backfill could not key) belongs to no calendar: it is
/// displayed nowhere, so no id of it can be asked for through any scope.</item>
/// <item>Only Shifts calendars draw day notes; Chores, On-Call and Overview do not.</item>
/// </list>
/// Pure and side-effect free; the endpoint still asks the service (the single source of what a calendar shows) and
/// fails closed if the two ever disagree.
/// </summary>
public static class LegacyDayNoteScope
{
    /// <summary>True when the calendar level <paramref name="given"/> displays <paramref name="note"/>.</summary>
    public static bool IsDisplayedIn(CalendarDayNote? note, CalendarRef given)
    {
        ArgumentNullException.ThrowIfNull(given);

        if (note is null || given.Kind != AnnotationCalendarKind.Shifts)
            return false;
        if (note.MoleculeId is not int moleculeId || given.MoleculeId != moleculeId)
            return false;
        if (note.JobTypeId != given.JobTypeId)
            return false;
        return given.TabId is null || given.TabId == note.TabId;
    }

    /// <summary>The (molecule, job type, tab) <see cref="ICalendarDayNoteService"/> is asked with for the Shifts level
    /// <paramref name="given"/> — the identity <c>Pages/Calendar/Shifts.cshtml.cs</c> resolves for each request; a null
    /// tab is the "All" level.</summary>
    /// <exception cref="ArgumentException">The level is not a Shifts calendar: only Shifts levels have day notes.</exception>
    public static CalendarScope ServiceScope(CalendarRef given)
    {
        ArgumentNullException.ThrowIfNull(given);
        if (given.Kind != AnnotationCalendarKind.Shifts || given.MoleculeId is not int moleculeId)
            throw new ArgumentException("Only a Shifts calendar level has day notes.", nameof(given));
        return new CalendarScope(moleculeId, given.JobTypeId, given.TabId);
    }
}
