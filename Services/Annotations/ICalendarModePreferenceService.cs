using ShiftManager.Models.Annotations;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// The interaction mode (Regular / Quick Entry / Free Text) a user last chose, kept per user and per calendar on the
/// server (FND-06, 05 §4–§5, PDR-13, D22, AC 2) so a manager who works on several computers finds the same mode.
/// <para>
/// The key is the calendar's <c>CalendarKey</c> — the scope key without its <c>:tab{id}</c> part, so All, every tab and
/// both Shifts views share one mode — or <c>team:{desk}</c> for the Team page, which keeps only Regular and Quick
/// Entry. Every method takes any scope key and normalizes it (<see cref="CalendarModePreferenceService.NormalizeKey"/>).
/// </para>
/// <para>
/// Viewing is not decided here: the caller (the Mode endpoint) has already checked that the user may view the calendar.
/// </para>
/// </summary>
public interface ICalendarModePreferenceService
{
    /// <summary>The mode <paramref name="userId"/> last stored for the calendar of <paramref name="calendarKey"/>;
    /// <see cref="CalendarInteractionMode.Regular"/> when nothing is stored.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="userId"/> is not positive.</exception>
    /// <exception cref="ArgumentException"><paramref name="calendarKey"/> is not a scope key or a Team key.</exception>
    Task<CalendarInteractionMode> GetAsync(int userId, string calendarKey);

    /// <summary>Stores <paramref name="mode"/> as the mode of the calendar of <paramref name="calendarKey"/>; the last
    /// write wins.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="userId"/> is not positive, or
    /// <paramref name="mode"/> is not a defined mode or not offered by that calendar (Free Text on Team).</exception>
    /// <exception cref="ArgumentException"><paramref name="calendarKey"/> is not a scope key or a Team key.</exception>
    Task SetAsync(int userId, string calendarKey, CalendarInteractionMode mode);
}
