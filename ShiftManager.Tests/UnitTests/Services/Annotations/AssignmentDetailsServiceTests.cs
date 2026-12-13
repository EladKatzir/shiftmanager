using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// EVT-04 (D14, D43; AC 22): the read-only details of ONE chip — a shift assignment, a chore or a duty — and the
/// assignment-specific note, resolved for the calendar level the chip sits on. The row-id invariant (05 §6): the
/// assignment must be DISPLAYED on the given level (the page's own predicates, through the same shared queries the
/// anchor validator uses), never merely exist; anything else is a plain "not found" that cannot be told from a missing
/// row.
///
/// <para>Real SQLite over <see cref="CalendarAnnotationWorld"/>: the request's context carries the tenant query
/// filters of the caller's desk, and every assignment/chore lives on ANOTHER desk of the molecule or on a legacy
/// stamp, so a missing <c>IgnoreQueryFilters()</c> shows up as a missing detail. The caller is the grant-less
/// <see cref="W.Employee"/> at Desk1 unless a test needs a particular scope.</para>
/// </summary>
public sealed class AssignmentDetailsServiceTests : IDisposable
{
    private readonly W _world = W.Create();

    public AssignmentDetailsServiceTests()
    {
        _world.Db.ChoreTypes.Add(new ChoreType
        {
            Id = 1, MoleculeId = W.Molecule1, Name = "Cleaning", DisplayName = "Cleaning", NameEn = "Cleaning",
            NameHe = "ניקיון", CreatedByUserId = W.Owner
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose() => _world.Dispose();

    // ---- harness ---------------------------------------------------------------------------------------------------

    private static AssignmentDetailsService Service(W.Caller caller) => new(
        caller.Db,
        W.Validator(caller.Db),
        caller.Tenant,
        ShiftTypeNames(),
        Localizer());

    private static ICompanyLocalizationService ShiftTypeNames()
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return names.Object;
    }

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer.Object;
    }

    private async Task<AssignmentDetailsResult> GetAsync(string scope, string type, int? id = null, int? user = null,
        DateOnly? date = null, int actor = W.Employee, int? switchedDesk = null)
    {
        using var caller = _world.As(actor, switchedDesk);
        var ctx = await W.Resolver(caller).ResolveAsync(scope, caller.UserId);
        ctx.CanView.Should().BeTrue("the harness only asks about scopes the actor can view: {0}", scope);
        return await Service(caller).GetAsync(type, id, user, date, ctx);
    }

    private async Task<AssignmentDetailsResult> GetUnviewableAsync(string type, int? id = null, int? user = null,
        DateOnly? date = null)
    {
        using var caller = _world.As(W.Employee);
        return await Service(caller).GetAsync(type, id, user, date, CalendarContext.NotFound);
    }

    private int ShiftOf(int userId, int shiftTypeId, DateOnly date) =>
        _world.Db.ShiftAssignments
            .Where(a => a.UserId == userId && a.ShiftInstance.ShiftTypeId == shiftTypeId
                && a.ShiftInstance.WorkDate == date)
            .Select(a => a.Id)
            .Single();

    /// <summary>One assignment with an optional note and trainee, on the desk of its assignee.</summary>
    private int Shift(int shiftTypeId, DateOnly date, int userId, string? note = null, int? traineeId = null,
        int? companyId = null, bool unassigned = false)
    {
        var desk = companyId ?? W.HomeDeskOf(userId);
        var instance = new ShiftInstance
        {
            CompanyId = desk, ShiftTypeId = shiftTypeId, WorkDate = date, Name = "EVT04", StaffingRequired = 1
        };
        _world.Db.ShiftInstances.Add(instance);
        _world.Db.SaveChanges();
        var assignment = new ShiftAssignment
        {
            ShiftInstanceId = instance.Id,
            CompanyId = desk,
            UserId = unassigned ? null : userId,
            TraineeUserId = traineeId,
            Note = note
        };
        _world.Db.ShiftAssignments.Add(assignment);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return assignment.Id;
    }

    private int Chore(int userId, DateOnly date, string title, string? notes = null, int? molecule = W.Molecule1,
        TimeOnly? start = null, TimeOnly? end = null, bool canceled = false, int? choreTypeId = null,
        int? companyId = null)
    {
        var chore = new Chore
        {
            CompanyId = companyId ?? W.HomeDeskOf(userId),
            MoleculeId = molecule,
            UserId = userId,
            Date = date,
            Title = title,
            Notes = notes,
            StartTime = start,
            EndTime = end,
            ChoreTypeId = choreTypeId,
            CreatedBy = W.Owner,
            CreatedAt = DateTime.UtcNow,
            CanceledAt = canceled ? DateTime.UtcNow : null
        };
        _world.Db.Chores.Add(chore);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return chore.Id;
    }

    private int Duty(int userId, DateOnly date, int type, string? notes = null, bool canceled = false)
    {
        var duty = new OnDuty
        {
            UserId = userId,
            Date = date,
            Type = (OnDutyType)type,
            Notes = notes,
            CreatedBy = W.Owner,
            CanceledAt = canceled ? DateTime.UtcNow : null
        };
        _world.Db.OnDuties.Add(duty);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return duty.Id;
    }

    private static void ShouldBeNotFound(AssignmentDetailsResult result)
    {
        result.Status.Should().Be(AssignmentDetailsStatus.NotFound);
        result.Items.Should().BeEmpty("a refused lookup returns nothing");
    }

    // ---- a shift assignment, by id ---------------------------------------------------------------------------------

    [Fact]
    public async Task Shift_ById_ReturnsTheNoteAsPlainText_AndEveryFactOfTheChip()
    {
        const string note = "<script>alert(1)</script> & \"q\" 'a'\nשורה שנייה";
        var id = Shift(W.AlhutMorning, W.D.AddDays(1), W.Bob, note, traineeId: W.Alice);

        var result = await GetAsync("shifts:1:1", "shift", id: id);

        result.Status.Should().Be(AssignmentDetailsStatus.Ok);
        var item = result.Items.Should().ContainSingle().Subject;
        item.Type.Should().Be("shift");
        item.Id.Should().Be(id);
        item.Title.Should().Be("FND_ALHUT_MORNING", "the shift type name resolved for the viewer's desk");
        item.TypeName.Should().BeNull();
        item.Date.Should().Be(W.D.AddDays(1));
        item.StartTime.Should().Be(new TimeOnly(7, 0));
        item.EndTime.Should().Be(new TimeOnly(15, 0));
        item.AssigneeName.Should().Be("User 21");
        item.TraineeName.Should().Be("User 20");
        item.Note.Should().Be(note, "the note travels as plain text, byte for byte: encoding is the page's job");
        item.Anchor.Should().Be(new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.ShiftSlot,
            W.D.AddDays(1), W.AlhutMorning));
    }

