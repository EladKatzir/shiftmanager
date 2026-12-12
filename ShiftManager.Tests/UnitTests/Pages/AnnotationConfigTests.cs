using System.Security.Claims;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.ViewComponents;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-01: the page configuration of the three-mode selector (05 §9 <c>AnnotationConfig</c>, its mode part:
/// <see cref="AnnotationConfig"/>), built by <see cref="ICalendarModeConfigBuilder"/> for each calendar page.
/// <list type="bullet">
/// <item>Free Text is offered iff the caller has at least one writable anchor — decided by the FND-04 authorizer
/// (the same pure rules as the endpoints), never by a page boolean;</item>
/// <item>Quick Entry is offered where today's toggle would render, and <c>CanAssign</c> is exactly today's
/// <c>data-can-assign</c> (the device half — a fine pointer — is the client's);</item>
/// <item>the stored mode (FND-06) is rendered as it is, never rewritten by availability;</item>
/// <item><c>DraftSessionId</c> only for the owner of an active draft of the same calendar;</item>
/// <item>with the switch off nothing is built, so the page renders exactly as before.</item>
/// </list>
/// Real SQLite, two Projects (<see cref="CalendarAnnotationWorld"/>), personas with the grants of the REAL role
/// templates, the real resolver, authorizer, validator and preference store.
/// </summary>
public sealed class AnnotationConfigTests : IAsyncLifetime
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public Task InitializeAsync() => _world.SeedPersonasAsync();

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    // ---- harness ------------------------------------------------------------------------------------------------

    private static Mock<IAnnotationFeature> Switch(bool on)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(on);
        return feature;
    }

    private static CalendarModeConfigBuilder Builder(W.Caller caller, bool switchOn = true) =>
        new(Switch(switchOn).Object, W.Resolver(caller), W.Authorizer(caller), W.Validator(caller.Db),
            new CalendarModePreferenceService(caller.Db, new W.FixedTime(W.D)), caller.Db, new W.FixedTime(W.D));

    private async Task<AnnotationConfig?> ShiftsAsync(int userId, int moleculeId = W.Molecule1, int? jobTypeId = W.Alhut,
        int? tabId = null, bool quickEntry = true, bool canAssign = false, int? draftId = null, bool switchOn = true)
    {
        using var caller = _world.As(userId);
        return await Builder(caller, switchOn).ForShiftsAsync(caller.Http.User, moleculeId, jobTypeId, tabId, quickEntry,
            canAssign, draftId);
    }

    private async Task<AnnotationConfig?> ChoresAsync(int userId, int? moleculeId = W.Molecule1, bool quickEntry = true,
        bool canAssign = false, int? draftId = null, bool switchOn = true)
    {
        using var caller = _world.As(userId);
        return await Builder(caller, switchOn).ForChoresAsync(caller.Http.User, moleculeId, quickEntry, canAssign, draftId);
    }

    private async Task<AnnotationConfig?> OnDutyAsync(int userId, int? areaId = W.Area1, bool quickEntry = true,
        bool canAssign = false, int? draftId = null, bool switchOn = true)
    {
        using var caller = _world.As(userId);
        return await Builder(caller, switchOn).ForOnDutyAsync(caller.Http.User, areaId, quickEntry, canAssign, draftId);
    }

    private async Task<AnnotationConfig?> OverviewAsync(int userId, int deskId = W.Desk1, bool quickEntry = true,
        bool switchOn = true)
    {
        using var caller = _world.As(userId);
        return await Builder(caller, switchOn).ForOverviewAsync(caller.Http.User, deskId, quickEntry);
    }

    private async Task<AnnotationConfig?> TeamAsync(int userId, int? deskId = W.Desk1, bool quickEntry = true,
        bool switchOn = true)
    {
        using var caller = _world.As(userId);
        return await Builder(caller, switchOn).ForTeamAsync(caller.Http.User, deskId, quickEntry);
    }

    private async Task<AnnotationConfig?> ForAsync(string calendar, int userId, bool quickEntry = true,
        bool canAssign = false) => calendar switch
        {
            "shifts" => await ShiftsAsync(userId, quickEntry: quickEntry, canAssign: canAssign),
            "chores" => await ChoresAsync(userId, quickEntry: quickEntry, canAssign: canAssign),
            "onduty" => await OnDutyAsync(userId, quickEntry: quickEntry, canAssign: canAssign),
            "overview" => await OverviewAsync(userId, quickEntry: quickEntry),
            "team" => await TeamAsync(userId, quickEntry: quickEntry),
            _ => throw new ArgumentOutOfRangeException(nameof(calendar), calendar, null)
        };

    private async Task StoreAsync(int userId, string key, CalendarInteractionMode mode)
    {
        using var caller = _world.As(userId);
        await new CalendarModePreferenceService(caller.Db, new W.FixedTime(W.D)).SetAsync(userId, key, mode);
    }

    private static readonly int[] ShiftsM1AlhutSlots =
    {
        W.AlhutMorning, W.AlhutEvening, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaAlhut,
        W.AreaShared
    };

    /// <summary>The oracle: does the FND-04 write gate (resolver → permissions → validator) plus the pure Free Text
    /// rule allow at least one anchor of the calendar for <paramref name="userId"/> — the header, every shift slot of
    /// the M1/Alhut calendar, both built-in duty slots, or the caller's own person-day?</summary>
    private async Task<bool> AuthorizerAllowsSomeFreeTextAsync(int userId, CalendarRef calendar)
    {
        var anchors = new List<CellAnchor> { new(calendar, AnnotationAnchorKind.DateHeader, W.D, 0) };
        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
                anchors.AddRange(ShiftsM1AlhutSlots.Select(s => new CellAnchor(calendar, AnnotationAnchorKind.ShiftSlot, W.D, s)));
                anchors.Add(new CellAnchor(calendar, AnnotationAnchorKind.PersonDay, W.D, userId));
                break;
            case AnnotationCalendarKind.Chores:
            case AnnotationCalendarKind.Overview:
                anchors.Add(new CellAnchor(calendar, AnnotationAnchorKind.PersonDay, W.D, userId));
                break;
            case AnnotationCalendarKind.OnDuty:
                anchors.Add(new CellAnchor(calendar, AnnotationAnchorKind.DutySlot, W.D, 0));
                anchors.Add(new CellAnchor(calendar, AnnotationAnchorKind.DutySlot, W.D, 1));
                break;
        }

        foreach (var anchor in anchors)
        {
            using var caller = _world.As(userId);
            var gate = await W.Authorizer(caller).AuthorizeWriteAsync(anchor, userId);
            if (gate.Status == AnnotationAccessStatus.Ok && gate.Permissions.CanWriteFreeText(anchor, gate.SubjectFacts))
                return true;
        }
        return false;
    }

    private static CalendarRef RefOf(string calendar) => calendar switch
    {
        "shifts" => CalendarRef.Shifts(W.Molecule1, W.Alhut),
        "chores" => CalendarRef.Chores(W.Molecule1),
        "onduty" => CalendarRef.OnDuty(W.Area1),
        "overview" => CalendarRef.Overview(W.Desk1),
        _ => throw new ArgumentOutOfRangeException(nameof(calendar), calendar, null)
    };

    // ---- switch -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts")]
    [InlineData("chores")]
    [InlineData("onduty")]
    [InlineData("overview")]
    [InlineData("team")]
    public async Task WhileTheSwitchIsOff_NoConfigIsBuilt_SoThePageKeepsTodaysToggle(string calendar)
    {
        var config = calendar switch
        {
            "shifts" => await ShiftsAsync(W.PLead, switchOn: false),
            "chores" => await ChoresAsync(W.PLead, switchOn: false),
            "onduty" => await OnDutyAsync(W.PLead, switchOn: false),
            "overview" => await OverviewAsync(W.PLead, switchOn: false),
            _ => await TeamAsync(W.PLead, switchOn: false)
        };

        config.Should().BeNull("with FF_CALENDAR_ANNOTATIONS off the selector, its assets and the html flag do not exist");
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_NothingIsRead_OrStored()
    {
        await StoreAsync(W.PLead, "shifts:1:1", CalendarInteractionMode.FreeText);
        var before = await _world.Db.UserCalendarModePreferences.AsNoTracking().ToListAsync();

        (await ShiftsAsync(W.PLead, switchOn: false)).Should().BeNull();

        var after = await _world.Db.UserCalendarModePreferences.AsNoTracking().ToListAsync();
        after.Should().BeEquivalentTo(before, "a rollback keeps every stored mode exactly as it was");
    }

    [Fact]
    public async Task WithoutAUsableUserIdClaim_NoConfigIsBuilt()
    {
        using var caller = _world.As(W.PLead);
        var builder = Builder(caller);
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        var nonNumeric = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "abc") }, "t"));
        var zero = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "0") }, "t"));

        foreach (var principal in new[] { anonymous, nonNumeric, zero })
        {
            (await builder.ForShiftsAsync(principal, W.Molecule1, W.Alhut, null, true, true, null)).Should().BeNull();
            (await builder.ForTeamAsync(principal, W.Desk1, true)).Should().BeNull();
        }
    }

    // ---- availability follows the authorizer --------------------------------------------------------------------

    [Theory]
    // persona,            calendar,   expected — and the authorizer oracle must agree with every row
    [InlineData(W.PEmployee,   "shifts",   true)]   // own person-day (on the Alhut roster)
    [InlineData(W.PLead,       "shifts",   true)]   // assigner: header and slots
    [InlineData(W.PGroupUser,  "shifts",   false)]  // a GroupUser is on no roster and assigns nothing
    [InlineData(W.PTrainee,    "shifts",   true)]   // R102: own person-day only
    [InlineData(W.PEmployee,   "chores",   true)]   // own person-day
    [InlineData(W.PAssigner,   "chores",   true)]   // AssignChores: header
    [InlineData(W.PGroupUser,  "chores",   false)]
    [InlineData(W.PMil,        "chores",   false)]  // a Mil account is not on the Chores roster
    [InlineData(W.PEmployee,   "onduty",   true)]   // desk-scoped on-call editor of the area
    [InlineData(W.PTrainee,    "onduty",   false)]  // R102 / PDR-14: never on duty slots or headers
    [InlineData(W.PGroupUser,  "overview", true)]   // D21: WriteOverviewNotes holder of the desk (header)
    [InlineData(W.PTrainee,    "overview", true)]   // own person-day in the desk
    [InlineData(W.POwner,      "overview", true)]
    public async Task FreeTextAvailability_IsTheAuthorizersAnswer(int userId, string calendar, bool expected)
    {
        var oracle = await AuthorizerAllowsSomeFreeTextAsync(userId, RefOf(calendar));
        oracle.Should().Be(expected, "the table above restates the FND-04 matrix (CalendarAnnotationAuthorizerTests)");

        var config = await ForAsync(calendar, userId);

        config.Should().NotBeNull();
        config!.FreeTextModeAvailable.Should().Be(oracle,
            "Free Text is offered iff the caller has at least one writable anchor, as the authorizer decides it");
    }

    [Theory]
    [InlineData("shifts")]
    [InlineData("chores")]
    [InlineData("onduty")]
    [InlineData("overview")]
    public async Task WithoutTheNotePermission_FreeTextIsNotOffered_EvenToAnAssigner(string calendar)
    {
        // R101: N gates every annotation write — revoking WriteOverviewNotes makes a person read-only.
        _world.RevokeAll(W.PLead, "WriteOverviewNotes");
        _world.RevokeAll(W.PBRDirector, "WriteOverviewNotes");

        (await ForAsync(calendar, W.PLead))!.FreeTextModeAvailable.Should().BeFalse();
        (await ForAsync(calendar, W.PBRDirector))!.FreeTextModeAvailable.Should().BeFalse();
        (await AuthorizerAllowsSomeFreeTextAsync(W.PLead, RefOf(calendar))).Should().BeFalse();
    }

    [Fact]
    public async Task ATabLevel_CarriesItsScopeCalendarKeyAndTab()
    {
        var config = await ShiftsAsync(W.PLead, tabId: W.TabGeo);

        config!.ScopeKey.Should().Be("shifts:1:1:tab1");
        config.CalendarKey.Should().Be("shifts:1:1");
        config.TabId.Should().Be(W.TabGeo);
        config.FreeTextModeAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task AnInactiveTab_IsReadOnly_SoFreeTextIsNotOffered()
    {
        // PDR-12: an inactive tab's rows stay readable, writes are refused.
        var config = await ShiftsAsync(W.PLead, tabId: W.TabOldInactive);

        config!.FreeTextModeAvailable.Should().BeFalse();
        config.ScopeKey.Should().Be("shifts:1:1:tab3");
        config.CalendarKey.Should().Be("shifts:1:1");
    }

    [Fact]
    public async Task TheTechCalendar_HasNoJobType()
    {
        var config = await ShiftsAsync(W.PTechAdmin, moleculeId: W.Molecule6Tech, jobTypeId: null);

        config!.ScopeKey.Should().Be("shifts:6:tech");
        config.CalendarKey.Should().Be("shifts:6:tech");
        config.FreeTextModeAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task ACalendarTheCallerCannotView_HasNoScope_NoFreeText_AndReadsNoStoredMode()
    {
        // Project 2's calendar for a Project 1 manager: the resolver says 404, so nothing can be stored for it
        // either (the Mode endpoint would answer 404) — the selector works on this page only.
        await StoreAsync(W.PLead, "shifts:1:1", CalendarInteractionMode.QuickEntry);

        var config = await ShiftsAsync(W.PLead, moleculeId: W.Molecule4, jobTypeId: W.P2Job);

        config!.ScopeKey.Should().BeEmpty();
        config.CalendarKey.Should().BeEmpty();
        config.TabId.Should().BeNull();
        config.FreeTextModeAvailable.Should().BeFalse();
        config.Mode.Should().Be(CalendarInteractionMode.Regular);
        config.DraftSessionId.Should().BeNull();
    }

    [Fact]
    public async Task OnCallWithoutAnArea_HasNoAnnotationCalendar()
    {
        // "All areas" names no annotation calendar (05 §3: no area → annotations disabled).
        var config = await OnDutyAsync(W.PLead, areaId: null, quickEntry: true, canAssign: true);

        config!.ScopeKey.Should().BeEmpty();
        config.FreeTextModeAvailable.Should().BeFalse();
        config.QuickEntryAvailable.Should().BeTrue("Quick Entry follows today's toggle, which renders on All areas too");
        config.CanAssign.Should().BeTrue();
        config.Mode.Should().Be(CalendarInteractionMode.Regular);
    }

    [Theory]
    [InlineData(0, null, null)]
    [InlineData(-1, null, null)]
    [InlineData(1, 0, null)]
    [InlineData(1, 1, 0)]
    public async Task NonPositiveIds_NameNoCalendar(int moleculeId, int? jobTypeId, int? tabId)
    {
        var config = await ShiftsAsync(W.PLead, moleculeId: moleculeId, jobTypeId: jobTypeId, tabId: tabId);

        config!.ScopeKey.Should().BeEmpty();
        config.FreeTextModeAvailable.Should().BeFalse();
    }

    // ---- today's toggle inputs ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts", true, true)]
    [InlineData("shifts", true, false)]
    [InlineData("shifts", false, false)]
    [InlineData("chores", true, true)]
    [InlineData("chores", false, false)]
    [InlineData("onduty", true, true)]
    [InlineData("onduty", true, false)]
    [InlineData("onduty", false, false)]
    public async Task QuickEntry_AndCanAssign_AreExactlyTodaysToggleInputs(string calendar, bool toggleRenders, bool canEdit)
    {
        // Shifts / Chores / On-Call render the toggle for CanWriteNote and set data-can-assign = CanEdit. (Chores with
        // CanWriteNote but not CanEdit is ruled by R112 - see ChoresQuickEntry_* below.)
        var config = await ForAsync(calendar, W.PLead, quickEntry: toggleRenders, canAssign: canEdit);

        config!.QuickEntryAvailable.Should().Be(toggleRenders);
        config.CanAssign.Should().Be(canEdit);
    }

    // R112: with modes on, Chores offers Quick Entry only to a CanEdit (assign) user. A note writer without CanEdit writes
    // through Free Text - the legacy Chores note mode exists only with the switch off (where nothing changes).

    [Fact]
    public async Task ChoresQuickEntry_SwitchOn_NoteWriterWithoutCanEdit_IsNotOfferedQuickEntry()
    {
        await StoreAsync(W.PLead, "chores:1", CalendarInteractionMode.QuickEntry);

        var config = await ChoresAsync(W.PLead, quickEntry: true, canAssign: false);

        config!.QuickEntryAvailable.Should().BeFalse("R112: Chores Quick Entry is for assigners only while modes are on");
        config.CanAssign.Should().BeFalse();
        config.InitialMode.Should().NotBe(CalendarInteractionMode.QuickEntry);
        config.Mode.Should().Be(CalendarInteractionMode.QuickEntry, "the stored mode is never rewritten");
        (await _world.Db.UserCalendarModePreferences.AsNoTracking().SingleAsync(p => p.UserId == W.PLead))
            .Mode.Should().Be(CalendarInteractionMode.QuickEntry);
    }

    [Fact]
    public async Task ChoresQuickEntry_SwitchOn_CanEditUser_IsOfferedQuickEntry()
    {
        var config = await ChoresAsync(W.PAssigner, quickEntry: true, canAssign: true);

        config!.QuickEntryAvailable.Should().BeTrue();
        config.CanAssign.Should().BeTrue();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ChoresQuickEntry_SwitchOff_ReturnsNoConfig_SoTodaysToggleAndNoteModeStand(bool toggleRenders, bool canEdit)
    {
        // Switch off: no configuration, so the selector and assets write nothing (pinned in CalendarModeSelectorRenderTests)
        // and Chores keeps today's toggle (rendered for CanWriteNote) and its legacy note mode unchanged.
        (await ChoresAsync(W.PLead, quickEntry: toggleRenders, canAssign: canEdit, switchOn: false)).Should().BeNull();
    }

    [Theory]
    [InlineData("overview", true)]
    [InlineData("overview", false)]
    [InlineData("team", true)]
    [InlineData("team", false)]
    public async Task OverviewAndTeam_OfferQuickEntryWhereTheToggleRendered_AndNeverAssign(string calendar, bool canEnterTimeOff)
    {
        // Overview and Team render the toggle for CanEnterTimeOff with data-can-assign="false".
        var config = await ForAsync(calendar, W.PLead, quickEntry: canEnterTimeOff, canAssign: true);

        config!.QuickEntryAvailable.Should().Be(canEnterTimeOff);
        config.CanAssign.Should().BeFalse("today's Overview and Team toggles carry data-can-assign=\"false\"");
    }

    [Theory]
    [InlineData("shifts")]
    [InlineData("chores")]
    [InlineData("onduty")]
    [InlineData("overview")]
    [InlineData("team")]
    public async Task TheLegacyChoreNoteMode_IsOff_WhileTheSwitchIsOn(string calendar)
    {
        // Chores Regular click becomes Free Text / Add note (CH-01, UI-05); the B note box is not reached any more.
        var config = await ForAsync(calendar, W.PLead, quickEntry: true, canAssign: false);

        config!.LegacyChoreNoteMode.Should().BeFalse();
        config.Enabled.Should().BeTrue();
    }

    [Theory]
    [InlineData("shifts")]
    [InlineData("overview")]
    [InlineData("team")]
    public async Task UserId_IsTheCaller(string calendar)
    {
        (await ForAsync(calendar, W.PEmployee))!.UserId.Should().Be(W.PEmployee);
        (await ForAsync(calendar, W.PLead))!.UserId.Should().Be(W.PLead);
    }

    // ---- the stored mode ----------------------------------------------------------------------------------------

    [Fact]
    public async Task NothingStored_IsRegular()
    {
        var config = await ShiftsAsync(W.PLead);

        config!.Mode.Should().Be(CalendarInteractionMode.Regular);
        config.InitialMode.Should().Be(CalendarInteractionMode.Regular);
    }

    [Fact]
    public async Task TheStoredMode_IsShared_ByAllTabsAndBothViews_AndNotByAnotherCalendar()
    {
        // PDR-13: the mode is per user × calendar (CalendarKey).
        await StoreAsync(W.PLead, "shifts:1:1:tab2", CalendarInteractionMode.FreeText);

        (await ShiftsAsync(W.PLead))!.Mode.Should().Be(CalendarInteractionMode.FreeText);
        (await ShiftsAsync(W.PLead, tabId: W.TabGeo))!.Mode.Should().Be(CalendarInteractionMode.FreeText);
        (await ShiftsAsync(W.PLead, tabId: W.TabOldInactive))!.Mode.Should().Be(CalendarInteractionMode.FreeText);
        (await ShiftsAsync(W.PLead, jobTypeId: W.Text))!.Mode.Should().Be(CalendarInteractionMode.Regular);
        (await ChoresAsync(W.PLead))!.Mode.Should().Be(CalendarInteractionMode.Regular);
        (await ShiftsAsync(W.PEmployee))!.Mode.Should().Be(CalendarInteractionMode.Regular, "another user has their own mode");
    }

    [Fact]
    public async Task AStoredModeTheCallerCannotUseNow_IsRenderedAsStored_AndNeverRewritten()
    {
        // GroupUser has no writable Shifts anchor: the stored Free Text stays the stored value (a revoked right or a
        // phone does not lose the choice), only the mode shown first falls back to Regular.
        await StoreAsync(W.PGroupUser, "shifts:1:1", CalendarInteractionMode.FreeText);

        var config = await ShiftsAsync(W.PGroupUser);

        config!.FreeTextModeAvailable.Should().BeFalse();
        config.Mode.Should().Be(CalendarInteractionMode.FreeText);
        config.InitialMode.Should().Be(CalendarInteractionMode.Regular);
        (await _world.Db.UserCalendarModePreferences.AsNoTracking().SingleAsync(p => p.UserId == W.PGroupUser))
            .Mode.Should().Be(CalendarInteractionMode.FreeText);
    }

    [Fact]
    public async Task AStoredQuickEntry_WhereTheToggleWouldNotRender_StartsInRegular_AndIsKept()
    {
        await StoreAsync(W.PLead, "chores:1", CalendarInteractionMode.QuickEntry);

        var hidden = await ChoresAsync(W.PLead, quickEntry: false);
        hidden!.Mode.Should().Be(CalendarInteractionMode.QuickEntry);
        hidden.InitialMode.Should().Be(CalendarInteractionMode.Regular);

        var shown = await ChoresAsync(W.PLead, quickEntry: true, canAssign: true);
        shown!.InitialMode.Should().Be(CalendarInteractionMode.QuickEntry);
    }

    [Fact]
    public async Task Team_UsesItsOwnTeamKey_AndOffersNoFreeText()
    {
        await StoreAsync(W.PLead, "team:1", CalendarInteractionMode.QuickEntry);
        await StoreAsync(W.PLead, "overview:1", CalendarInteractionMode.FreeText);

        var team = await TeamAsync(W.PLead, W.Desk1);

        team!.ScopeKey.Should().Be("team:1");
        team.CalendarKey.Should().Be("team:1");
        team.TabId.Should().BeNull();
        team.Mode.Should().Be(CalendarInteractionMode.QuickEntry, "Team keeps its own team:{desk} mode (NT-61)");
        team.FreeTextModeAvailable.Should().BeFalse("Team offers Regular and Quick Entry only");
        team.DraftSessionId.Should().BeNull();
        team.IsTeam.Should().BeTrue();

        (await OverviewAsync(W.PLead))!.Mode.Should().Be(CalendarInteractionMode.FreeText);
        (await TeamAsync(W.PLead, W.Desk2))!.Mode.Should().Be(CalendarInteractionMode.Regular);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task Team_WithoutADesk_HasNoKey(int? desk)
    {
        var team = await TeamAsync(W.PLead, desk);

        team!.ScopeKey.Should().BeEmpty();
        team.Mode.Should().Be(CalendarInteractionMode.Regular);
    }

    [Fact]
    public async Task Overview_IsTheDesksCalendar()
    {
        var config = await OverviewAsync(W.PLead, W.Desk1);

        config!.ScopeKey.Should().Be("overview:1");
        config.CalendarKey.Should().Be("overview:1");
        config.IsTeam.Should().BeFalse();
    }

    // ---- DraftSessionId ------------------------------------------------------------------------------------------

    private int AddDraft(int ownerId, DraftSurface surface, int? moleculeId, int? jobTypeId, int? areaId,
        DraftSessionStatus status = DraftSessionStatus.Active)
    {
        var draft = new DraftSession
        {
            OwnerUserId = ownerId,
            Surface = surface,
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            AreaId = areaId,
            WeekStart = W.D,
            WeekEnd = W.D.AddDays(6),
            Status = status
        };
        _world.Db.DraftSessions.Add(draft);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return draft.Id;
    }

    [Fact]
    public async Task DraftSessionId_IsSetOnlyForTheOwnerOfAnActiveDraftOfThisCalendar()
    {
        var shifts = AddDraft(W.PLead, DraftSurface.Shifts, W.Molecule1, W.Alhut, null);
        var shiftsText = AddDraft(W.PLead, DraftSurface.Shifts, W.Molecule1, W.Text, null);
        var shiftsOtherMolecule = AddDraft(W.PLead, DraftSurface.Shifts, W.Molecule2, W.Alhut, null);
        var committed = AddDraft(W.PLead, DraftSurface.Shifts, W.Molecule1, W.Alhut, null, DraftSessionStatus.Committed);
        var discarded = AddDraft(W.PLead, DraftSurface.Shifts, W.Molecule1, W.Alhut, null, DraftSessionStatus.Discarded);
        var someoneElses = AddDraft(W.PBRDirector, DraftSurface.Shifts, W.Molecule1, W.Alhut, null);
        var chores = AddDraft(W.PLead, DraftSurface.Chores, W.Molecule1, null, null);
        var onCall = AddDraft(W.PLead, DraftSurface.OnCall, null, null, W.Area1);
        var onCallOtherArea = AddDraft(W.PLead, DraftSurface.OnCall, null, null, W.Area2);
        var techShifts = AddDraft(W.PTechAdmin, DraftSurface.Shifts, W.Molecule6Tech, null, null);

        (await ShiftsAsync(W.PLead, draftId: shifts))!.DraftSessionId.Should().Be(shifts);
        (await ShiftsAsync(W.PLead, tabId: W.TabGeo, draftId: shifts))!.DraftSessionId.Should().Be(shifts,
            "a draft covers the calendar including its tabs");
        (await ShiftsAsync(W.PTechAdmin, moleculeId: W.Molecule6Tech, jobTypeId: null, draftId: techShifts))!
            .DraftSessionId.Should().Be(techShifts);
        (await ChoresAsync(W.PLead, draftId: chores))!.DraftSessionId.Should().Be(chores);
        (await OnDutyAsync(W.PLead, draftId: onCall))!.DraftSessionId.Should().Be(onCall);

        foreach (var foreign in new int?[] { shiftsText, shiftsOtherMolecule, committed, discarded, someoneElses, chores, onCall, 999999, 0, -1, null })
            (await ShiftsAsync(W.PLead, draftId: foreign))!.DraftSessionId.Should().BeNull($"draft {foreign} is not the caller's active M1/Alhut draft");
        (await ShiftsAsync(W.PBRDirector, draftId: shifts))!.DraftSessionId.Should().BeNull("only the owner sees their draft");
        (await ChoresAsync(W.PLead, draftId: shifts))!.DraftSessionId.Should().BeNull();
        (await ChoresAsync(W.PLead, moleculeId: W.Molecule2, draftId: chores))!.DraftSessionId.Should().BeNull();
        (await OnDutyAsync(W.PLead, draftId: onCallOtherArea))!.DraftSessionId.Should().BeNull();
        (await OnDutyAsync(W.PLead, areaId: null, draftId: onCall))!.DraftSessionId.Should().BeNull(
            "All areas names no annotation calendar to stage into");
    }
}
