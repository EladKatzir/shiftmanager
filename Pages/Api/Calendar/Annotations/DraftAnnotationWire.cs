using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// FND-07: the wire format of staged annotations (05 §6) shared by the <c>Draft/*</c> endpoints, <c>GET Cell</c>'s
/// overlay and the three existing draft commit handlers (Shifts <c>CommitDraft</c>, Chores <c>CommitChoreDraft</c>,
/// On-Call <c>CommitDraft</c>). Everything here is serialized with <see cref="AnnotationEndpointModel.JsonOptions"/>
/// (camelCase string enums: ops <c>"freeTextSet" | "noteAdd" | "noteEdit" | "noteDelete"</c>, choices
/// <c>"keepLive" | "useDraft"</c>), never with a global converter.
/// </summary>
public static class DraftAnnotationWire
{
    /// <summary>409: a clash without a resolution — nothing applied, the dialog asks again.</summary>
    public const string ClashesError = "ANNOTATION_CLASHES";

    /// <summary>409: the caller's own draft session is no longer active.</summary>
    public const string DraftInactiveError = "DRAFT_INACTIVE";

    /// <summary>400: <c>annotationResolutions</c> is malformed or names a change outside the session.</summary>
    public const string InvalidResolutionsError = "INVALID_ANNOTATION_RESOLUTIONS";

    /// <summary>Reads a commit request's <c>annotationResolutions</c> with the annotation serializer options: absent or
    /// null = none; otherwise an array of <c>{ changeId: int > 0, choice: "keepLive" | "useDraft", liveVersion?: int >= 0 }</c>.
    /// <c>liveVersion</c> (R113, additive) is the live version the drafter chose to override: REQUIRED for
    /// <c>useDraft</c>, ignored for <c>keepLive</c> (see <see cref="AnnotationResolution"/>). False for anything else
    /// (the handler answers 400 <c>INVALID_ANNOTATION_RESOLUTIONS</c>, nothing applied).</summary>
    public static bool TryReadResolutions(JsonElement? raw, out IReadOnlyList<AnnotationResolution> resolutions)
    {
        resolutions = Array.Empty<AnnotationResolution>();
        if (raw is not { } element || element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;
        if (element.ValueKind != JsonValueKind.Array)
            return false;

        List<ResolutionWire?>? items;
        try
        {
            items = element.Deserialize<List<ResolutionWire?>>(AnnotationEndpointModel.JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }
        if (items is null)
            return false;

        var list = new List<AnnotationResolution>(items.Count);
        foreach (var item in items)
        {
            if (item is not { ChangeId: int changeId, Choice: AnnotationResolutionChoice choice }
                || changeId <= 0 || !Enum.IsDefined(choice))
                return false;
            if (choice == AnnotationResolutionChoice.UseDraft)
            {
                if (item.LiveVersion is not int liveVersion || liveVersion < 0)
                    return false;
                list.Add(new AnnotationResolution(changeId, choice, liveVersion));
            }
            else
                list.Add(new AnnotationResolution(changeId, choice));
        }
        resolutions = list;
        return true;
    }

    /// <summary>The commit handlers' step for <c>annotationResolutions</c>: switch off (or no switch service) → ignored
    /// entirely, exactly as before FND-07 (null = none); switch on → read with <see cref="TryReadResolutions"/>, a
    /// malformed list → 400 <c>INVALID_ANNOTATION_RESOLUTIONS</c> before anything is committed.</summary>
    public static async Task<(IActionResult? Error, IReadOnlyList<AnnotationResolution>? Resolutions)>
        ReadCommitResolutionsAsync(IAnnotationFeature? feature, JsonElement? raw)
    {
        if (feature is null || !await feature.IsEnabledAsync())
            return (null, null);
        return TryReadResolutions(raw, out var resolutions)
            ? (null, resolutions)
            : (InvalidResolutionsResult(), null);
    }

    /// <summary>A cell on the wire: <c>{ scope, kind, date, target }</c>.</summary>
    public static object Anchor(CellAnchor a) => new
    {
        scope = a.Calendar.ScopeKey,
        kind = AnnotationWire.AnchorKindName(a.Kind),
        date = a.Date,
        target = a.TargetId
    };

    /// <summary>One clash (05 §6 <c>CommitPreview</c>): <c>live</c> is null for a vanished note; <c>keepLiveOnly</c>
    /// when the draft side cannot be applied.</summary>
    public static object Clash(AnnotationClash c) => new
    {
        changeId = c.ChangeId,
        op = c.Op,
        anchor = Anchor(c.Anchor),
        live = c.Live is null
            ? null
            : new
            {
                text = c.Live.Text,
                version = c.Live.Version,
                updatedByName = c.Live.UpdatedByName,
                updatedAt = c.Live.UpdatedAt,
                deleted = c.Live.Deleted
            },
        draft = new { text = c.DraftText },
        keepLiveOnly = c.KeepLiveOnly
    };

    /// <summary>One staged change (the drafter's overlay).</summary>
    public static object Staged(StagedAnnotationView v) => new
    {
        changeId = v.ChangeId,
        op = v.Op,
        anchor = Anchor(v.Anchor),
        noteId = v.CellNoteId,
        stagedNoteKey = v.StagedNoteKey,
        text = v.Text,
        baseVersion = v.BaseVersion,
        updatedAt = v.UpdatedAt
    };

    /// <summary>409 <c>ANNOTATION_CLASHES</c> with the current clash list — the answer of a commit handler when
    /// <see cref="AnnotationClashException"/> rolled the commit back.</summary>
    public static JsonResult ClashesResult(IReadOnlyList<AnnotationClash> clashes) =>
        new(new { success = false, error = ClashesError, clashes = clashes.Select(Clash) }, AnnotationEndpointModel.JsonOptions)
        {
            StatusCode = StatusCodes.Status409Conflict
        };

    /// <summary>400 <c>INVALID_ANNOTATION_RESOLUTIONS</c> (nothing applied); <paramref name="changeIds"/> = the changes
    /// that are not in the session, empty for a malformed list.</summary>
    public static JsonResult InvalidResolutionsResult(IReadOnlyList<int>? changeIds = null) =>
        new(new { success = false, error = InvalidResolutionsError, changeIds = changeIds ?? Array.Empty<int>() },
            AnnotationEndpointModel.JsonOptions)
        {
            StatusCode = StatusCodes.Status400BadRequest
        };

    /// <summary>A refused change in a commit summary: <c>{ changeId, anchor, reason }</c> (plain strings only, so the
    /// commit handlers' own serializer renders it the same way).</summary>
    public static object Refused(RefusedAnnotation r) => new
    {
        changeId = r.ChangeId,
        anchor = new
        {
            scope = r.Anchor.Calendar.ScopeKey,
            kind = AnnotationWire.AnchorKindName(r.Anchor.Kind),
            date = r.Anchor.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            target = r.Anchor.TargetId
        },
        reason = r.Reason
    };

    private sealed class ResolutionWire
    {
        public int? ChangeId { get; set; }
        public AnnotationResolutionChoice? Choice { get; set; }
        public int? LiveVersion { get; set; }
    }
}
