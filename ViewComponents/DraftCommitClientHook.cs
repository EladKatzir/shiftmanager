using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Html;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Services.Annotations;

namespace ShiftManager.ViewComponents;

/// <summary>
/// UI-06: what the inline Draft-commit handler of a calendar page (Shifts, Chores, On-Call) gains for annotations. Each
/// member is JavaScript written INTO that handler, or null — and a null writes nothing, so a page whose members are all
/// null renders the bytes it rendered before (the switch-off pins).
/// <list type="bullet">
/// <item><b>Switch on</b> (<paramref name="Commit"/>): the handler hands the commit to
/// <c>window.CalendarDraftCommit.commit</c> (flush → preview → clash dialog → commit → 409 asks again → summary). If that
/// script is not on the page the handler's own flow runs, and the server still refuses a commit with an unanswered
/// clash.</item>
/// <item><b>Switch off</b>, and the caller's active draft still holds staged annotations (staged while the switch was
/// on): the commit drops them and reports the count; the two <c>NotPublished*</c> members add that one line to the
/// handler's own report (NT-56). Without staged rows — every draft of an installation that never had the switch on —
/// nothing is written.</item>
/// </list>
/// </summary>
public sealed record DraftCommitClientHook(IHtmlContent? Commit, IHtmlContent? NotPublishedCheck, IHtmlContent? NotPublishedLine)
{
    /// <summary>Nothing is written into the handler.</summary>
    public static DraftCommitClientHook None { get; } = new(null, null, null);

    /// <param name="http">The request (the caller and the request's services).</param>
    /// <param name="config">The page's annotation configuration; null while the switch is off.</param>
    /// <param name="activeDraftId">The draft the page shows, when it is in one.</param>
    /// <param name="commitUrl">The page's own commit handler.</param>
    /// <param name="notPublishedMessage">Localized, with <c>{0}</c> for the count.</param>
    /// <param name="returnToLiveLabel">Localized label of the report's "return" action.</param>
    public static async Task<DraftCommitClientHook> BuildAsync(HttpContext http, AnnotationConfig? config, int? activeDraftId,
        string commitUrl, string notPublishedMessage, string returnToLiveLabel)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (activeDraftId is not > 0)
            return None;

        if (config is not null)
        {
            return new DraftCommitClientHook(
                new HtmlString("if (window.CalendarDraftCommit) { await window.CalendarDraftCommit.commit({ commitUrl: "
                    + Js(commitUrl)
                    + ", payload: { draftSessionId: parseInt(commitBtn.dataset.draftId) }, exitUrl: exitDraftUrl(), button: commitBtn }); return; } "),
                null, null);
        }

        // Switch off. Only the caller's own active session is looked at (the staging gate), and only for a count.
        var staging = http.RequestServices.GetService<IDraftAnnotationStaging>();
        if (staging is null
            || !int.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId)
            || await staging.CheckSessionAsync(activeDraftId.Value, userId) != DraftSessionAccess.Active
            || (await staging.GetStagedAsync(activeDraftId.Value)).Count == 0)
            return None;

        return new DraftCommitClientHook(
            null,
            new HtmlString(" var annotationsNotPublishedLine = data.annotationsNotPublished > 0 ? " + Js(notPublishedMessage)
                + ".replace('{0}', data.annotationsNotPublished) : null;"
                + " if (annotationsNotPublishedLine && skipped.length === 0 && unauthorized.length === 0 && issues.length === 0) {"
                + " window.FeedbackModal.show('warning', annotationsNotPublishedLine, { action: { label: " + Js(returnToLiveLabel)
                + ", url: exitDraftUrl() } }); return; }"),
            new HtmlString(" if (annotationsNotPublishedLine) lines.push(annotationsNotPublishedLine);"));
    }

    /// <summary>A JavaScript string literal that is safe inside an inline script (the default encoder escapes the quote
    /// characters, <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c>).</summary>
    private static string Js(string value) => JsonSerializer.Serialize(value ?? string.Empty);
}
