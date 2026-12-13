using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// LEG-02: the legacy overview notes ("C") a calendar page draws next to its person rows — the ONE copy of the rule every
/// By Person / By Shift / On-Call loader used to repeat inline: of the entries of a (person, day), the OverviewNote kind stamped
/// with the VIEWER's desk (a note is desk-scoped), the first one when a duplicate exists. Next to the text it names the id of
/// THAT SAME entry, so a chip or badge can open the note's details (the row partial writes the id only with the annotation
/// switch on).
/// </summary>
public static class LegacyOverviewNotes
{
    public sealed record Loaded(
        Dictionary<(int UserId, DateOnly Date), string> Texts,
        Dictionary<(int UserId, DateOnly Date), int> Ids);

    /// <summary>RED stub: behaviour comes with the GREEN commit.</summary>
    public static Loaded Collect(
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>> entries,
        int viewerCompanyId) =>
        new(new Dictionary<(int UserId, DateOnly Date), string>(), new Dictionary<(int UserId, DateOnly Date), int>());
}