    [Fact]
    public async Task Shift_WithoutANote_HasANullNote_AndNoTrainee()
    {
        var id = ShiftOf(W.Bob, W.AlhutMorning, W.D);

        var item = (await GetAsync("shifts:1:1", "shift", id: id)).Items.Should().ContainSingle().Subject;

        item.Note.Should().BeNull();
        item.TraineeName.Should().BeNull();
    }

    [Theory]
    // calendar level and the tabs of the calendar
    [InlineData("shifts:1:1", W.Bob, W.AlhutMorning, true)]
    [InlineData("shifts:1:1", W.Frank, W.AlhutEvening, true)]
    [InlineData("shifts:1:1", W.Hana, W.HomePmAlhut, true)]
    [InlineData("shifts:1:1:tab1", W.Bob, W.AlhutMorning, true)]        // Geo shows AlhutMorning
    [InlineData("shifts:1:1:tab1", W.Hana, W.HomePmAlhut, true)]        // a HOME row is on every tab
    [InlineData("shifts:1:1:tab1", W.Frank, W.AlhutEvening, false)]     // AlhutEvening is not on Geo
    [InlineData("shifts:1:1:tab2", W.Frank, W.AlhutEvening, true)]      // Tacti: empty selection = everything
    [InlineData("shifts:1:1:tab3", W.Bob, W.AlhutMorning, false)]       // an inactive tab renders nothing
    // another calendar of the same molecule, another molecule, another Project
    [InlineData("shifts:1:2", W.Bob, W.AlhutMorning, false)]            // the Text calendar does not render Alhut rows
    [InlineData("shifts:2:1", W.Bob, W.AlhutMorning, false)]            // Molecule 2 does not render Molecule 1's rows
    // an Area-scoped shift type without a molecule is a row of the page, but its assignments are not read by it
    [InlineData("shifts:1:1", W.Gil, W.AreaShared, false)]
    public async Task Shift_ById_IsResolvedOnlyOnTheLevelThatDisplaysIt(string scope, int assignee, int shiftTypeId,
        bool displayed)
    {
        var id = ShiftOf(assignee, shiftTypeId, W.D);
        // Molecule 2's level is opened by the Owner (Project-wide ViewShifts); every other level by the grant-less
        // Employee at Desk1.
        var actor = scope.StartsWith("shifts:2:", StringComparison.Ordinal) ? W.Owner : W.Employee;

        var result = await GetAsync(scope, "shift", id: id, actor: actor);

        if (displayed)
            result.Items.Should().ContainSingle().Which.Id.Should().Be(id);
        else
            ShouldBeNotFound(result);
    }

