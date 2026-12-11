using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-04 scaffolding for 05 §7's equivalence rule: "the same pure functions produce the view-model flags — one
/// equivalence test per calendar walks every (persona × anchor × action) combination and asserts endpoint and view
/// agree" (precedent: <c>UnitTests/ViewComponents/DayNoteDeleteVisibilityTests.cs</c>).
///
/// <para>Phase 1 has neither endpoints nor view models, so the two sides are the two ways a caller can reach the rule
/// set today: the ENDPOINT side is <see cref="ICalendarAnnotationAuthorizer.AuthorizeWriteAsync"/> (resolver → read-only
/// level → validator) followed by the pure member; the VIEW side is what a page does once per render —
/// <see cref="ICalendarScopeResolver.ResolveAsync"/> → <see cref="ICalendarAnnotationAuthorizer.GetPermissionsAsync"/>
/// → the pure member with the subject facts of the cell it renders. Phase 3 (SH/CH/OD/OV slices) replaces
/// <see cref="Side"/>'s two implementations per calendar with the real endpoint result and the real view-model flag
/// (<c>data-anchor-writable</c>, pencil, Add Note, per-note actions) and adds one <c>[Fact]</c> per calendar that
/// calls <see cref="WalkAsync"/>.</para>
/// </summary>
public sealed class AnnotationPermissionEquivalenceTests : IAsyncLifetime
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public Task InitializeAsync() => _world.SeedPersonasAsync();

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>The actions 05 §7 decides per anchor.</summary>
    public enum AnnotationAction
    {
        Read,
        WriteFreeText,
        CreateNote,
        Notify,
        EditOwnNote,
        DeleteOwnNote,
        DeleteOthersNote,
        RestoreOwnNote,
        /// <summary>R107: undo a moderator's deletion of another person's note (moderators only).</summary>
        RestoreModeratorDeletedNote,
        SeeOthersDeletedNoteText
    }

    /// <summary>One way of answering "may this persona do this action on this anchor?".</summary>
    public delegate Task<bool> Side(CalendarAnnotationWorld world, int persona, CellAnchor anchor, AnnotationAction action);

    /// <summary>
    /// Walks every (persona × anchor × action) and returns the combinations on which <paramref name="endpoint"/> and
    /// <paramref name="view"/> disagree (empty = equivalent).
    /// </summary>
    public static async Task<IReadOnlyList<string>> WalkAsync(CalendarAnnotationWorld world, IEnumerable<int> personas,
        IEnumerable<CellAnchor> anchors, Side endpoint, Side view)
    {
        var anchorList = anchors.ToList();
        var mismatches = new List<string>();
        foreach (var persona in personas)
        foreach (var anchor in anchorList)
        foreach (var action in Enum.GetValues<AnnotationAction>())
        {
            var e = await endpoint(world, persona, anchor, action);
            var v = await view(world, persona, anchor, action);
            if (e != v)
                mismatches.Add($"persona {persona} · {anchor.AnchorKey} · {action}: endpoint {e}, view {v}");
        }
        return mismatches;
    }

    // ---- the Phase 1 sides ---------------------------------------------------------------------------------------

    // A deleted note here was deleted by its author (R107 makes the deletion kind part of the restore rule).
    private static NoteFacts Note(int? author, CellAnchor anchor, bool deleted) =>
        new(1, author, deleted, anchor, deleted ? ShiftManager.Models.Annotations.NoteDeletionKind.Author : null);

    private static bool Decide(CalendarAnnotationPermissions p, CellAnchor anchor, SubjectFacts facts, int persona,
        AnnotationAction action) => action switch
    {
        AnnotationAction.Read => p.CanRead(anchor),
        AnnotationAction.WriteFreeText => p.CanWriteFreeText(anchor, facts),
        AnnotationAction.CreateNote => p.CanCreateNote(anchor),
        AnnotationAction.Notify => p.CanNotify(anchor),
        AnnotationAction.EditOwnNote => p.CanEditNote(Note(persona, anchor, false)),
        AnnotationAction.DeleteOwnNote => p.CanDeleteNote(Note(persona, anchor, false)).Allowed,
        AnnotationAction.DeleteOthersNote => p.CanDeleteNote(Note(W.Alice, anchor, false)).Allowed,
        AnnotationAction.RestoreOwnNote => p.CanRestoreNote(Note(persona, anchor, true)),
        AnnotationAction.RestoreModeratorDeletedNote => p.CanRestoreNote(
            new NoteFacts(1, W.Alice, true, anchor, ShiftManager.Models.Annotations.NoteDeletionKind.Moderator)),
        AnnotationAction.SeeOthersDeletedNoteText => p.CanSeeDeletedNoteText(Note(W.Alice, anchor, true)),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    /// <summary>The endpoint: the gate decides 404 / 403 / 400 first; a read endpoint needs only "not 404".</summary>
    private static async Task<bool> EndpointSide(CalendarAnnotationWorld world, int persona, CellAnchor anchor,
        AnnotationAction action)
    {
        using var caller = world.As(persona);
        var gate = await W.Authorizer(caller).AuthorizeWriteAsync(anchor, persona);
        var isRead = action is AnnotationAction.Read or AnnotationAction.SeeOthersDeletedNoteText;
        if (gate.Status == AnnotationAccessStatus.NotFound)
            return false;
        if (!isRead && gate.Status != AnnotationAccessStatus.Ok)
            return false;
        return Decide(gate.Permissions, anchor, gate.SubjectFacts, persona, action);
    }

    /// <summary>The view: one permissions object per render, the cell's facts from the same validator the grid's
    /// rows come from (a row the grid renders is a row the validator accepts).</summary>
    private static async Task<bool> ViewSide(CalendarAnnotationWorld world, int persona, CellAnchor anchor,
        AnnotationAction action)
    {
        using var caller = world.As(persona);
        var context = await W.Resolver(caller).ResolveAsync(anchor.Calendar.ScopeKey, persona);
        var permissions = await W.Authorizer(caller).GetPermissionsAsync(context, persona);
        var validation = await W.Validator(caller.Db).ValidateAsync(anchor);
        var isRead = action is AnnotationAction.Read or AnnotationAction.SeeOthersDeletedNoteText;
        // A cell the grid does not render has no flags at all.
        if (!isRead && !validation.Ok)
            return false;
        return Decide(permissions, anchor, validation.SubjectFacts, persona, action);
    }

    private static IEnumerable<CellAnchor> AnchorsOf(CalendarRef calendar, params (AnnotationAnchorKind Kind, int Target)[] cells) =>
        cells.Select(c => new CellAnchor(calendar, c.Kind, W.D, c.Target));

    // ---- Phase 1: the two current access paths agree on every calendar ---------------------------------------------

    public static TheoryData<string> Calendars => new() { "shifts", "shifts-tab", "shifts-inactive-tab", "tech", "chores", "onduty", "overview", "overview-team" };

    [Theory]
    [MemberData(nameof(Calendars))]
    public async Task GatePathAndRenderPath_AgreeOnEveryPersonaAnchorAndAction(string calendar)
    {
        var anchors = calendar switch
        {
            "shifts" => AnchorsOf(CalendarRef.Shifts(W.Molecule1, W.Alhut),
                (AnnotationAnchorKind.DateHeader, 0), (AnnotationAnchorKind.ShiftSlot, W.AlhutMorning),
                (AnnotationAnchorKind.ShiftSlot, W.AreaAlhut), (AnnotationAnchorKind.PersonDay, W.Alice),
                (AnnotationAnchorKind.PersonDay, W.PEmployee), (AnnotationAnchorKind.PersonDay, W.PLead)),
            "shifts-tab" => AnchorsOf(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo),
                (AnnotationAnchorKind.DateHeader, 0), (AnnotationAnchorKind.ShiftSlot, W.AlhutMorning),
                (AnnotationAnchorKind.PersonDay, W.Alice)),
            "shifts-inactive-tab" => AnchorsOf(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive),
                (AnnotationAnchorKind.DateHeader, 0)),
            "tech" => AnchorsOf(CalendarRef.Shifts(W.Molecule6Tech, null),
                (AnnotationAnchorKind.DateHeader, 0), (AnnotationAnchorKind.ShiftSlot, W.TechA),
                (AnnotationAnchorKind.PersonDay, W.PTechEmployee)),
            "chores" => AnchorsOf(CalendarRef.Chores(W.Molecule1),
                (AnnotationAnchorKind.DateHeader, 0), (AnnotationAnchorKind.PersonDay, W.Alice),
                (AnnotationAnchorKind.PersonDay, W.PEmployee)),
            "onduty" => AnchorsOf(CalendarRef.OnDuty(W.Area1),
                (AnnotationAnchorKind.DateHeader, 0), (AnnotationAnchorKind.DutySlot, 0), (AnnotationAnchorKind.DutySlot, 5)),
            "overview" => AnchorsOf(CalendarRef.Overview(W.Desk1),
                (AnnotationAnchorKind.DateHeader, 0), (AnnotationAnchorKind.PersonDay, W.Alice),
                (AnnotationAnchorKind.PersonDay, W.PEmployee)),
            "overview-team" => AnchorsOf(CalendarRef.Overview(W.Desk2),
                (AnnotationAnchorKind.DateHeader, 0), (AnnotationAnchorKind.PersonDay, W.Bob)),
            _ => throw new ArgumentOutOfRangeException(nameof(calendar))
        };

        var mismatches = await WalkAsync(_world, W.PersonaIds, anchors, EndpointSide, ViewSide);

        mismatches.Should().BeEmpty();
    }

    [Fact]
    public async Task TheWalker_ReportsADisagreement()
    {
        // Guard for the harness itself: a view that shows every pencil must be caught.
        var anchors = AnchorsOf(CalendarRef.Chores(W.Molecule1), (AnnotationAnchorKind.DateHeader, 0));
        var mismatches = await WalkAsync(_world, new[] { W.PEmployee }, anchors, EndpointSide,
            (_, _, _, action) => Task.FromResult(action == AnnotationAction.WriteFreeText || action == AnnotationAction.Read));

        mismatches.Should().ContainSingle(m => m.Contains("WriteFreeText"));
    }
}
