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

    public static Loaded Collect(
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>> entries,
        int viewerCompanyId)
    {
        var texts = new Dictionary<(int UserId, DateOnly Date), string>();
        var ids = new Dictionary<(int UserId, DateOnly Date), int>();
        foreach (var (key, list) in entries)
        {
            // SECURITY: Only the overview notes of the viewer's own desk (notes are desk-scoped); the first one on a duplicate.
            foreach (var entry in list)
            {
                if (entry.EntryType != CalendarTextEntryType.OverviewNote || entry.CompanyId != viewerCompanyId) continue;
                // (a null text was dropped by the loaders' own Where(value != null): same here, and it does not look further)
                if (entry.Text is not null)
                {
                    texts[key] = entry.Text;
                    ids[key] = entry.Id;
                }
                break;
            }
        }
        return new Loaded(texts, ids);
    }
}