    [Fact]
    public async Task Shift_OfMolecule2_IsResolvedOnMolecule2sCalendar()
    {
        _world.AddAssignment(W.M2Alhut, W.D, W.Desk3, W.Dan);
        var id = ShiftOf(W.Dan, W.M2Alhut, W.D);

        var result = await GetAsync("shifts:2:1", "shift", id: id, actor: W.Owner);

        result.Items.Should().ContainSingle().Which.AssigneeName.Should().Be("User 23");
    }

    [Fact]
    public async Task Shift_OfAnotherProject_IsNotFoundOnAProject1Calendar()
    {
        _world.AddAssignment(W.P2Shift, W.D, W.Desk4, W.Pat);
        var id = ShiftOf(W.Pat, W.P2Shift, W.D);

        ShouldBeNotFound(await GetAsync("shifts:1:1", "shift", id: id));
        ShouldBeNotFound(await GetAsync("shifts:1:1", "shift", id: id, actor: W.Owner));
    }

    [Fact]
    public async Task Shift_AnUnassignedSlot_IsNotFound()
    {
        var id = Shift(W.AlhutMorning, W.D, W.Alice, "a note", unassigned: true);

        ShouldBeNotFound(await GetAsync("shifts:1:1", "shift", id: id));
    }

    [Fact]
    public async Task Shift_ThatDoesNotExist_IsNotFound()
    {
        ShouldBeNotFound(await GetAsync("shifts:1:1", "shift", id: 99999));
    }

    [Fact]
    public async Task Shift_ById_IsNotFoundOnTheChoresAndOnDutyCalendars()
    {
        // A shift chip never sits on a Chores or On-Duty row by id: those calendars show shifts only as overlays.
        var id = ShiftOf(W.Bob, W.AlhutMorning, W.D);

        ShouldBeNotFound(await GetAsync("chores:1", "shift", id: id));
        ShouldBeNotFound(await GetAsync("onduty:1", "shift", id: id));
        ShouldBeNotFound(await GetAsync("overview:1", "shift", id: id));
    }

    // ---- a shift assignment, by (user, date): overlay chips --------------------------------------------------------

    [Fact]
    public async Task Shift_ByUserAndDate_OnTheShiftsCalendar_ReturnsThePersonsAssignmentsOfTheDay()
    {
        var evening = Shift(W.AlhutEvening, W.D, W.Bob, "late");

        var result = await GetAsync("shifts:1:1", "shift", user: W.Bob, date: W.D);

        result.Items.Select(i => i.Id).Should().Equal(
            ShiftOf(W.Bob, W.AlhutMorning, W.D), evening); // ordered by start time: 07:00, 15:00
        result.Items[1].Note.Should().Be("late");
        result.Items.Should().OnlyContain(i => i.Anchor.Kind == AnnotationAnchorKind.PersonDay
            && i.Anchor.TargetId == W.Bob && i.Anchor.Date == W.D);
    }

