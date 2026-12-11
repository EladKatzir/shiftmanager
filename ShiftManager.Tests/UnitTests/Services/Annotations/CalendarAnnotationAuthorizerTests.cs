using System.Text.RegularExpressions;
using FluentAssertions;
using Moq;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-04: <see cref="ICalendarAnnotationAuthorizer"/> — the permission matrix of 05 §7 (PDR-02, 03, 04, 09, 11, 14,
/// 15; RD-03, RD-06) as ONE rule set: <c>GetPermissionsAsync</c> does every grant lookup of a calendar, the pure
/// members answer per anchor, and <c>AuthorizeWriteAsync</c> runs resolver (404) → validator (400/403) in that order.
///
/// <para>Real SQLite, two Projects (<see cref="CalendarAnnotationWorld"/>), personas holding the grants the REAL role
/// templates give them (<see cref="CalendarAnnotationWorld.SeedPersonasAsync"/>), the real GrantService, the real P0-09
/// ShiftAssignScope and the real P0-07 OnDutyService.</para>
///
/// <para>Matrix legend (per calendar, one character per column): <c>Y</c> allowed, <c>n</c> refused, <c>-</c> the
/// calendar does not resolve for the persona (404 upstream: every column refused).
/// Shifts <c>shifts:1:1</c>: Read · FreeText header · FreeText slot (M1 type) · FreeText slot (area-wide type) ·
/// FreeText other's person-day · FreeText own person-day · Create note · Delete other's note as moderator.
/// Chores <c>chores:1</c>: Read · FT header · FT other · FT own · Note · Moderator delete.
/// On-Duty <c>onduty:1</c>: Read · FT header · FT duty slot · Note · Moderator delete.
/// Overview <c>overview:1</c>: Read · FT header · FT other · FT own · Note · Moderator delete.</para>
/// </summary>
public sealed class CalendarAnnotationAuthorizerTests : IAsyncLifetime
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public Task InitializeAsync() => _world.SeedPersonasAsync();

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static readonly DateOnly D = W.D;

    private static readonly CalendarRef ShiftsM1 = CalendarRef.Shifts(W.Molecule1, W.Alhut);
    private static readonly CalendarRef ChoresM1 = CalendarRef.Chores(W.Molecule1);
    private static readonly CalendarRef OnDutyA1 = CalendarRef.OnDuty(W.Area1);
    private static readonly CalendarRef OverviewDesk1 = CalendarRef.Overview(W.Desk1);

    private static CellAnchor Header(CalendarRef calendar) => new(calendar, AnnotationAnchorKind.DateHeader, D, 0);
    private static CellAnchor Person(CalendarRef calendar, int userId) => new(calendar, AnnotationAnchorKind.PersonDay, D, userId);
    private static CellAnchor Slot(CalendarRef calendar, int shiftTypeId) => new(calendar, AnnotationAnchorKind.ShiftSlot, D, shiftTypeId);
    private static CellAnchor Duty(CalendarRef calendar, int typeValue) => new(calendar, AnnotationAnchorKind.DutySlot, D, typeValue);

    /// <summary>A note by <paramref name="authorId"/>; a deleted one was deleted by its author unless
    /// <paramref name="deletionKind"/> says otherwise (R107).</summary>
    private static NoteFacts NoteBy(int? authorId, CellAnchor anchor, bool deleted = false, int noteId = 1,
        NoteDeletionKind? deletionKind = null) =>
        new(noteId, authorId, deleted, anchor, deleted ? deletionKind ?? NoteDeletionKind.Author : null);

    private static NoteFacts ModeratorDeleted(int? authorId, CellAnchor anchor) =>
        NoteBy(authorId, anchor, deleted: true, deletionKind: NoteDeletionKind.Moderator);

    private async Task<AnnotationWriteAccess> GateAsync(int userId, CellAnchor anchor, int? switchedDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        return await W.Authorizer(caller).AuthorizeWriteAsync(anchor, userId);
    }

    private async Task<CalendarAnnotationPermissions> PermissionsAsync(int userId, CalendarRef calendar,
        int? switchedDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        var context = await W.Resolver(caller).ResolveAsync(calendar.ScopeKey, userId);
        return await W.Authorizer(caller).GetPermissionsAsync(context, userId);
    }

    /// <summary>The endpoint decision for a Free Text write: the gate let the anchor through and the rule allows it.</summary>
    private async Task<bool> CanWriteFreeTextAsync(int userId, CellAnchor anchor, int? switchedDesk = null)
    {
        var gate = await GateAsync(userId, anchor, switchedDesk);
        var rule = gate.Permissions.CanWriteFreeText(anchor, gate.SubjectFacts);
        gate.Permissions.CanRestoreFreeText(anchor, gate.SubjectFacts).Should().Be(rule,
            "restoring Free Text follows the write rule (05 §7, one column)");
        return gate.Status == AnnotationAccessStatus.Ok && rule;
    }

    private async Task<bool> CanCreateNoteAsync(int userId, CellAnchor anchor, int? switchedDesk = null)
    {
        var gate = await GateAsync(userId, anchor, switchedDesk);
        var rule = gate.Permissions.CanCreateNote(anchor);
        gate.Permissions.CanNotify(anchor).Should().Be(rule, "CanNotify = CanCreateNote on the anchor (05 §7)");
        return gate.Status == AnnotationAccessStatus.Ok && rule;
    }

    private async Task<bool> CanModerateAsync(int userId, CellAnchor anchor)
    {
        var gate = await GateAsync(userId, anchor);
        var (allowed, asModerator) = gate.Permissions.CanDeleteNote(NoteBy(W.Alice, anchor));
        if (allowed)
            asModerator.Should().BeTrue("a note by someone else can only be deleted as a moderator");
        return gate.Status == AnnotationAccessStatus.Ok && allowed;
    }

    private async Task<bool> CanReadAsync(int userId, CellAnchor anchor, int? switchedDesk = null)
    {
        var gate = await GateAsync(userId, anchor, switchedDesk);
        return gate.Status != AnnotationAccessStatus.NotFound && gate.Permissions.CanRead(anchor);
    }

    private static void AssertRow(string calendar, int persona, string expected, IReadOnlyList<(string Column, bool Actual)> cells)
    {
        expected.Length.Should().Be(cells.Count, "the {0} row must name every column", calendar);
        var failures = new List<string>();
        for (var i = 0; i < cells.Count; i++)
        {
            var want = expected[i] == 'Y';
            if (cells[i].Actual != want)
                failures.Add($"{calendar}.{cells[i].Column}: expected {(want ? "allowed" : "refused")}, was {(cells[i].Actual ? "allowed" : "refused")}");
        }
        failures.Should().BeEmpty("persona {0} on {1} must match 05 §7 ('{2}')", persona, calendar, expected);
    }

    private async Task AssertNotFoundAsync(string calendarName, int persona, CalendarRef calendar)
    {
        var gate = await GateAsync(persona, Header(calendar));
        gate.Status.Should().Be(AnnotationAccessStatus.NotFound, "{0} must not resolve for persona {1}", calendarName, persona);
        gate.Permissions.CanView.Should().BeFalse();
        gate.Permissions.CanRead(Header(calendar)).Should().BeFalse();
        gate.Permissions.CanCreateNote(Header(calendar)).Should().BeFalse();
    }

    // ---- the persona matrix ----------------------------------------------------------------------------------------

    [Theory]
    //          persona                 Shifts RHMAOSND   Chores RHOSND  OnDuty RHTND  Overview RHOSND
    [InlineData(W.PEmployee,           "YnnnnYYn",       "YnnYYn",      "YYYYn",      "YYYYYn")]
    [InlineData(W.PLead,               "YYYYYYYY",       "YYYYYY",      "YYYYn",      "YYYYYY")]
    [InlineData(W.PBRDirector,         "YYYYYYYY",       "YYYYYY",      "YYYYY",      "YYYYYY")]
    [InlineData(W.PMoleculeAdmin,      "YYYYYYYY",       "YYYYYY",      "YYYYY",      "YYYYYY")]
    [InlineData(W.PAssigner,           "YnnnnYYn",       "YYYYYY",      "YYYYn",      "YYYYYY")]
    // R102: §7's Trainee bullet narrows D21 — a Trainee writes Free Text only on their own person-day, Overview included.
    [InlineData(W.PTrainee,            "YnnnnYYn",       "YnnYYn",      "YnnYn",      "YnnYYn")]
    [InlineData(W.PGroupUser,          "YnnnnnYn",       "YnnnYn",      "YYYYn",      "YYYnYn")]
    [InlineData(W.PMil,                "YnnnnYYn",       "YnnnYn",      "YYYYn",      "YYYnYn")]
    [InlineData(W.PTemplateless,       "YnnnnYYn",       "YnnYYn",      "YYYYn",      "YYYYYn")]
    [InlineData(W.POnDutyManager,      "YnnnnYYn",       "YnnYYn",      "YYYYY",      "YYYYYY")]
    [InlineData(W.POwner,              "YYYYYYYY",       "YYYYYY",      "YYYYY",      "YYYYYY")]
    [InlineData(W.POtherMoleculeAdmin, "--------",       "------",      "YYYYY",      "------")]
    [InlineData(W.POtherDeskDirector,  "YYYYYYYY",       "YYYYYY",      "YYYYY",      "Ynnnnn")]
    [InlineData(W.PP2Manager,          "--------",       "------",      "-----",      "------")]
    public async Task PersonaMatrix_MatchesThePermissionTableOf05Section7(int persona, string shifts, string chores,
        string onDuty, string overview)
    {
        // Shifts (m=1, jt=Alhut)
        if (shifts.StartsWith('-'))
            await AssertNotFoundAsync("Shifts", persona, ShiftsM1);
        else
            AssertRow("Shifts", persona, shifts, new List<(string, bool)>
            {
                ("Read", await CanReadAsync(persona, Header(ShiftsM1))),
                ("FreeTextHeader", await CanWriteFreeTextAsync(persona, Header(ShiftsM1))),
                ("FreeTextSlotMoleculeType", await CanWriteFreeTextAsync(persona, Slot(ShiftsM1, W.AlhutMorning))),
                ("FreeTextSlotAreaType", await CanWriteFreeTextAsync(persona, Slot(ShiftsM1, W.AreaAlhut))),
                ("FreeTextOthersPersonDay", await CanWriteFreeTextAsync(persona, Person(ShiftsM1, W.Alice))),
                ("FreeTextOwnPersonDay", await CanWriteFreeTextAsync(persona, Person(ShiftsM1, persona))),
                ("CreateNote", await CanCreateNoteAsync(persona, Header(ShiftsM1))),
                ("ModeratorDelete", await CanModerateAsync(persona, Header(ShiftsM1)))
            });

        if (chores.StartsWith('-'))
            await AssertNotFoundAsync("Chores", persona, ChoresM1);
        else
            AssertRow("Chores", persona, chores, new List<(string, bool)>
            {
                ("Read", await CanReadAsync(persona, Header(ChoresM1))),
                ("FreeTextHeader", await CanWriteFreeTextAsync(persona, Header(ChoresM1))),
                ("FreeTextOthersPersonDay", await CanWriteFreeTextAsync(persona, Person(ChoresM1, W.Alice))),
                ("FreeTextOwnPersonDay", await CanWriteFreeTextAsync(persona, Person(ChoresM1, persona))),
                ("CreateNote", await CanCreateNoteAsync(persona, Header(ChoresM1))),
                ("ModeratorDelete", await CanModerateAsync(persona, Header(ChoresM1)))
            });

        if (onDuty.StartsWith('-'))
            await AssertNotFoundAsync("OnDuty", persona, OnDutyA1);
        else
            AssertRow("OnDuty", persona, onDuty, new List<(string, bool)>
            {
                ("Read", await CanReadAsync(persona, Header(OnDutyA1))),
                ("FreeTextHeader", await CanWriteFreeTextAsync(persona, Header(OnDutyA1))),
                ("FreeTextDutySlot", await CanWriteFreeTextAsync(persona, Duty(OnDutyA1, 0))),
                ("CreateNote", await CanCreateNoteAsync(persona, Duty(OnDutyA1, 0))),
                ("ModeratorDelete", await CanModerateAsync(persona, Duty(OnDutyA1, 0)))
            });

        if (overview.StartsWith('-'))
            await AssertNotFoundAsync("Overview", persona, OverviewDesk1);
        else
            AssertRow("Overview", persona, overview, new List<(string, bool)>
            {
                ("Read", await CanReadAsync(persona, Header(OverviewDesk1))),
                ("FreeTextHeader", await CanWriteFreeTextAsync(persona, Header(OverviewDesk1))),
                ("FreeTextOthersPersonDay", await CanWriteFreeTextAsync(persona, Person(OverviewDesk1, W.Alice))),
                ("FreeTextOwnPersonDay", await CanWriteFreeTextAsync(persona, Person(OverviewDesk1, persona))),
                ("CreateNote", await CanCreateNoteAsync(persona, Person(OverviewDesk1, W.Alice))),
                ("ModeratorDelete", await CanModerateAsync(persona, Person(OverviewDesk1, W.Alice)))
            });
    }

    // ---- author actions (05 §7 "Edit / restore note: author"; "Delete note: author ∨ Mod_cal") ------------------------

    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.PTrainee)]
    [InlineData(W.PGroupUser)]
    [InlineData(W.PLead)]
    [InlineData(W.POwner)]
    public async Task TheAuthor_EditsDeletesAndRestoresTheirOwnNote_NeverAsModerator(int persona)
    {
        foreach (var anchor in new[] { Header(ShiftsM1), Header(ChoresM1), Duty(OnDutyA1, 0), Header(OverviewDesk1) })
        {
            var permissions = (await GateAsync(persona, anchor)).Permissions;
            var own = NoteBy(persona, anchor);
            permissions.CanEditNote(own).Should().BeTrue("{0}: the author edits their own note", anchor.AnchorKey);
            permissions.CanRestoreNote(own).Should().BeTrue("{0}: the author restores their own note", anchor.AnchorKey);
            permissions.CanDeleteNote(own).Should().Be((true, false), "{0}: the author deletes as the author", anchor.AnchorKey);

            var ownDeleted = NoteBy(persona, anchor, deleted: true);
            permissions.CanEditNote(ownDeleted).Should().BeFalse("{0}: a deleted note is restored, not edited", anchor.AnchorKey);
            permissions.CanDeleteNote(ownDeleted).Should().Be((false, false), "{0}: already deleted", anchor.AnchorKey);
            permissions.CanRestoreNote(ownDeleted).Should().BeTrue("{0}: restore is by the author only (05 §8)", anchor.AnchorKey);
            permissions.CanSeeDeletedNoteText(ownDeleted).Should().BeTrue("{0}: the author sees their deleted note's text", anchor.AnchorKey);
        }
    }

    [Fact]
    public async Task AModerator_DeletesOthersNotes_ButNeverEditsOrRestoresThem()
    {
        var anchor = Header(ShiftsM1);
        var lead = (await GateAsync(W.PLead, anchor)).Permissions;
        var others = NoteBy(W.Alice, anchor);

        lead.CanDeleteNote(others).Should().Be((true, true), "a Shifts moderator (AssignShifts in the target scope) deletes as moderator");
        lead.CanEditNote(others).Should().BeFalse("moderators never edit other people's notes (D11)");
        lead.CanRestoreNote(others).Should().BeFalse("moderators never restore other people's notes");
        lead.CanRestoreNote(NoteBy(W.Alice, anchor, deleted: true)).Should().BeFalse();

        var employee = (await GateAsync(W.PEmployee, anchor)).Permissions;
        employee.CanDeleteNote(others).Should().Be((false, false), "a reader without a moderator grant cannot delete another's note");
        employee.CanEditNote(others).Should().BeFalse();
    }

    // ---- R107 (owner decision C20): only moderators undo a moderator deletion -------------------------------------

    [Theory]
    [InlineData("shifts", W.PLead)]
    [InlineData("chores", W.PAssigner)]
    public async Task R107_TheAuthorCannotUndeleteAModeratorDeletedNote_AModeratorCan(string calendar, int moderator)
    {
        var anchor = calendar == "shifts" ? Header(ShiftsM1) : Header(ChoresM1);
        var note = ModeratorDeleted(W.PEmployee, anchor);

        (await GateAsync(W.PEmployee, anchor)).Permissions.CanRestoreNote(note)
            .Should().BeFalse("only moderators undo a moderator deletion (R107)");
        (await GateAsync(moderator, anchor)).Permissions.CanRestoreNote(note)
            .Should().BeTrue("a moderator of the calendar undoes a moderator deletion (R107)");
        (await GateAsync(W.PGroupUser, anchor)).Permissions.CanRestoreNote(note)
            .Should().BeFalse("a reader who is neither moderator nor author cannot undo it");
    }

    [Fact]
    public async Task R107_TheAuthorUndeletesTheirOwnDeletion_AModeratorCannotUndoIt()
    {
        var anchor = Header(ShiftsM1);
        var authorDeleted = NoteBy(W.PEmployee, anchor, deleted: true, deletionKind: NoteDeletionKind.Author);

        (await GateAsync(W.PEmployee, anchor)).Permissions.CanRestoreNote(authorDeleted).Should().BeTrue();
        (await GateAsync(W.PLead, anchor)).Permissions.CanRestoreNote(authorDeleted)
            .Should().BeFalse("an author's own deletion is theirs to undo; a moderator never restores other people's notes");
    }

    [Fact]
    public async Task R107_AModeratorCannotRestoreAnOldVersionOfSomeoneElsesLiveNote_TheAuthorCan()
    {
        var anchor = Header(ShiftsM1);
        var live = NoteBy(W.PEmployee, anchor);

        (await GateAsync(W.PLead, anchor)).Permissions.CanRestoreNote(live).Should().BeFalse("AC 18 is unchanged");
        (await GateAsync(W.PEmployee, anchor)).Permissions.CanRestoreNote(live).Should().BeTrue();
    }

    [Fact]
    public async Task R107_ADeletedNoteOfUnknownDeletionKind_IsTreatedAsAModeratorDeletion()
    {
        var anchor = Header(ShiftsM1);
        var unknown = new NoteFacts(1, W.PEmployee, true, anchor, DeletionKind: null);

        (await GateAsync(W.PEmployee, anchor)).Permissions.CanRestoreNote(unknown).Should().BeFalse("fail closed");
        (await GateAsync(W.PLead, anchor)).Permissions.CanRestoreNote(unknown).Should().BeTrue();
    }

    [Fact]
    public async Task R107_AModeratorCannotUndoAModeratorDeletion_OnAReadOnlyLevel()
    {
        var old = Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive));
        (await GateAsync(W.PLead, old)).Permissions.CanRestoreNote(ModeratorDeleted(W.PEmployee, old)).Should().BeFalse();
    }

    [Fact]
    public async Task ANoteWithoutAnAuthor_CanOnlyBeDeletedByAModerator()
    {
        var anchor = Header(ChoresM1);
        var orphan = NoteBy(null, anchor);

        (await GateAsync(W.PAssigner, anchor)).Permissions.CanDeleteNote(orphan).Should().Be((true, true));
        var employee = (await GateAsync(W.PEmployee, anchor)).Permissions;
        employee.CanDeleteNote(orphan).Should().Be((false, false));
        employee.CanEditNote(orphan).Should().BeFalse();
        employee.CanRestoreNote(orphan).Should().BeFalse();
    }

    // ---- deleted-note text (PDR-15) ---------------------------------------------------------------------------------

    [Fact]
    public async Task DeletedNoteText_IsVisibleToTheAuthorAndModeratorsOnly_LiveNoteTextToEveryReader()
    {
        var anchor = Header(ShiftsM1);
        var deleted = NoteBy(W.PEmployee, anchor, deleted: true);
        var live = NoteBy(W.PEmployee, anchor);

        (await GateAsync(W.PEmployee, anchor)).Permissions.CanSeeDeletedNoteText(deleted).Should().BeTrue("author");
        (await GateAsync(W.PLead, anchor)).Permissions.CanSeeDeletedNoteText(deleted).Should().BeTrue("Shifts moderator");
        var trainee = (await GateAsync(W.PTrainee, anchor)).Permissions;
        trainee.CanSeeDeletedNoteText(deleted).Should().BeFalse("a plain reader never sees a deleted note's text");
        trainee.CanSeeDeletedNoteText(live).Should().BeTrue("a live note's text is visible to every reader of the cell");
        (await GateAsync(W.PP2Manager, anchor)).Permissions.CanSeeDeletedNoteText(live).Should().BeFalse("no reader → nothing");
    }

    [Fact]
    public async Task DeletedNoteText_OnAnAreaWideSlot_IsVisibleToTheSiblingMoleculeModerator_NotOnAMoleculeSlot()
    {
        var areaSlot = Slot(ShiftsM1, W.AreaAlhut);
        var moleculeSlot = Slot(ShiftsM1, W.AlhutMorning);
        var permissions = (await GateAsync(W.PSiblingAssigner, areaSlot)).Permissions;

        permissions.CanSeeDeletedNoteText(NoteBy(W.Alice, areaSlot, deleted: true)).Should().BeTrue();
        permissions.CanSeeDeletedNoteText(NoteBy(W.Alice, moleculeSlot, deleted: true)).Should().BeFalse();
    }

    // ---- Overview: Team-visible desk is a read-only projection (PDR-04, RD-06) ----------------------------------------

    [Fact]
    public async Task OverviewOfATeamVisibleDesk_IsReadable_AndEveryWriteIsFalse_EvenForTheAuthorAndAManager()
    {
        var permissions = await PermissionsAsync(W.POtherDeskDirector, OverviewDesk1);
        permissions.CanView.Should().BeTrue();
        permissions.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection);
        permissions.IsReadOnly.Should().BeTrue();

        var header = Header(OverviewDesk1);
        var person = Person(OverviewDesk1, W.Alice);
        var aliceFacts = new SubjectFacts(W.Alice, W.Desk1, InRoster: true);
        var own = NoteBy(W.POtherDeskDirector, person);
        permissions.CanRead(header).Should().BeTrue();
        permissions.CanRead(person).Should().BeTrue();
        permissions.CanWriteFreeText(header, SubjectFacts.None).Should().BeFalse();
        permissions.CanWriteFreeText(person, aliceFacts).Should().BeFalse();
        permissions.CanRestoreFreeText(person, aliceFacts).Should().BeFalse();
        permissions.CanCreateNote(person).Should().BeFalse();
        permissions.CanNotify(person).Should().BeFalse();
        permissions.CanEditNote(own).Should().BeFalse();
        permissions.CanRestoreNote(own).Should().BeFalse();
        permissions.CanDeleteNote(own).Should().Be((false, false));
        permissions.CanDeleteNote(NoteBy(W.Alice, person)).Should().Be((false, false));
        // Reading is not writing: the desk manager (HasCalendarAssignPermissionForCompanyAsync) still sees a deleted
        // note's text, as on the desk's own Overview (PDR-15 is a read rule).
        permissions.CanSeeDeletedNoteText(NoteBy(W.Alice, person, deleted: true)).Should().BeTrue();

        (await GateAsync(W.POtherDeskDirector, person)).Status.Should().Be(AnnotationAccessStatus.Forbidden,
            "readable but not writable → 403");
    }

    // ---- switched desk (the active desk is switcher-aware, R93) -------------------------------------------------------

    [Fact]
    public async Task ASwitchedMember_WritesOnTheActiveDeskOnly_AndTheirHomeDeskBecomesATeamProjection()
    {
        // Mil switched to Desk3 (Molecule 2): Desk1 (home) is now a Team-visible desk → read-only.
        var home = await PermissionsAsync(W.PMil, OverviewDesk1, switchedDesk: W.Desk3);
        home.CanView.Should().BeTrue();
        home.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection);
        home.CanCreateNote(Person(OverviewDesk1, W.Alice)).Should().BeFalse();

        // Desk3 is the active desk: Cell Notes yes (note permission, V); Free Text needs WriteOverviewNotes covering
        // Desk3 (D21) — Mil's Employee-template grant covers Molecule 1 only.
        var desk3 = CalendarRef.Overview(W.Desk3);
        (await CanCreateNoteAsync(W.PMil, Person(desk3, W.Dan), W.Desk3)).Should().BeTrue();
        (await CanWriteFreeTextAsync(W.PMil, Header(desk3), W.Desk3)).Should().BeFalse();
        (await CanWriteFreeTextAsync(W.PMil, Person(desk3, W.Dan), W.Desk3)).Should().BeFalse();

        // Molecule 2's Shifts calendar is viewable through the active desk: notes yes, Free Text (assigner) no.
        var shiftsM2 = CalendarRef.Shifts(W.Molecule2, W.Alhut);
        (await CanCreateNoteAsync(W.PMil, Header(shiftsM2), W.Desk3)).Should().BeTrue();
        (await CanWriteFreeTextAsync(W.PMil, Header(shiftsM2), W.Desk3)).Should().BeFalse();
        (await CanWriteFreeTextAsync(W.PMil, Slot(shiftsM2, W.M2Alhut), W.Desk3)).Should().BeFalse();
    }

    // ---- Tech calendar ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TechCalendar_UsesTheMoleculeWithoutAJobType()
    {
        var tech = CalendarRef.Shifts(W.Molecule6Tech, null);

        (await CanWriteFreeTextAsync(W.PTechAdmin, Header(tech))).Should().BeTrue();
        (await CanWriteFreeTextAsync(W.PTechAdmin, Slot(tech, W.TechA))).Should().BeTrue();
        (await CanWriteFreeTextAsync(W.PTechAdmin, Person(tech, W.PTechEmployee))).Should().BeTrue();
        (await CanCreateNoteAsync(W.PTechAdmin, Header(tech))).Should().BeTrue();

        (await CanWriteFreeTextAsync(W.PTechEmployee, Header(tech))).Should().BeFalse();
        (await CanWriteFreeTextAsync(W.PTechEmployee, Slot(tech, W.TechA))).Should().BeFalse();
        (await CanWriteFreeTextAsync(W.PTechEmployee, Person(tech, W.PTechEmployee))).Should().BeTrue("own person-day");
        (await CanCreateNoteAsync(W.PTechEmployee, Slot(tech, W.TechA))).Should().BeTrue();

        // Molecule 1's MoleculeAdmin cannot open Molecule 6's calendar: 404, nothing else is evaluated.
        (await GateAsync(W.PMoleculeAdmin, Header(tech))).Status.Should().Be(AnnotationAccessStatus.NotFound);
        // The Owner (AdminAccess) can.
        (await CanWriteFreeTextAsync(W.POwner, Slot(tech, W.TechB))).Should().BeTrue();
    }

    // ---- area-wide shift types (RD-03) ------------------------------------------------------------------------------

    [Fact]
    public async Task AreaWideShiftType_ASiblingMoleculeAssignerWritesItsSlot_ButNoMoleculeCell()
    {
        (await CanWriteFreeTextAsync(W.PSiblingAssigner, Slot(ShiftsM1, W.AreaAlhut))).Should().BeTrue(
            "AssignShifts of a molecule inside the type's area, job-type compatible (RD-03)");
        (await CanWriteFreeTextAsync(W.PSiblingAssigner, Slot(ShiftsM1, W.AreaShared))).Should().BeTrue(
            "an area-wide type without a job type matches a grant without one");
        (await CanWriteFreeTextAsync(W.PSiblingAssigner, Slot(ShiftsM1, W.AlhutMorning))).Should().BeFalse(
            "Molecule 1's own type is Molecule 1's assigners'");
        (await CanWriteFreeTextAsync(W.PSiblingAssigner, Header(ShiftsM1))).Should().BeFalse(
            "the header is the (molecule, job type) board's: CanAssignForCalendarAsync(1, Alhut)");
        (await CanWriteFreeTextAsync(W.PSiblingAssigner, Person(ShiftsM1, W.Alice))).Should().BeFalse();
        (await CanCreateNoteAsync(W.PSiblingAssigner, Slot(ShiftsM1, W.AlhutMorning))).Should().BeTrue();
        (await CanModerateAsync(W.PSiblingAssigner, Slot(ShiftsM1, W.AreaAlhut))).Should().BeTrue();
        (await CanModerateAsync(W.PSiblingAssigner, Slot(ShiftsM1, W.AlhutMorning))).Should().BeFalse();
    }

    [Fact]
    public async Task AShiftTypeTheCalendarDoesNotRender_IsNeverWritable_EvenForItsOwnAssigner()
    {
        // The Lead assigns Molecule 1 only, the sibling assigner Molecule 2; a Molecule 2 type is not on Molecule 1's
        // calendar: the permissions object has no entry for it (and the validator refuses it as Invalid).
        var lead = (await GateAsync(W.PLead, Header(ShiftsM1))).Permissions;
        lead.CanWriteFreeText(Slot(ShiftsM1, W.M2Alhut), SubjectFacts.None).Should().BeFalse();
        (await GateAsync(W.PLead, Slot(ShiftsM1, W.M2Alhut))).Status.Should().Be(AnnotationAccessStatus.Invalid);
    }

    // ---- tab levels (PDR-01, PDR-12) --------------------------------------------------------------------------------

    [Fact]
    public async Task ATabLevel_UsesTheCalendarsRules_AndAnInactiveTabIsReadOnly()
    {
        var geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);
        (await CanWriteFreeTextAsync(W.PLead, Header(geo))).Should().BeTrue();
        (await CanWriteFreeTextAsync(W.PLead, Slot(geo, W.AlhutMorning))).Should().BeTrue();
        (await CanWriteFreeTextAsync(W.PEmployee, Header(geo))).Should().BeFalse();
        (await CanCreateNoteAsync(W.PEmployee, Header(geo))).Should().BeTrue();

        var old = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive);
        var gate = await GateAsync(W.PLead, Header(old));
        gate.Status.Should().Be(AnnotationAccessStatus.Forbidden, "an inactive tab is readable but takes no writes (R92)");
        var permissions = gate.Permissions;
        permissions.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.InactiveTab);
        permissions.CanRead(Header(old)).Should().BeTrue();
        permissions.CanWriteFreeText(Header(old), SubjectFacts.None).Should().BeFalse();
        permissions.CanCreateNote(Header(old)).Should().BeFalse();
        permissions.CanDeleteNote(NoteBy(W.PLead, Header(old))).Should().Be((false, false));
        permissions.CanDeleteNote(NoteBy(W.Alice, Header(old))).Should().Be((false, false));
        permissions.CanRestoreNote(NoteBy(W.PLead, Header(old), deleted: true)).Should().BeFalse();
        permissions.CanSeeDeletedNoteText(NoteBy(W.Alice, Header(old), deleted: true)).Should().BeTrue(
            "a moderator still reads the deleted text of a read-only level");
    }

    [Fact]
    public async Task TheOtherLevelsNotes_AreReadable_ButOnlyWritableThroughTheirOwnLevel()
    {
        var geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);
        var onTab = (await GateAsync(W.PEmployee, Header(geo))).Permissions;
        var calendarLevelNote = NoteBy(W.PEmployee, Header(ShiftsM1));

        onTab.CanRead(Header(ShiftsM1)).Should().BeTrue("a tab shows the calendar level read-only (PDR-01)");
        onTab.CanEditNote(calendarLevelNote).Should().BeFalse("the editor targets the viewed level only");
        onTab.CanDeleteNote(calendarLevelNote).Should().Be((false, false));
        onTab.CanCreateNote(Header(ShiftsM1)).Should().BeFalse();

        var onAll = (await GateAsync(W.PEmployee, Header(ShiftsM1))).Permissions;
        onAll.CanEditNote(calendarLevelNote).Should().BeTrue();
        onAll.CanRead(Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive))).Should().BeTrue(
            "All shows every tab level read-only, removed tabs included");
    }

    // ---- note permission N (WriteOverviewNotes) -----------------------------------------------------------------------

    [Fact]
    public async Task WithoutTheNotePermission_APersonIsReadOnly_AssignerFreeTextIncluded_R101()
    {
        _world.RevokeAll(W.PEmployee, "WriteOverviewNotes");

        (await CanReadAsync(W.PEmployee, Header(ShiftsM1))).Should().BeTrue();
        (await CanCreateNoteAsync(W.PEmployee, Header(ShiftsM1))).Should().BeFalse();
        (await CanWriteFreeTextAsync(W.PEmployee, Person(ShiftsM1, W.PEmployee))).Should().BeFalse("Self needs N");
        (await CanWriteFreeTextAsync(W.PEmployee, Header(OverviewDesk1))).Should().BeFalse("Overview writers are N holders of the desk");
        var permissions = (await GateAsync(W.PEmployee, Header(ShiftsM1))).Permissions;
        permissions.CanEditNote(NoteBy(W.PEmployee, Header(ShiftsM1))).Should().BeFalse("read-only: no own-note edits");
        permissions.CanDeleteNote(NoteBy(W.PEmployee, Header(ShiftsM1))).Should().Be((false, false));
        // R101: N gates EVERY annotation write — the Employee is an on-call editor of Area 1, yet read-only without N.
        (await CanWriteFreeTextAsync(W.PEmployee, Duty(OnDutyA1, 0))).Should().BeFalse("R101: A_cal Free Text needs N too");
    }

    /// <summary>R101, one revoked-N case per kind: an assigner / moderator without N writes no Free Text and deletes
    /// no one's note.</summary>
    [Theory]
    [InlineData("shifts")]
    [InlineData("chores")]
    [InlineData("onduty")]
    [InlineData("overview")]
    public async Task WithoutTheNotePermission_AnAssignerAndModeratorWritesNothing_R101(string kind)
    {
        // The MoleculeAdmin is assigner AND moderator on every Molecule 1 / Area 1 / Desk1 calendar (matrix row).
        var anchors = kind switch
        {
            "shifts" => new[] { Header(ShiftsM1), Slot(ShiftsM1, W.AlhutMorning), Person(ShiftsM1, W.Alice) },
            "chores" => new[] { Header(ChoresM1), Person(ChoresM1, W.Alice) },
            "onduty" => new[] { Header(OnDutyA1), Duty(OnDutyA1, 0) },
            _ => new[] { Header(OverviewDesk1), Person(OverviewDesk1, W.Alice) }
        };
        foreach (var anchor in anchors)
        {
            (await CanWriteFreeTextAsync(W.PMoleculeAdmin, anchor)).Should().BeTrue("{0}: with N (control)", anchor.AnchorKey);
            (await CanModerateAsync(W.PMoleculeAdmin, anchor)).Should().BeTrue("{0}: with N (control)", anchor.AnchorKey);
            (await GateAsync(W.PMoleculeAdmin, anchor)).Permissions.CanRestoreNote(ModeratorDeleted(W.Alice, anchor))
                .Should().BeTrue("{0}: with N a moderator undoes a moderator deletion (R107, control)", anchor.AnchorKey);
        }

        _world.RevokeAll(W.PMoleculeAdmin, "WriteOverviewNotes");

        foreach (var anchor in anchors)
        {
            (await CanReadAsync(W.PMoleculeAdmin, anchor)).Should().BeTrue("{0}: still a reader", anchor.AnchorKey);
            (await CanWriteFreeTextAsync(W.PMoleculeAdmin, anchor)).Should().BeFalse("{0}: R101", anchor.AnchorKey);
            (await CanCreateNoteAsync(W.PMoleculeAdmin, anchor)).Should().BeFalse("{0}: V ∧ N", anchor.AnchorKey);
            (await CanModerateAsync(W.PMoleculeAdmin, anchor)).Should().BeFalse("{0}: R101 — the moderator delete needs N", anchor.AnchorKey);
            var permissions = (await GateAsync(W.PMoleculeAdmin, anchor)).Permissions;
            permissions.CanSeeDeletedNoteText(NoteBy(W.Alice, anchor, deleted: true)).Should().BeTrue(
                "{0}: reading a deleted note's text is a read rule (PDR-15), not a write", anchor.AnchorKey);
            permissions.CanRestoreNote(ModeratorDeleted(W.Alice, anchor)).Should().BeFalse(
                "{0}: R101 — undoing a moderator deletion (R107) needs N like the moderator delete", anchor.AnchorKey);
        }
    }

    // ---- R102: Trainee Free Text only on their own person-day, every kind ------------------------------------------

    [Fact]
    public async Task ATrainee_WritesFreeTextOnlyOnTheirOwnPersonDay_OnEveryKind_EvenWithAssignerGrants_R102()
    {
        // Give the Trainee every conferring grant of Molecule 1 / Area 1: R102 still narrows them to their own row.
        _world.Grant(W.PTrainee, "AssignShifts", moleculeId: W.Molecule1);
        _world.Grant(W.PTrainee, "AssignChores", moleculeId: W.Molecule1);
        _world.Grant(W.PTrainee, "EditOnCallCalendar", areaId: W.Area1);

        foreach (var anchor in new[]
                 {
                     Header(ShiftsM1), Slot(ShiftsM1, W.AlhutMorning), Person(ShiftsM1, W.Alice), Header(ChoresM1),
                     Person(ChoresM1, W.Alice), Header(OnDutyA1), Duty(OnDutyA1, 0), Header(OverviewDesk1),
                     Person(OverviewDesk1, W.Alice)
                 })
        {
            (await CanWriteFreeTextAsync(W.PTrainee, anchor)).Should().BeFalse("{0}: R102", anchor.AnchorKey);
            (await CanCreateNoteAsync(W.PTrainee, anchor)).Should().BeTrue("{0}: Cell Notes stay open (PDR-02)", anchor.AnchorKey);
        }
        foreach (var own in new[] { Person(ShiftsM1, W.PTrainee), Person(ChoresM1, W.PTrainee), Person(OverviewDesk1, W.PTrainee) })
            (await CanWriteFreeTextAsync(W.PTrainee, own)).Should().BeTrue("{0}: own person-day", own.AnchorKey);
    }

    // ---- I-1: grants of another Project confer nothing inside the viewed Project ---------------------------------

    private async Task<List<string>> RightsOnAsync(int userId, int switchedDesk, IEnumerable<CellAnchor> anchors)
    {
        var granted = new List<string>();
        foreach (var anchor in anchors)
        {
            (await CanReadAsync(userId, anchor, switchedDesk)).Should().BeTrue("{0} must be viewable for the probe", anchor.AnchorKey);
            if (await CanWriteFreeTextAsync(userId, anchor, switchedDesk))
                granted.Add($"FreeText {anchor.AnchorKey}");
            var gate = await GateAsync(userId, anchor, switchedDesk);
            if (gate.Status == AnnotationAccessStatus.Ok && gate.Permissions.CanDeleteNote(NoteBy(W.Pat, anchor)).Allowed)
                granted.Add($"Moderator {anchor.AnchorKey}");
            if (gate.Permissions.CanSeeDeletedNoteText(NoteBy(W.Pat, anchor, deleted: true)))
                granted.Add($"DeletedText {anchor.AnchorKey}");
        }
        return granted;
    }

    private static readonly CalendarRef ShiftsM4 = CalendarRef.Shifts(W.Molecule4, W.P2Job);
    private static readonly CalendarRef ChoresM4 = CalendarRef.Chores(W.Molecule4);
    private static readonly CalendarRef OnDutyA3 = CalendarRef.OnDuty(W.Area3);
    private static readonly CalendarRef OverviewDesk4 = CalendarRef.Overview(W.Desk4);

    private static CellAnchor[] Project2Anchors() => new[]
    {
        Header(ShiftsM4), Slot(ShiftsM4, W.P2Shift), Person(ShiftsM4, W.Pat), Header(ChoresM4), Person(ChoresM4, W.Pat),
        Header(OnDutyA3), Duty(OnDutyA3, 0), Header(OverviewDesk4), Person(OverviewDesk4, W.Pat)
    };

    private static CellAnchor[] Project1Anchors() => new[]
    {
        Header(ShiftsM1), Slot(ShiftsM1, W.AlhutMorning), Slot(ShiftsM1, W.AreaAlhut), Person(ShiftsM1, W.Alice),
        Header(ChoresM1), Person(ChoresM1, W.Alice), Header(OnDutyA1), Duty(OnDutyA1, 0), Header(OverviewDesk1),
        Person(OverviewDesk1, W.Alice)
    };

    [Fact]
    public async Task AnOwnerTemplateHolder_SwitchedToAProject2Desk_HasNoWriteOrModeratorRightThere_I1()
    {
        // POwner: Owner template = AdminAccess, AssignShifts, AssignChores, ManageOnDuty, EditOnCallCalendar,
        // WriteOverviewNotes ... all at Project 1. N in Project 2 is given so only A_cal / Mod_cal are probed; that
        // Project-2 WriteOverviewNotes row is itself the Overview Free Text right (D21), the only right expected.
        _world.Grant(W.POwner, "WriteOverviewNotes", projectId: W.Project2);

        var rights = await RightsOnAsync(W.POwner, W.Desk4, Project2Anchors());

        rights.Should().BeEquivalentTo(new[]
        {
            $"FreeText {Header(OverviewDesk4).AnchorKey}", $"FreeText {Person(OverviewDesk4, W.Pat).AnchorKey}"
        }, "Project 1 grants confer nothing on Project 2 calendars (PDR-09)");
        (await CanCreateNoteAsync(W.POwner, Header(ShiftsM4), W.Desk4)).Should().BeTrue("control: V ∧ N (N in Project 2)");
    }

    [Fact]
    public async Task TheFnd01Owner_SwitchedToDesk4_GetsOnlyWhatTheirProject2GrantsGive_I1()
    {
        // W.Owner: AdminAccess and ViewAllAreas at Project 1 only; ViewShifts/ViewAllShifts/ViewChores/
        // EditOnCallCalendar at BOTH Projects. With N in Project 2, the only Project 2 right is On-Duty Free Text
        // (their own Project-2 EditOnCallCalendar) and Overview Free Text (their own Project-2 WriteOverviewNotes).
        _world.Grant(W.Owner, "WriteOverviewNotes", projectId: W.Project2);

        var rights = await RightsOnAsync(W.Owner, W.Desk4, Project2Anchors());

        rights.Should().BeEquivalentTo(new[]
        {
            $"FreeText {Header(OnDutyA3).AnchorKey}", $"FreeText {Duty(OnDutyA3, 0).AnchorKey}",
            $"FreeText {Header(OverviewDesk4).AnchorKey}", $"FreeText {Person(OverviewDesk4, W.Pat).AnchorKey}"
        });
    }

    [Fact]
    public async Task AProject2Manager_SwitchedToAProject1Desk_HasNoWriteOrModeratorRightFromProject2Grants_I1()
    {
        // The other direction: Project-2 rows (incl. Project-SCOPED rows, which HasGrantWithScopeAsync matches through
        // the caller's home Project, and AdminAccess, which the consumed checks test unscoped) confer nothing in
        // Project 1. N in Project 1 comes from a WriteOverviewNotes row at Area 2 (covers no Molecule 1 / Desk1 cell).
        _world.AddMembership(W.PP2Manager, W.Desk1);
        foreach (var key in new[] { "AdminAccess", "AssignShifts", "AssignChores", "ManageOnDuty", "EditOnCallCalendar", "WriteOverviewNotes" })
            _world.Grant(W.PP2Manager, key, projectId: W.Project2);
        _world.Grant(W.PP2Manager, "WriteOverviewNotes", areaId: W.Area2);

        var rights = await RightsOnAsync(W.PP2Manager, W.Desk1, Project1Anchors());

        rights.Should().BeEmpty("Project 2 grants confer nothing on Project 1 calendars (PDR-09)");
        (await CanCreateNoteAsync(W.PP2Manager, Header(ShiftsM1), W.Desk1)).Should().BeTrue("control: V ∧ N (N in Project 1)");
    }

    // ---- M-4: a viewable context whose ref lacks its own scope yields nothing ---------------------------------------

    [Theory]
    [InlineData(AnnotationCalendarKind.Shifts, "MoleculeId")]
    [InlineData(AnnotationCalendarKind.Chores, "MoleculeId")]
    [InlineData(AnnotationCalendarKind.OnDuty, "AreaId")]
    [InlineData(AnnotationCalendarKind.Overview, "DeskCompanyId")]
    public async Task AForgedViewableContextWithoutItsScope_YieldsNothing(AnnotationCalendarKind kind, string scopeProperty)
    {
        var calendar = kind switch
        {
            AnnotationCalendarKind.Shifts => CalendarRef.Shifts(W.Molecule1, W.Alhut),
            AnnotationCalendarKind.Chores => CalendarRef.Chores(W.Molecule1),
            AnnotationCalendarKind.OnDuty => CalendarRef.OnDuty(W.Area1),
            _ => CalendarRef.Overview(W.Desk1)
        };
        // The factories never build such a ref; forge it (the public CalendarContext.Viewable factory accepts it).
        typeof(CalendarRef)
            .GetField($"<{scopeProperty}>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(calendar, null);
        typeof(CalendarRef).GetProperty(scopeProperty)!.GetValue(calendar).Should().BeNull("the forgery must take");
        var forged = CalendarContext.Viewable(calendar, W.Project1);

        using var caller = _world.As(W.POwner);
        var permissions = await W.Authorizer(caller).GetPermissionsAsync(forged, W.POwner);

        permissions.CanView.Should().BeFalse();
        AssertNothing(permissions, Header(calendar));
    }

    [Fact]
    public async Task ASelfScopedNotePermission_IsNotTheNotePermission()
    {
        _world.RevokeAll(W.PEmployee, "WriteOverviewNotes");
        _world.Grant(W.PEmployee, "WriteOverviewNotes"); // all-null scope

        (await CanCreateNoteAsync(W.PEmployee, Header(ShiftsM1))).Should().BeFalse();
        (await CanWriteFreeTextAsync(W.PEmployee, Person(ShiftsM1, W.PEmployee))).Should().BeFalse();
    }

    [Fact]
    public async Task ANotePermissionInAnotherProject_IsNotTheNotePermissionHere()
    {
        _world.RevokeAll(W.PEmployee, "WriteOverviewNotes");
        _world.Grant(W.PEmployee, "WriteOverviewNotes", moleculeId: W.Molecule4);

        (await CanCreateNoteAsync(W.PEmployee, Header(ShiftsM1))).Should().BeFalse();
    }

    // ---- null scope, foreign anchors, no context ----------------------------------------------------------------------

    [Fact]
    public async Task ANonViewableContext_YieldsPermissionsWithEveryMemberFalse()
    {
        using var caller = _world.As(W.POwner);
        var permissions = await W.Authorizer(caller).GetPermissionsAsync(CalendarContext.NotFound, W.POwner);
        AssertNothing(permissions, Header(ShiftsM1));
        permissions.CanView.Should().BeFalse();
        permissions.Calendar.Should().BeNull();
    }

    [Fact]
    public async Task AnUnknownCaller_GetsNothing_EvenOnAViewableContext()
    {
        using var caller = _world.As(W.POwner);
        var context = await W.Resolver(caller).ResolveAsync(ShiftsM1.ScopeKey, W.POwner);
        context.CanView.Should().BeTrue();
        AssertNothing(await W.Authorizer(caller).GetPermissionsAsync(context, 0), Header(ShiftsM1));
    }

    [Fact]
    public async Task GetPermissions_RefusesANullContext()
    {
        using var caller = _world.As(W.POwner);
        var act = () => W.Authorizer(caller).GetPermissionsAsync(null!, W.POwner);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task AnAnchorOfAnotherCalendarOrKind_IsRefusedByEveryMember()
    {
        var owner = (await GateAsync(W.POwner, Header(ShiftsM1))).Permissions;
        AssertNothing(owner, Header(ChoresM1));
        AssertNothing(owner, Header(CalendarRef.Shifts(W.Molecule1, W.Text)));
        AssertNothing(owner, Header(CalendarRef.Shifts(W.Molecule2, W.Alhut)));
        AssertNothing(owner, Duty(ShiftsM1, 0)); // a duty anchor on a Shifts calendar
        AssertNothing(owner, new CellAnchor(OnDutyA1, AnnotationAnchorKind.PersonDay, D, W.Alice));
    }

    [Fact]
    public async Task APersonDayWrite_NeedsTheValidatorsFactsForThatSubject()
    {
        var lead = (await GateAsync(W.PLead, Person(ShiftsM1, W.Alice))).Permissions;
        var alice = Person(ShiftsM1, W.Alice);
        lead.CanWriteFreeText(alice, new SubjectFacts(W.Alice, W.Desk1, InRoster: true)).Should().BeTrue();
        lead.CanWriteFreeText(alice, SubjectFacts.None).Should().BeFalse("no facts → the validator did not run");
        lead.CanWriteFreeText(alice, new SubjectFacts(W.Bob, W.Desk2, InRoster: true)).Should().BeFalse("facts of another subject");
        lead.CanWriteFreeText(alice, new SubjectFacts(W.Alice, W.Desk1, InRoster: false)).Should().BeFalse("not on the roster");

        var employee = (await GateAsync(W.PEmployee, Person(ShiftsM1, W.PEmployee))).Permissions;
        employee.CanWriteFreeText(Person(ShiftsM1, W.PEmployee), new SubjectFacts(W.Alice, W.Desk1, true)).Should().BeFalse(
            "Self is the anchor's subject AND the facts' subject");
    }

    private static void AssertNothing(CalendarAnnotationPermissions permissions, CellAnchor anchor)
    {
        var facts = new SubjectFacts(anchor.TargetId, W.Desk1, InRoster: true);
        var own = NoteBy(permissions.UserId, anchor);
        var others = NoteBy(W.Alice, anchor, deleted: true);
        permissions.CanRead(anchor).Should().BeFalse("{0}", anchor.AnchorKey);
        permissions.CanWriteFreeText(anchor, facts).Should().BeFalse("{0}", anchor.AnchorKey);
        permissions.CanRestoreFreeText(anchor, facts).Should().BeFalse("{0}", anchor.AnchorKey);
        permissions.CanCreateNote(anchor).Should().BeFalse("{0}", anchor.AnchorKey);
        permissions.CanNotify(anchor).Should().BeFalse("{0}", anchor.AnchorKey);
        permissions.CanEditNote(own).Should().BeFalse("{0}", anchor.AnchorKey);
        permissions.CanRestoreNote(own).Should().BeFalse("{0}", anchor.AnchorKey);
        permissions.CanDeleteNote(own).Should().Be((false, false), "{0}", anchor.AnchorKey);
        permissions.CanDeleteNote(others).Should().Be((false, false), "{0}", anchor.AnchorKey);
        permissions.CanSeeDeletedNoteText(others).Should().BeFalse("{0}", anchor.AnchorKey);
    }

    // ---- the write gate: resolver (404) BEFORE validator (M5), no existence oracle ------------------------------------

    [Fact]
    public async Task TheGate_NeverConsultsTheValidator_ForACalendarTheCallerCannotView()
    {
        var validator = new Mock<ICalendarAnchorValidator>(MockBehavior.Strict);
        using var caller = _world.As(W.PEmployee);
        var authorizer = W.Authorizer(caller, validator.Object);

        // Another Project's calendar with a malformed anchor (header target ≠ 0): 404, never 400.
        var p2 = new CellAnchor(CalendarRef.Shifts(W.Molecule4, W.P2Job), AnnotationAnchorKind.DateHeader, D, 7);
        var gate = await authorizer.AuthorizeWriteAsync(p2, W.PEmployee);

        gate.Status.Should().Be(AnnotationAccessStatus.NotFound);
        gate.Permissions.CanView.Should().BeFalse();
        gate.SubjectFacts.Should().Be(SubjectFacts.None);
        validator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheGate_NeverConsultsTheValidator_ForAReadOnlyLevel()
    {
        var validator = new Mock<ICalendarAnchorValidator>(MockBehavior.Strict);
        using var caller = _world.As(W.POtherDeskDirector);
        var gate = await W.Authorizer(caller, validator.Object)
            .AuthorizeWriteAsync(Person(OverviewDesk1, W.Alice), W.POtherDeskDirector);

        gate.Status.Should().Be(AnnotationAccessStatus.Forbidden);
        gate.Permissions.CanRead(Person(OverviewDesk1, W.Alice)).Should().BeTrue();
        validator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheGate_ProjectBound_HoldsForAnOwnerWithProjectScopedGrantsInBothProjects()
    {
        // The FND-01 Owner holds Project-scoped grants in Project 1 and 2 and AdminAccess at Project 1; switched to
        // Desk4 (Project 2), Project 1 calendars do not exist for them.
        foreach (var anchor in new[] { Header(ShiftsM1), Header(ChoresM1), Header(OnDutyA1), Header(OverviewDesk1) })
            (await GateAsync(W.Owner, anchor, switchedDesk: W.Desk4)).Status.Should().Be(AnnotationAccessStatus.NotFound,
                "{0}", anchor.AnchorKey);
    }

    [Fact]
    public async Task TheGate_MapsValidatorRefusals_AndHandsOverTheSubjectFacts()
    {
        (await GateAsync(W.PLead, new CellAnchor(ShiftsM1, AnnotationAnchorKind.DateHeader, D, 5))).Status
            .Should().Be(AnnotationAccessStatus.Invalid, "header target ≠ 0");
        (await GateAsync(W.PLead, Person(ShiftsM1, W.Pat))).Status
            .Should().Be(AnnotationAccessStatus.Invalid, "not on the roster");
        var otherDesk = await GateAsync(W.PEmployee, Person(OverviewDesk1, W.Bob));
        otherDesk.Status.Should().Be(AnnotationAccessStatus.Forbidden, "an Overview subject of another desk (403)");
        otherDesk.Rejection.Should().Be(AnchorRejection.SubjectOtherDesk);

        var ok = await GateAsync(W.PLead, Person(ShiftsM1, W.Alice));
        ok.Status.Should().Be(AnnotationAccessStatus.Ok);
        ok.Rejection.Should().Be(AnchorRejection.None);
        ok.SubjectFacts.Should().Be(new SubjectFacts(W.Alice, W.Desk1, InRoster: true));
        ok.Context.Ref!.ScopeKey.Should().Be(ShiftsM1.ScopeKey);
    }

    // ---- FilterRecipientsAsync (LEG-04): each recipient's own CanRead --------------------------------------------------

    [Fact]
    public async Task FilterRecipients_KeepsOnlyActiveUsersWhoCanReadTheCellWithTheirOwnPermissions()
    {
        using var caller = _world.As(W.PLead);
        var recipients = await W.Authorizer(caller).FilterRecipientsAsync(Header(ShiftsM1), new[]
        {
            W.PEmployee, W.Alice, W.Bob, W.PEmployee, // duplicates collapse
            W.POtherMoleculeAdmin,                    // Molecule 2 only: cannot open Molecule 1's Shifts
            W.PP2Manager, W.Pat,                      // Project 2
            W.Ina,                                    // inactive
            W.Lead,                                   // FND-01 Lead: Molecule 1 desk
            9999, 0, -3                               // unknown / invalid ids
        });

        recipients.Should().BeEquivalentTo(new[] { W.PEmployee, W.Alice, W.Bob, W.Lead });
    }

    [Fact]
    public async Task FilterRecipients_UsesEachRecipientsHomeDesk_NotTheCallersActiveDesk()
    {
        // The caller (Mil) is switched to Desk3; Overview Desk3 is readable for them, but Desk1 users' home desk makes
        // Desk3 not theirs (Employees see Desk1 only), and Dan (home Desk3) can.
        using var caller = _world.As(W.PMil, switchedDesk: W.Desk3);
        var recipients = await W.Authorizer(caller).FilterRecipientsAsync(
            Header(CalendarRef.Overview(W.Desk3)), new[] { W.Dan, W.PEmployee, W.PMil });

        recipients.Should().BeEquivalentTo(new[] { W.Dan });
    }

    [Fact]
    public async Task FilterRecipients_OfAnEmptyListIsEmpty()
    {
        using var caller = _world.As(W.PLead);
        (await W.Authorizer(caller).FilterRecipientsAsync(Header(ShiftsM1), Array.Empty<int>())).Should().BeEmpty();
    }

    // ---- winning criterion: no unscoped HasGrantAsync for any annotation write -----------------------------------------

    [Fact]
    public void TheAuthorizer_NeverCallsTheUnscopedHasGrantAsync()
    {
        var root = RepoRoot();
        foreach (var file in new[] { "CalendarAnnotationAuthorizer.cs", "CalendarAnnotationPermissions.cs", "ICalendarAnnotationAuthorizer.cs" })
        {
            var source = File.ReadAllText(Path.Combine(root, "Services", "Annotations", file));
            Regex.IsMatch(source, @"\bHasGrantAsync\s*\(").Should().BeFalse("{0} must use scoped checks only", file);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("ShiftManager.csproj not found above the test output.");
    }
}
