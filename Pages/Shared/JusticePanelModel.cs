namespace ShiftManager.Pages.Shared;

/// <summary>
/// Model for the <c>_JusticePanel.cshtml</c> partial. Used by every calendar page that wants
/// the in-context Justice drawer (Calendar/Shifts, Calendar/Chores, Calendar/OnCall).
///
/// The host page constructs this once and passes it as the model. Most fields are pre-localized
/// strings so the partial doesn't need its own <see cref="IStringLocalizer"/> injection.
/// </summary>
public sealed class JusticePanelModel
{
    /// <summary>
    /// Discriminator used by the JS to know which calendar surfaced the drawer.
    /// One of: "shifts", "chores", "onduty". Drives which quick-add helper "Make it real" calls.
    /// </summary>
    public required string CalendarKind { get; init; }

    /// <summary>
    /// Address of the Analytics page's <c>Fragment</c> handler for this calendar (built with
    /// <c>Url.Page("/Admin/Analytics", "Fragment", ...)</c>): the drawer fetches it as <c>text/html</c> and shows
    /// the server-rendered tabs. It carries the host, the tab, the calendar's own days and the molecule hint.
    /// </summary>
    public required string FragmentUrl { get; init; }

    /// <summary>
    /// Address of the host calendar page itself (no handler): the drawer appends <c>handler=JusticeEligibility</c> /
    /// <c>handler=JusticePreview</c> and the period to it to rank candidates for a hole.
    /// </summary>
    public required string HelperUrl { get; init; }

    /// <summary>
    /// Title shown on the toolbar button's <c>title</c> attribute (already localized).
    /// </summary>
    public string? ButtonTitle { get; init; }

    /// <summary>
    /// Localized close-button aria-label.
    /// </summary>
    public string? CloseLabel { get; init; }
}

/// <summary>
/// Maps a calendar's <c>ViewMode</c> onto the period token of the Justice fragment (plan 4.5, "Calendar view -> drawer period").
/// The three hosts send it together with their own first day, so the drawer shows the days the calendar shows.
/// </summary>
public static class JusticePanelPeriod
{
    /// <summary>
    /// <c>week</c> / <c>2weeks</c> / <c>month</c> pass through; the calendar's rolling "next 7 days" view is shown as a week
    /// from its start date; anything else is a week.
    /// </summary>
    public static string Token(string? viewMode) => viewMode switch
    {
        "2weeks" => "2weeks",
        "month" => "month",
        "week" => "week",
        "next7" => "week",
        _ => "week",
    };
}