    [Fact]
    public async Task Shift_ByUserAndDate_OnATab_FollowsTheTabsRosterAndRows()
    {
        // Bob lives on Desk2 (not a Geo desk) but has AlhutMorning, a Geo row: a cross-over row of the tab.
        (await GetAsync("shifts:1:1:tab1", "shift", user: W.Bob, date: W.D)).Items.Should().ContainSingle();
        // Frank's AlhutEvening is not a Geo row and Desk2 is not a Geo desk: not on the Geo roster at all.
        ShouldBeNotFound(await GetAsync("shifts:1:1:tab1", "shift", user: W.Frank, date: W.D));
        // ...but on the calendar level he is on the roster with his row.
        (await GetAsync("shifts:1:1", "shift", user: W.Frank, date: W.D)).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Shift_ByUserAndDate_ForSomeoneOffTheRoster_IsNotFound()
    {
        _world.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Carol); // Carol is a Text person
        _world.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Gus);   // a group user
        _world.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Ina);   // inactive

        ShouldBeNotFound(await GetAsync("shifts:1:1", "shift", user: W.Carol, date: W.D));
        ShouldBeNotFound(await GetAsync("shifts:1:1", "shift", user: W.Gus, date: W.D));
        ShouldBeNotFound(await GetAsync("shifts:1:1", "shift", user: W.Ina, date: W.D));
    }

    [Fact]
    public async Task Shift_ByUserAndDate_OnTheChoresCalendar_IsAMoleculeCommitmentOrAHomeRow()
    {
        _world.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Alice);   // a commitment of the molecule
        _world.AddAssignment(W.AreaShared, W.D, W.Desk1, W.Alice);     // the molecule's area overlay counts
        _world.AddAssignment(W.M2Alhut, W.D, W.Desk1, W.Alice);        // another molecule's shift: not a badge here

        var result = await GetAsync("chores:1", "shift", user: W.Alice, date: W.D);

        result.Items.Select(i => i.Title).Should().Equal("FND_ALHUT_MORNING", "FND_AREA_SHARED");
        result.Items.Should().OnlyContain(i => i.Anchor.Calendar.Kind == AnnotationCalendarKind.Chores
            && i.Anchor.Kind == AnnotationAnchorKind.PersonDay && i.Anchor.TargetId == W.Alice);

        // A HOME row of a roster person is shown by the Chores page as its own chip.
        (await GetAsync("chores:1", "shift", user: W.Hana, date: W.D)).Items
            .Should().ContainSingle().Which.Title.Should().Be(ShiftType.KEY_HOME_PM);
    }

    [Fact]
    public async Task Shift_ByUserAndDate_OnTheChoresCalendar_ShowsAHomeRowWhateverItsMolecule()
    {
        // The Chores page lists every HOME-keyed assignment of its roster (LoadHomeShiftsAsync), not only those of
        // the molecule's own shift types.
        _world.AddAssignment(W.TechHome, W.D, W.Desk1, W.Alice);

        (await GetAsync("chores:1", "shift", user: W.Alice, date: W.D)).Items
            .Should().ContainSingle().Which.Title.Should().Be(ShiftType.KEY_HOME);
    }

    [Fact]
    public async Task Shift_ByUserAndDate_OnTheChoresCalendar_IsNotFoundOffTheChoresRoster()
    {
        _world.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Noa);   // DoesChores = false, no category
        _world.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Mila);  // a Mil account
        _world.AddAssignment(W.AlhutMorning, W.D, W.Desk3, W.Dan);   // Molecule 2's person

        ShouldBeNotFound(await GetAsync("chores:1", "shift", user: W.Noa, date: W.D));
        ShouldBeNotFound(await GetAsync("chores:1", "shift", user: W.Mila, date: W.D));
        ShouldBeNotFound(await GetAsync("chores:1", "shift", user: W.Dan, date: W.D));
    }

    [Fact]
    public async Task Shift_ByUserAndDate_IsNotFoundOnTheOnDutyCalendar()
    {
        ShouldBeNotFound(await GetAsync("onduty:1", "shift", user: W.Bob, date: W.D));
    }

    // ---- a chore -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Chore_ById_OnTheChoresCalendar_ReturnsTheNotesAsPlainText()
    {
        const string notes = "<b>bring</b> the keys & \"mop\"\nline 2";
        var id = Chore(W.Alice, W.D, "Mop the floor", notes, start: new TimeOnly(9, 0), end: new TimeOnly(10, 30),
            choreTypeId: 1);

        var result = await GetAsync("chores:1", "chore", id: id);

        result.Status.Should().Be(AssignmentDetailsStatus.Ok);
        var item = result.Items.Should().ContainSingle().Subject;
        item.Type.Should().Be("chore");
        item.Id.Should().Be(id);
        item.Title.Should().Be("Mop the floor");
        item.TypeName.Should().Be("Cleaning");
        item.Date.Should().Be(W.D);
        item.StartTime.Should().Be(new TimeOnly(9, 0));
        item.EndTime.Should().Be(new TimeOnly(10, 30));
        item.AssigneeName.Should().Be("User 20");
        item.TraineeName.Should().BeNull();
        item.Note.Should().Be(notes);
        item.Anchor.Should().Be(new CellAnchor(CalendarRef.Chores(1), AnnotationAnchorKind.PersonDay, W.D, W.Alice));
    }

    [Fact]
    public async Task Chore_OnAnotherDesksPerson_IsResolvedThroughTheMolecule_NotTheViewersDesk()
    {
        // Bob is on Desk2; the viewer is on Desk1 and the chore carries Desk2's stamp.
        var id = Chore(W.Bob, W.D, "Desk2 chore", "n");

        (await GetAsync("chores:1", "chore", id: id)).Items.Should().ContainSingle().Which.AssigneeName.Should().Be("User 21");
    }

    [Fact]
    public async Task Chore_WithoutAnEndTimeOrType_HasNullTimesAndNoTypeName()
    {
        var id = Chore(W.Alice, W.D, "No times");

        var item = (await GetAsync("chores:1", "chore", id: id)).Items.Should().ContainSingle().Subject;

        item.StartTime.Should().BeNull();
        item.EndTime.Should().BeNull();
        item.TypeName.Should().BeNull();
        item.Note.Should().BeNull();
    }

    [Fact]
    public async Task Chore_TypeName_FollowsTheViewersLanguage()
    {
        var id = Chore(W.Alice, W.D, "Mop", choreTypeId: 1);
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("he-IL");
            (await GetAsync("chores:1", "chore", id: id)).Items.Single().TypeName.Should().Be("ניקיון");

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            (await GetAsync("chores:1", "chore", id: id)).Items.Single().TypeName.Should().Be("Cleaning");
        }
        finally
        {
            CultureInfo.CurrentUICulture = saved;
        }
    }

    [Fact]
    public async Task Chore_ById_IsNotFound_WhenCanceled_OfAnotherMolecule_OrAnotherProject()
    {
        var canceled = Chore(W.Alice, W.D, "canceled", "x", canceled: true);
        var otherMolecule = Chore(W.Dan, W.D, "m2", "x", molecule: W.Molecule2);
        var legacyNoMolecule = Chore(W.Alice, W.D, "legacy", "x", molecule: null);
        var otherProject = Chore(W.Pat, W.D, "p2", "x", molecule: W.Molecule4);

        ShouldBeNotFound(await GetAsync("chores:1", "chore", id: canceled));
        ShouldBeNotFound(await GetAsync("chores:1", "chore", id: otherMolecule));
        ShouldBeNotFound(await GetAsync("chores:1", "chore", id: legacyNoMolecule)); // the Chores page does not list it
        ShouldBeNotFound(await GetAsync("chores:1", "chore", id: otherProject));
        ShouldBeNotFound(await GetAsync("chores:1", "chore", id: 99999));
    }

    [Fact]
    public async Task Chore_ById_IsNotFoundOnTheShiftsAndOnDutyCalendars()
    {
        // On Shifts a chore is only an overlay chip (no id); a chip id must not open a chore there.
        var id = Chore(W.Alice, W.D, "Mop", "x");

        ShouldBeNotFound(await GetAsync("shifts:1:1", "chore", id: id));
        ShouldBeNotFound(await GetAsync("onduty:1", "chore", id: id));
    }

    [Fact]
    public async Task Chore_ByUserAndDate_OnTheShiftsCalendar_ListsTheRowPersonsChoresOfTheDay_InTimeOrder()
    {
        var late = Chore(W.Alice, W.D, "Late", "second", start: new TimeOnly(14, 0));
        var early = Chore(W.Alice, W.D, "Early", "first", start: new TimeOnly(8, 0));
        Chore(W.Alice, W.D, "Canceled", "x", canceled: true);
        Chore(W.Alice, W.D, "Other molecule", "x", molecule: W.Molecule2);
        Chore(W.Alice, W.D.AddDays(1), "Other day", "x");
        Chore(W.Bob, W.D, "Other person", "x");
        var legacy = Chore(W.Alice, W.D, "Legacy", "x", molecule: null); // a legacy chore of the molecule's desk

        var result = await GetAsync("shifts:1:1", "chore", user: W.Alice, date: W.D);

        result.Status.Should().Be(AssignmentDetailsStatus.Ok);
        // by start time, a chore without one last
        result.Items.Select(i => i.Id).Should().Equal(early, late, legacy);
        result.Items.Should().OnlyContain(i => i.Type == "chore" && i.Anchor.Kind == AnnotationAnchorKind.PersonDay
            && i.Anchor.TargetId == W.Alice && i.Anchor.Calendar.Kind == AnnotationCalendarKind.Shifts);
    }

    [Fact]
    public async Task Chore_ByUserAndDate_ForSomeoneOffTheShiftsRoster_IsNotFound()
    {
        Chore(W.Carol, W.D, "Text person", "x");
        Chore(W.Gus, W.D, "Group user", "x");
        Chore(W.Ina, W.D, "Inactive", "x");

        ShouldBeNotFound(await GetAsync("shifts:1:1", "chore", user: W.Carol, date: W.D));
        ShouldBeNotFound(await GetAsync("shifts:1:1", "chore", user: W.Gus, date: W.D));
        ShouldBeNotFound(await GetAsync("shifts:1:1", "chore", user: W.Ina, date: W.D));
    }

    [Fact]
    public async Task Chore_ByUserAndDate_OnATab_FollowsTheTabsRoster()
    {
        Chore(W.Alice, W.D, "Desk1", "x");  // Geo's desk
        Chore(W.Bob, W.D, "Cross-over", "x"); // Desk2 with an AlhutMorning shift on D: a cross-over row of Geo
        Chore(W.Eve, W.D, "Far away", "x");   // Desk2, her only Geo shift is 40 days away: outside the window

        (await GetAsync("shifts:1:1:tab1", "chore", user: W.Alice, date: W.D)).Items.Should().ContainSingle();
        (await GetAsync("shifts:1:1:tab1", "chore", user: W.Bob, date: W.D)).Items.Should().ContainSingle();
        ShouldBeNotFound(await GetAsync("shifts:1:1:tab1", "chore", user: W.Eve, date: W.D));
        (await GetAsync("shifts:1:1", "chore", user: W.Eve, date: W.D)).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Chore_ByUserAndDate_IsNotFoundOnTheChoresAndOnDutyCalendars()
    {
        // A chore chip on the Chores calendar has its own id; the (user, date) form is for overlays only.
        Chore(W.Alice, W.D, "Mop", "x");

        ShouldBeNotFound(await GetAsync("chores:1", "chore", user: W.Alice, date: W.D));
        ShouldBeNotFound(await GetAsync("onduty:1", "chore", user: W.Alice, date: W.D));
    }

    // ---- a duty ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Duty_ById_OnTheOnDutyCalendar_ReturnsTheNotesAsPlainText()
    {
        const string notes = "<i>radio</i> & phone\n\"quoted\"";
        var id = Duty(W.Alice, W.D, 0, notes);

        var result = await GetAsync("onduty:1", "duty", id: id);

        result.Status.Should().Be(AssignmentDetailsStatus.Ok);
        var item = result.Items.Should().ContainSingle().Subject;
        item.Type.Should().Be("duty");
        item.Id.Should().Be(id);
        item.Title.Should().Be("Hakam");
        item.Date.Should().Be(W.D);
        item.StartTime.Should().BeNull();
        item.EndTime.Should().BeNull();
        item.AssigneeName.Should().Be("User 20");
        item.Note.Should().Be(notes);
        item.Anchor.Should().Be(new CellAnchor(CalendarRef.OnDuty(1), AnnotationAnchorKind.DutySlot, W.D, 0));
    }

    [Theory]
    [InlineData(1, "en-US", "Lead")]
    [InlineData(5, "en-US", "Katzin")]
    [InlineData(5, "he-IL", "קצין")]
    public async Task Duty_ById_NamesTheBuiltInAndCustomTypes(int type, string culture, string expectedName)
    {
        var id = Duty(W.Alice, W.D, type, "n");
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

            var item = (await GetAsync("onduty:1", "duty", id: id)).Items.Should().ContainSingle().Subject;

            item.Title.Should().Be(expectedName);
            item.Anchor.TargetId.Should().Be(type);
        }
        finally
        {
            CultureInfo.CurrentUICulture = saved;
        }
    }

    [Fact]
    public async Task Duty_ById_IsNotFound_WhenCanceled_OfAnotherAreaOrProject_OrOfARetiredType()
    {
        var canceled = Duty(W.Alice, W.D, 0, "x", canceled: true);
        var retiredType = Duty(W.Alice, W.D, 6, "x");
        var unknownType = Duty(W.Alice, W.D, 42, "x");
        var otherArea = Duty(W.OnCallEditor, W.D, 0, "x");  // Desk7: Molecule 7, Area 2
        var otherProject = Duty(W.Pat, W.D, 0, "x");        // Desk4: Project 2

        ShouldBeNotFound(await GetAsync("onduty:1", "duty", id: canceled));
        ShouldBeNotFound(await GetAsync("onduty:1", "duty", id: retiredType));
        ShouldBeNotFound(await GetAsync("onduty:1", "duty", id: unknownType));
        ShouldBeNotFound(await GetAsync("onduty:1", "duty", id: otherArea));
        ShouldBeNotFound(await GetAsync("onduty:1", "duty", id: otherProject));
        ShouldBeNotFound(await GetAsync("onduty:1", "duty", id: 99999));
        // The area that does own the duty shows it.
        (await GetAsync("onduty:2", "duty", id: otherArea, actor: W.OnCallEditor)).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Duty_ById_IsNotFoundOnTheShiftsAndChoresCalendars()
    {
        var id = Duty(W.Alice, W.D, 0, "x");

        ShouldBeNotFound(await GetAsync("shifts:1:1", "duty", id: id));
        ShouldBeNotFound(await GetAsync("chores:1", "duty", id: id));
        ShouldBeNotFound(await GetAsync("overview:1", "duty", id: id));
    }

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("chores:1")]
    public async Task Duty_ByUserAndDate_ListsTheRowPersonsDutiesOfTheDay_AsOverlays(string scope)
    {
        var hakam = Duty(W.Alice, W.D, 0, "notes <1>");
        Duty(W.Alice, W.D, 0, "canceled", canceled: true);
        Duty(W.Alice, W.D.AddDays(1), 0, "other day");
        Duty(W.Bob, W.D, 0, "other person");

        var result = await GetAsync(scope, "duty", user: W.Alice, date: W.D);

        var item = result.Items.Should().ContainSingle().Subject;
        item.Id.Should().Be(hakam);
        item.Title.Should().Be("Hakam");
        item.Note.Should().Be("notes <1>");
        item.Anchor.Kind.Should().Be(AnnotationAnchorKind.PersonDay);
        item.Anchor.TargetId.Should().Be(W.Alice);
    }

    [Fact]
    public async Task Duty_ByUserAndDate_IsNotFound_OffTheRoster_AndOnTheOnDutyCalendar()
    {
        Duty(W.Carol, W.D, 0, "x");  // off the Alhut Shifts roster
        Duty(W.Noa, W.D, 0, "x");    // off the Chores roster
        Duty(W.Alice, W.D, 0, "x");

        ShouldBeNotFound(await GetAsync("shifts:1:1", "duty", user: W.Carol, date: W.D));
        ShouldBeNotFound(await GetAsync("chores:1", "duty", user: W.Noa, date: W.D));
        ShouldBeNotFound(await GetAsync("onduty:1", "duty", user: W.Alice, date: W.D));
    }

    // ---- the Overview, the request's shape ---------------------------------------------------------------------------

    [Theory]
    [InlineData("shift")]
    [InlineData("chore")]
    [InlineData("duty")]
    public async Task OnTheOverview_AnIdIsNotFound_AndTheCellOfAPersonOfTheDeskAnswers(string type)
    {
        // OV-01 (was: every Overview lookup is NotFound until OV-01): an Overview chip has no id of its own, so an id is
        // never answered; the cell (person, day) of a person of the active desk is. The rest of the Overview rules are
        // in OverviewAnnotationTests. Team chips stay TM-01's.
        var id = Shift(W.AlhutMorning, W.D, W.Alice, "n");
        Chore(W.Alice, W.D, "c", "n");
        Duty(W.Alice, W.D, 0, "n");

        ShouldBeNotFound(await GetAsync("overview:1", type, id: id));
        var byCell = await GetAsync("overview:1", type, user: W.Alice, date: W.D);
        byCell.Status.Should().Be(AssignmentDetailsStatus.Ok);
        byCell.Items.Should().ContainSingle().Which.Note.Should().BeNull("fix round 1: an Overview answer never carries the note");
    }

    [Theory]
    [InlineData("shift")]
    [InlineData("chore")]
    [InlineData("duty")]
    public async Task OnTheOverview_TheAnswerHidesTheSourceRowId(string type)
    {
        // OV-01 fix round 2 (N-1): the Overview chip draws no id (Id = 0, no data-details-id), so the answer must not
        // reveal the key of the source row (a chore stamped by another molecule, a shift of another calendar).
        Shift(W.AlhutMorning, W.D, W.Alice, "n");
        Chore(W.Alice, W.D, "c", "n");
        Duty(W.Alice, W.D, 0, "n");

        var byCell = await GetAsync("overview:1", type, user: W.Alice, date: W.D);
        byCell.Status.Should().Be(AssignmentDetailsStatus.Ok);
        byCell.Items.Should().NotBeEmpty().And.OnlyContain(i => i.Id == 0, "the source row's key is not the chip's to know");
    }

    [Theory]
    [InlineData("shift")]
    [InlineData("chore")]
    [InlineData("duty")]
    public async Task ANotViewableCalendar_IsNotFound_ForEveryTypeAndSelector(string type)
    {
        ShouldBeNotFound(await GetUnviewableAsync(type, id: 1));
        ShouldBeNotFound(await GetUnviewableAsync(type, user: W.Alice, date: W.D));
    }

    [Theory]
    [InlineData("", 1, null, false)]
    [InlineData("SHIFT", 1, null, false)]
    [InlineData("shifts", 1, null, false)]
    [InlineData("note", 1, null, false)]
    [InlineData("shift", null, null, false)]    // neither an id nor (user, date)
    [InlineData("shift", 1, 20, true)]          // both
    [InlineData("shift", 0, null, false)]
    [InlineData("shift", -1, null, false)]
    [InlineData("shift", null, 20, false)]      // a user without a date
    [InlineData("shift", null, 0, true)]        // a non-positive user
    [InlineData("shift", null, -4, true)]
    public async Task AMalformedRequest_IsBadRequest(string type, int? id, int? user, bool withDate)
    {
        using var caller = _world.As(W.Employee);
        var ctx = await W.Resolver(caller).ResolveAsync("shifts:1:1", caller.UserId);

        var result = await Service(caller).GetAsync(type, id, user, withDate ? W.D : null, ctx);

        result.Status.Should().Be(AssignmentDetailsStatus.BadRequest);
        result.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ADateWithoutAUser_IsBadRequest()
    {
        using var caller = _world.As(W.Employee);
        var ctx = await W.Resolver(caller).ResolveAsync("shifts:1:1", caller.UserId);

        var result = await Service(caller).GetAsync("chore", null, null, W.D, ctx);

        result.Status.Should().Be(AssignmentDetailsStatus.BadRequest);
    }

    [Fact]
    public async Task ANullContext_Throws()
    {
        using var caller = _world.As(W.Employee);

        var act = () => Service(caller).GetAsync("shift", 1, null, null, null!);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}
