using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// LEG-03 (D13, D40; AC 20): the read rule of a legacy PERSON note (type B, a <c>CalendarTextEntry</c> of the QuickEntry
/// kind) for the LegacyNote endpoint — whether the calendar level the client names DISPLAYS the note, derived from the ROW
/// (its subject and date), never from what the query claims (the row-id invariant). The subject is the row's user
/// (<see cref="CalendarTextEntry.UserId"/>), the day its date; the note is displayed where the calendar draws that
/// person's day:
/// <list type="bullet">
/// <item><b>Shifts</b> — the By Person roster of the level (the anchor validator's person-day rule: the molecule and job
/// type, the tab's roster and its cross-over rows included), OR a live assignment of the subject on that day on a shift
/// type the level shows (the badge of the By Shift row, which draws the notes of the people in the cell: a person outside
/// the roster, for example another job type's, can be assigned there).</item>
/// <item><b>Chores</b> — the chores roster of the molecule (the validator's person-day rule).</item>
/// <item><b>On-Call</b> — a duty of the day held by the subject, on a desk of the area (the page lists the duty holders of
/// the area's desks and badges their notes).</item>
/// <item><b>Overview</b> — the desk's own people, deactivated ones included (the page lists them under its "inactive"
/// filter); a person of another desk is not on it.</item>
/// </list>
/// A note of the OverviewNote kind is type C (LEG-02), never B.
///
/// <para>Everything but the On-Call rule reuses <see cref="ICalendarAnchorValidator"/>, the one definition of "this
/// person / shift slot is on this calendar level", so the grid and the endpoint cannot drift apart. Its documented limits
/// carry over: a day outside 2000-01-01 … today + 2 years is "not displayed" (a 404). A deactivated tab of the Shifts
/// calendar is judged by the calendar level it belongs to: its notes stay readable, like the legacy day notes. Not covered, by
/// design: the duty-holder staged only in someone's private Draft, and On-Call with no area (the "all areas" view names no
/// calendar scope).</para>
/// </summary>
public static class LegacyTextEntryScope
{
    /// <summary>Whether <paramref name="calendar"/> displays <paramref name="note"/> (false for any note that is not a
    /// QuickEntry one, and for a calendar kind that has no person notes).</summary>
    public static async Task<bool> IsDisplayedInAsync(AppDbContext db, ICalendarAnchorValidator validator, CalendarTextEntry note,
        CalendarRef calendar)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(calendar);

        if (note.EntryType != CalendarTextEntryType.QuickEntry)
            return false;

        return await IsSubjectDisplayedInAsync(db, validator, note, calendar);
    }

    /// <summary>
    /// LEG-02: whether <paramref name="calendar"/> draws the day of the note's SUBJECT (the row's user, on the row's date), the rule
    /// above WITHOUT the kind gate: a legacy overview note (type C) is shown where the same calendars show that person's day (its
    /// By Person row, the By Shift / On-Call badge of the people in a cell, the Overview row). It says nothing about whose DESK the
    /// note belongs to: the caller of this method decides that from the row.
    /// </summary>
    public static async Task<bool> IsSubjectDisplayedInAsync(AppDbContext db, ICalendarAnchorValidator validator, CalendarTextEntry note,
        CalendarRef calendar)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(calendar);

        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
                return await IsOnShiftsLevelAsync(db, validator, note, calendar);

            case AnnotationCalendarKind.Chores:
            case AnnotationCalendarKind.Overview:
                return await IsOnPersonRowAsync(validator, note, calendar);

            case AnnotationCalendarKind.OnDuty:
                return await HoldsDutyInAreaAsync(db, note, calendar);

            default:
                return false;
        }
    }

    /// <summary>
    /// The Shifts rule: the person's row, or a shift the level shows. A DEACTIVATED tab is "readable, never written" (the
    /// resolver says so, and the legacy day notes of type A stay readable on one), so a person note is judged there by the
    /// tab's calendar level (the molecule and job type without the tab) when the validator refuses the tab as inactive: what
    /// the calendar shows of the person is what its deactivated tab shows. Only an inactive tab falls back: an active one is
    /// judged by its own roster, and a tab that does not exist or belongs to another calendar stays unreadable. (The page never
    /// draws the badge of a deactivated tab; this is for a client that still holds one.)
    /// </summary>
    private static async Task<bool> IsOnShiftsLevelAsync(AppDbContext db, ICalendarAnchorValidator validator, CalendarTextEntry note,
        CalendarRef calendar)
    {
        var onRow = await validator.ValidateAsync(new CellAnchor(calendar, AnnotationAnchorKind.PersonDay, note.Date, note.UserId));
        if (onRow.Ok)
            return true;

        if (calendar.TabId.HasValue && onRow.Reason == AnchorRejection.TabInactive)
        {
            var level = calendar.CalendarLevel;
            return await IsOnPersonRowAsync(validator, note, level) || await IsOnShownShiftAsync(db, validator, note, level);
        }

        return await IsOnShownShiftAsync(db, validator, note, calendar);
    }

    private static async Task<bool> IsOnPersonRowAsync(ICalendarAnchorValidator validator, CalendarTextEntry note,
        CalendarRef calendar) =>
        (await validator.ValidateAsync(new CellAnchor(calendar, AnnotationAnchorKind.PersonDay, note.Date, note.UserId))).Ok;

    private static async Task<bool> IsOnShownShiftAsync(AppDbContext db, ICalendarAnchorValidator validator, CalendarTextEntry note,
        CalendarRef calendar)
    {
        // SECURITY-AUDITED: SAFE — reads the shift types of the NAMED person's live assignments of the note's day, re-scoped
        // to the calendar's own assignments (molecule + job type). The calendar spans every desk of the molecule, so the
        // request desk's tenant filter must not hide an assignment of another desk's person. Nothing but shift type ids is
        // read, and each one must pass the validator's shift-slot rule for the (tab-aware) level before it counts.
        var shiftTypeIds = await ShiftCalendarQueries
            .AssignmentsForCalendar(db.ShiftAssignments.IgnoreQueryFilters(), calendar.MoleculeId!.Value, calendar.JobTypeId)
            .Where(sa => sa.UserId == note.UserId && sa.ShiftInstance.WorkDate == note.Date)
            .Select(sa => sa.ShiftInstance.ShiftTypeId)
            .Distinct()
            .ToListAsync();

        foreach (var shiftTypeId in shiftTypeIds)
        {
            if ((await validator.ValidateAsync(new CellAnchor(calendar, AnnotationAnchorKind.ShiftSlot, note.Date, shiftTypeId))).Ok)
                return true;
        }
        return false;
    }

    private static async Task<bool> HoldsDutyInAreaAsync(AppDbContext db, CalendarTextEntry note, CalendarRef calendar)
    {
        var areaId = calendar.AreaId!.Value;

        // OnDuty is a global table (no desk column); the holder's own desk decides the area.
        var holdsDuty = await db.OnDuties.AnyAsync(o => o.UserId == note.UserId && o.Date == note.Date && o.CanceledAt == null);
        if (!holdsDuty)
            return false;

        // SECURITY-AUDITED: SAFE — reads the home desk id of the one person the note is about, to place them in an area (the
        // holder may be of a desk other than the request's: the On-Call calendar spans the area's desks).
        var deskId = await db.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == note.UserId)
            .Select(u => (int?)u.CompanyId)
            .FirstOrDefaultAsync();
        if (deskId is null)
            return false;

        return await db.Companies.AnyAsync(c => c.Id == deskId.Value && c.Molecule != null && c.Molecule.AreaId == areaId);
    }
}
