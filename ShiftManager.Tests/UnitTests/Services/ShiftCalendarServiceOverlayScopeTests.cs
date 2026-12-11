using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// EVT-01 (D27, D29, AC 9): the cross-calendar badges of <see cref="ShiftCalendarService.GetOverlaysAsync"/> stay
/// within the molecule when the annotations switch is on.
///
/// <para>Switch on: a chore shows only when it is stamped for the calendar's molecule (a legacy chore without a molecule
/// is resolved through the chore's own desk); "other shifts" show only for shift types of the molecule or area-scoped
/// types of the molecule's area; on-duty and time off are unchanged (the person is a row of the molecule — rosters
/// are home-desk based, 02 §2.3). Switch off: exactly today's overlays.</para>
///
/// <para>Real SQLite over the FND-01 two-Project world; the service runs on a context that carries the tenant query
/// filters of a desk, so a new read without <c>IgnoreQueryFilters()</c> would fail a test instead of passing on an
/// unfiltered context.</para>
/// </summary>
public sealed class ShiftCalendarServiceOverlayScopeTests : IDisposable
{
    private static readonly DateOnly D = CalendarAnnotationWorld.D;
    private static readonly DateOnly WeekEnd = D.AddDays(6);

    private const int Alice = CalendarAnnotationWorld.Alice;   // Desk1 (molecule 1), Alhut
    private const int Bob = CalendarAnnotationWorld.Bob;       // Desk2 (molecule 1), Alhut
    private const int Dan = CalendarAnnotationWorld.Dan;       // Desk3 (molecule 2), Alhut
    private const int Molecule1 = CalendarAnnotationWorld.Molecule1;
    private const int Molecule2 = CalendarAnnotationWorld.Molecule2;
    private const int Desk1 = CalendarAnnotationWorld.Desk1;
    private const int Desk3 = CalendarAnnotationWorld.Desk3;

    /// <summary>An area-scoped shift type of Area 2 (molecule 1 is in Area 1; molecule 7 is in Area 2).</summary>
    private const int Area2Shared = 200;

    /// <summary>A desk that belongs to no molecule.</summary>
    private const int LooseDesk = 50;

    private readonly CalendarAnnotationWorld _world = CalendarAnnotationWorld.Create();
    private readonly List<IDisposable> _disposables = new();
    private int _nextChoreId = 1;

    public ShiftCalendarServiceOverlayScopeTests()
    {
        _world.Db.ShiftTypes.Add(new ShiftType
        {
            Id = Area2Shared, Key = "EVT01_AREA2", NameEn = "EVT01_AREA2-200", Scope = ShiftScope.Area, AreaId = CalendarAnnotationWorld.Area2,
            Start = new TimeOnly(11, 0), End = new TimeOnly(19, 0)
        });
        _world.Db.Companies.Add(new Company
        {
            Id = LooseDesk, Name = "Loose", Slug = "loose", DisplayName = "Loose", MoleculeId = null
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
        _world.Dispose();
    }

    // ---- fixtures ---------------------------------------------------------------------------------------------------

    private static IAnnotationFeature Switch(bool on) =>
        Mock.Of<IAnnotationFeature>(f => f.IsEnabledAsync() == Task.FromResult(on));

    private ShiftCalendarService CreateService(AppDbContext db, IAnnotationFeature feature)
    {
        _ = feature; // the switch is wired into the service by the implementation commit
        var localization = new Mock<ICompanyLocalizationService>();
        localization.Setup(l => l.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Name);
        return new ShiftCalendarService(db, Mock.Of<ILogger<ShiftCalendarService>>(),
            Mock.Of<ICompanyCacheService>(), localization.Object);
    }

    private async Task<Dictionary<(int UserId, DateOnly Date), FyiOverlayData>> OverlaysAsync(
        bool switchOn, int moleculeId = Molecule1, int desk = Desk1)
    {
        var db = _world.ContextFor(desk);
        _disposables.Add(db);
        return await CreateService(db, Switch(switchOn)).GetOverlaysAsync(moleculeId, D, WeekEnd);
    }

    private void AddChore(int userId, DateOnly date, string title, int? moleculeId, int companyId, bool canceled = false)
    {
        _world.Db.Chores.Add(new Chore
        {
            Id = _nextChoreId++, CompanyId = companyId, MoleculeId = moleculeId, UserId = userId, Date = date,
            Title = title, CreatedBy = CalendarAnnotationWorld.Owner,
            CanceledAt = canceled ? DateTime.UtcNow : null
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private static string ShiftName(int shiftTypeId) => string.Create(CultureInfo.InvariantCulture, $"{ShiftKey(shiftTypeId)}-{shiftTypeId}");

    private static string ShiftKey(int shiftTypeId) => shiftTypeId switch
    {
        CalendarAnnotationWorld.AlhutMorning => "FND_ALHUT_MORNING",
        CalendarAnnotationWorld.TextOnly => "FND_TEXT_ONLY",
        CalendarAnnotationWorld.HomeShared => ShiftType.KEY_HOME,
        CalendarAnnotationWorld.AreaAlhut => "FND_AREA_ALHUT",
        CalendarAnnotationWorld.AreaShared => "FND_AREA_SHARED",
        CalendarAnnotationWorld.M2Alhut => "FND_M2_ALHUT",
        CalendarAnnotationWorld.P2Shift => "FND_P2",
        Area2Shared => "EVT01_AREA2",
        _ => throw new ArgumentOutOfRangeException(nameof(shiftTypeId))
    };

    /// <summary>One comparable line per overlay cell of Alice, Bob and Dan (the world seeds live assignments of other
    /// people on <see cref="D"/>): person, day, vacation, chore / on-duty names, shift names.</summary>
    private static List<string> Describe(Dictionary<(int UserId, DateOnly Date), FyiOverlayData> overlays) =>
        overlays
            .Where(kv => kv.Key.UserId is Alice or Bob or Dan)
            .OrderBy(kv => kv.Key.UserId).ThenBy(kv => kv.Key.Date)
            .Select(kv => string.Create(CultureInfo.InvariantCulture,
                $"u{kv.Key.UserId} +{kv.Key.Date.DayNumber - D.DayNumber}: vacation={kv.Value.HasVacation}"
                + $" chores=[{string.Join("|", kv.Value.ChoreItems.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal))}]"
                + $" duty=[{string.Join("|", kv.Value.OnDutyItems.Select(o => o.Name).OrderBy(n => n, StringComparer.Ordinal))}]"
                + $" shifts=[{string.Join("|", kv.Value.OtherShifts.OrderBy(n => n, StringComparer.Ordinal))}]"))
            .ToList();

    /// <summary>
    /// The whole scenario of AC 9 in one world. Alice and Bob are rows of molecule 1 (Bob also holds the world's own
    /// AlhutMorning slot on <see cref="D"/>); Dan is a row of molecule 2. Day offsets are relative to <see cref="D"/>.
    /// </summary>
    private void SeedScenario()
    {
        // Alice +0: a chore and a shift of her own molecule
        AddChore(Alice, D, "OwnChore", Molecule1, Desk1);
        _world.AddAssignment(CalendarAnnotationWorld.AlhutMorning, D, Desk1, Alice);
        // Alice +1: a chore stamped for molecule 2 and a shift of molecule 2
        AddChore(Alice, D.AddDays(1), "OtherMoleculeChore", Molecule2, Desk1);
        _world.AddAssignment(CalendarAnnotationWorld.M2Alhut, D.AddDays(1), Desk1, Alice);
        // Alice +2: a legacy chore of her desk (no molecule) and an area shift of molecule 1's area (Area 1)
        AddChore(Alice, D.AddDays(2), "LegacyOfHerDesk", null, Desk1);
        _world.AddAssignment(CalendarAnnotationWorld.AreaAlhut, D.AddDays(2), Desk1, Alice);
        // Alice +3: a legacy chore of a desk of molecule 2 and an area shift of ANOTHER area (Area 2)
        AddChore(Alice, D.AddDays(3), "LegacyOfMolecule2Desk", null, Desk3);
        _world.AddAssignment(Area2Shared, D.AddDays(3), Desk1, Alice);
        // Alice +4: a shift of ANOTHER job type of her own molecule
        _world.AddAssignment(CalendarAnnotationWorld.TextOnly, D.AddDays(4), Desk1, Alice);
        // Alice +5: on-duty; +6: approved vacation
        _world.Db.OnDuties.Add(new OnDuty { UserId = Alice, Date = D.AddDays(5), Type = OnDutyType.Lead, CreatedBy = CalendarAnnotationWorld.Owner });
        _world.Db.TimeOffRequests.Add(new TimeOffRequest
        {
            CompanyId = Desk1, UserId = Alice, StartDate = D.AddDays(6), EndDate = D.AddDays(6), Status = RequestStatus.Approved
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        // Bob +0: a chore stamped for molecule 2 and a canceled chore of molecule 1
        AddChore(Bob, D, "BobOtherMoleculeChore", Molecule2, CalendarAnnotationWorld.Desk2);
        AddChore(Bob, D.AddDays(1), "BobCanceled", Molecule1, CalendarAnnotationWorld.Desk2, canceled: true);

        // Dan (molecule 2) +0: his own chore and shift
        AddChore(Dan, D, "DanChore", Molecule2, Desk3);
        _world.AddAssignment(CalendarAnnotationWorld.M2Alhut, D, Desk3, Dan);
    }

    // ---- switch ON: chores ------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_ChoreStampedForAnotherMolecule_IsAbsentFromTheMoleculeOverlays()
    {
        AddChore(Alice, D, "OtherMoleculeChore", Molecule2, Desk1);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays.Should().NotContainKey((Alice, D),
            "AC 9: a chore stamped for molecule 2 must not badge a person on a molecule 1 calendar");
    }

    [Fact]
    public async Task SwitchOn_ChoreStampedForTheMolecule_StillShows()
    {
        AddChore(Alice, D, "OwnChore", Molecule1, Desk1);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays.Should().ContainKey((Alice, D));
        overlays[(Alice, D)].ChoreItems.Should().ContainSingle().Which.Name.Should().Be("OwnChore");
    }

    [Fact]
    public async Task SwitchOn_OnePersonOneDay_OnlyTheMoleculeChoreRemains()
    {
        AddChore(Alice, D, "OwnChore", Molecule1, Desk1);
        AddChore(Alice, D, "OtherMoleculeChore", Molecule2, Desk1);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays[(Alice, D)].ChoreItems.Select(c => c.Name).Should().Equal("OwnChore");
    }

    [Fact]
    public async Task SwitchOn_ChoreOfAMoleculeShowsOnThatMoleculesOverlays()
    {
        AddChore(Dan, D, "DanChore", Molecule2, Desk3);

        var overlays = await OverlaysAsync(switchOn: true, moleculeId: Molecule2);

        overlays[(Dan, D)].ChoreItems.Should().ContainSingle().Which.Name.Should().Be("DanChore");
    }

    [Fact]
    public async Task SwitchOn_LegacyChoreWithoutMolecule_IsResolvedThroughItsDesk()
    {
        // Desk1 belongs to molecule 1: the legacy chore shows on molecule 1, as it does today.
        AddChore(Alice, D, "LegacyOfHerDesk", moleculeId: null, companyId: Desk1);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays[(Alice, D)].ChoreItems.Should().ContainSingle().Which.Name.Should().Be("LegacyOfHerDesk");
    }

    [Fact]
    public async Task SwitchOn_LegacyChoreWithoutMolecule_OfADeskInAnotherMolecule_IsAbsent()
    {
        // The person was on Desk3 (molecule 2) when the chore was written and has since moved to Desk1.
        AddChore(Alice, D, "LegacyOfMolecule2Desk", moleculeId: null, companyId: Desk3);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays.Should().NotContainKey((Alice, D));
    }

    [Fact]
    public async Task SwitchOn_LegacyChoreWithoutMolecule_OfADeskWithoutMolecule_IsAbsentEverywhere()
    {
        AddChore(Alice, D, "LegacyOfLooseDesk", moleculeId: null, companyId: LooseDesk);

        (await OverlaysAsync(switchOn: true, moleculeId: Molecule1)).Should().NotContainKey((Alice, D));
        (await OverlaysAsync(switchOn: true, moleculeId: Molecule2)).Should().NotContainKey((Alice, D));
    }

    [Fact]
    public async Task SwitchOn_CanceledChoreOfTheMolecule_StaysOut()
    {
        AddChore(Alice, D, "Canceled", Molecule1, Desk1, canceled: true);

        (await OverlaysAsync(switchOn: true)).Should().NotContainKey((Alice, D));
    }

    // ---- switch ON: other shifts ------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_ShiftOfAShiftTypeOfTheMolecule_StillShows()
    {
        _world.AddAssignment(CalendarAnnotationWorld.AlhutMorning, D, Desk1, Alice);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays[(Alice, D)].OtherShifts.Should().Equal(ShiftName(CalendarAnnotationWorld.AlhutMorning));
    }

    [Fact]
    public async Task SwitchOn_ShiftOfAShiftTypeOfAnotherMolecule_IsAbsent()
    {
        _world.AddAssignment(CalendarAnnotationWorld.M2Alhut, D, Desk1, Alice);

        (await OverlaysAsync(switchOn: true)).Should().NotContainKey((Alice, D),
            "AC 9: no automatic regular-assignment badge from an unrelated molecule");
    }

    [Fact]
    public async Task SwitchOn_ShiftOfAShiftTypeOfAnotherProject_IsAbsent()
    {
        _world.AddAssignment(CalendarAnnotationWorld.P2Shift, D, Desk1, Alice);

        (await OverlaysAsync(switchOn: true)).Should().NotContainKey((Alice, D));
    }

    [Fact]
    public async Task SwitchOn_ShiftOfAnAreaShiftTypeOfTheMoleculesArea_StillShows()
    {
        _world.AddAssignment(CalendarAnnotationWorld.AreaAlhut, D, Desk1, Alice);
        _world.AddAssignment(CalendarAnnotationWorld.AreaShared, D.AddDays(1), Desk1, Alice);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays[(Alice, D)].OtherShifts.Should().Equal(ShiftName(CalendarAnnotationWorld.AreaAlhut));
        overlays[(Alice, D.AddDays(1))].OtherShifts.Should().Equal(ShiftName(CalendarAnnotationWorld.AreaShared));
    }

    [Fact]
    public async Task SwitchOn_ShiftOfAnAreaShiftTypeOfAnotherArea_IsAbsent()
    {
        _world.AddAssignment(Area2Shared, D, Desk1, Alice);

        (await OverlaysAsync(switchOn: true)).Should().NotContainKey((Alice, D));
    }

    [Fact]
    public async Task SwitchOn_AreaShiftTypeShowsOnEveryMoleculeOfItsArea()
    {
        // Molecule 2 is in Area 1 too: Dan's area shift shows on molecule 2, and Area 2's does not.
        _world.AddAssignment(CalendarAnnotationWorld.AreaAlhut, D, Desk3, Dan);
        _world.AddAssignment(Area2Shared, D.AddDays(1), Desk3, Dan);

        var overlays = await OverlaysAsync(switchOn: true, moleculeId: Molecule2);

        overlays[(Dan, D)].OtherShifts.Should().Equal(ShiftName(CalendarAnnotationWorld.AreaAlhut));
        overlays.Should().NotContainKey((Dan, D.AddDays(1)));
    }

    [Fact]
    public async Task SwitchOn_ShiftOfAnotherJobTypeOfTheSameMolecule_StillShows()
    {
        // The overlay is a molecule-level view: the job type of the calendar is not part of the rule (D27 says molecule).
        _world.AddAssignment(CalendarAnnotationWorld.TextOnly, D, Desk1, Alice);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays[(Alice, D)].OtherShifts.Should().Equal(ShiftName(CalendarAnnotationWorld.TextOnly));
    }

    [Fact]
    public async Task SwitchOn_HomeShiftOfTheMolecule_StillShowsAndIsFlaggedHome()
    {
        _world.AddAssignment(CalendarAnnotationWorld.HomeShared, D, Desk1, Alice);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays[(Alice, D)].OtherShiftDetails!.Should().ContainSingle().Which.IsHome.Should().BeTrue();
    }

    // ---- switch ON: unchanged parts ---------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_OnDutyAndTimeOff_AreUnchanged()
    {
        _world.Db.OnDuties.Add(new OnDuty { UserId = Alice, Date = D, Type = OnDutyType.Lead, CreatedBy = CalendarAnnotationWorld.Owner });
        _world.Db.TimeOffRequests.AddRange(
            new TimeOffRequest { CompanyId = Desk1, UserId = Alice, StartDate = D.AddDays(1), EndDate = D.AddDays(1), Status = RequestStatus.Approved },
            new TimeOffRequest { CompanyId = Desk1, UserId = Alice, StartDate = D.AddDays(2), EndDate = D.AddDays(2), Status = RequestStatus.Pending });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        var overlays = await OverlaysAsync(switchOn: true);

        overlays[(Alice, D)].OnDutyItems.Should().ContainSingle();
        overlays[(Alice, D.AddDays(1))].HasVacation.Should().BeTrue();
        overlays.Should().NotContainKey((Alice, D.AddDays(2)), "a pending request is never shown as leave");
    }

    [Fact]
    public async Task SwitchOn_PeopleOfAnotherMolecule_AreNotRowsOfTheMolecule()
    {
        AddChore(Dan, D, "DanChore", Molecule2, Desk3);
        _world.AddAssignment(CalendarAnnotationWorld.AlhutMorning, D, Desk3, Dan);

        var overlays = await OverlaysAsync(switchOn: true);

        overlays.Keys.Select(k => k.UserId).Should().NotContain(Dan);
    }

    [Fact]
    public async Task MultiDeskMember_RowsStayTheHomeDeskRoster_WithTheSwitchOnOrOff()
    {
        // 02 §2.3: rosters are home-desk based. MultiDesk is a row of molecule 1 (home Desk1) and a member of Desk7
        // (molecule 7). A chore stamped for molecule 7 is not a molecule 1 badge, and the person is no row of
        // molecule 7 either - exactly as before this task (accepted limitation, not changed by EVT-01).
        AddChore(CalendarAnnotationWorld.MultiDesk, D, "Molecule7Chore", CalendarAnnotationWorld.Molecule7NoJobTypes,
            CalendarAnnotationWorld.Desk7);

        (await OverlaysAsync(switchOn: true, moleculeId: Molecule1)).Should().NotContainKey((CalendarAnnotationWorld.MultiDesk, D));
        (await OverlaysAsync(switchOn: true, moleculeId: CalendarAnnotationWorld.Molecule7NoJobTypes))
            .Keys.Select(k => k.UserId).Should().NotContain(CalendarAnnotationWorld.MultiDesk);
        (await OverlaysAsync(switchOn: false, moleculeId: CalendarAnnotationWorld.Molecule7NoJobTypes))
            .Keys.Select(k => k.UserId).Should().NotContain(CalendarAnnotationWorld.MultiDesk);
    }

    // ---- switch OFF = today -----------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_ChoreStampedForAnotherMolecule_StillShows()
    {
        AddChore(Alice, D, "OtherMoleculeChore", Molecule2, Desk1);

        var overlays = await OverlaysAsync(switchOn: false);

        overlays[(Alice, D)].ChoreItems.Should().ContainSingle().Which.Name.Should().Be("OtherMoleculeChore");
    }

    [Fact]
    public async Task SwitchOff_ShiftOfAnotherMoleculeAndAnotherArea_StillShow()
    {
        _world.AddAssignment(CalendarAnnotationWorld.M2Alhut, D, Desk1, Alice);
        _world.AddAssignment(Area2Shared, D.AddDays(1), Desk1, Alice);
        _world.AddAssignment(CalendarAnnotationWorld.P2Shift, D.AddDays(2), Desk1, Alice);

        var overlays = await OverlaysAsync(switchOn: false);

        overlays[(Alice, D)].OtherShifts.Should().Equal(ShiftName(CalendarAnnotationWorld.M2Alhut));
        overlays[(Alice, D.AddDays(1))].OtherShifts.Should().Equal(ShiftName(Area2Shared));
        overlays[(Alice, D.AddDays(2))].OtherShifts.Should().Equal(ShiftName(CalendarAnnotationWorld.P2Shift));
    }

    [Fact]
    public async Task SwitchOff_LegacyChoreOfADeskInAnotherMolecule_StillShows()
    {
        AddChore(Alice, D, "LegacyOfMolecule2Desk", moleculeId: null, companyId: Desk3);

        var overlays = await OverlaysAsync(switchOn: false);

        overlays[(Alice, D)].ChoreItems.Should().ContainSingle();
    }

    [Fact]
    public async Task SwitchOff_WholeScenario_IsExactlyToday()
    {
        SeedScenario();

        var overlays = await OverlaysAsync(switchOn: false);

        // Today every chore and shift of a molecule 1 person shows, wherever it belongs; canceled chores stay out.
        Describe(overlays).Should().Equal(
            "u20 +0: vacation=False chores=[OwnChore] duty=[] shifts=[FND_ALHUT_MORNING-100]",
            "u20 +1: vacation=False chores=[OtherMoleculeChore] duty=[] shifts=[FND_M2_ALHUT-120]",
            "u20 +2: vacation=False chores=[LegacyOfHerDesk] duty=[] shifts=[FND_AREA_ALHUT-110]",
            "u20 +3: vacation=False chores=[LegacyOfMolecule2Desk] duty=[] shifts=[EVT01_AREA2-200]",
            "u20 +4: vacation=False chores=[] duty=[] shifts=[FND_TEXT_ONLY-102]",
            "u20 +5: vacation=False chores=[] duty=[" + OnDutyName(OnDutyType.Lead) + "] shifts=[]",
            "u20 +6: vacation=True chores=[] duty=[] shifts=[]",
            "u21 +0: vacation=False chores=[BobOtherMoleculeChore] duty=[] shifts=[FND_ALHUT_MORNING-100]");
    }

    [Fact]
    public async Task SwitchOff_RunThroughAnyDesk_GivesTheSameOverlays()
    {
        SeedScenario();

        var fromDesk1 = Describe(await OverlaysAsync(switchOn: false, desk: Desk1));
        var fromDesk3 = Describe(await OverlaysAsync(switchOn: false, desk: Desk3));

        fromDesk3.Should().Equal(fromDesk1, "the overlay is molecule-wide: the request's desk filters nothing");
    }

    // ---- switch ON = the AC 9 view ----------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_WholeScenario_KeepsOnlyWhatBelongsToTheMolecule()
    {
        SeedScenario();

        var overlays = await OverlaysAsync(switchOn: true);

        Describe(overlays).Should().Equal(
            "u20 +0: vacation=False chores=[OwnChore] duty=[] shifts=[FND_ALHUT_MORNING-100]",
            "u20 +2: vacation=False chores=[LegacyOfHerDesk] duty=[] shifts=[FND_AREA_ALHUT-110]",
            "u20 +4: vacation=False chores=[] duty=[] shifts=[FND_TEXT_ONLY-102]",
            "u20 +5: vacation=False chores=[] duty=[" + OnDutyName(OnDutyType.Lead) + "] shifts=[]",
            "u20 +6: vacation=True chores=[] duty=[] shifts=[]",
            "u21 +0: vacation=False chores=[] duty=[] shifts=[FND_ALHUT_MORNING-100]");
    }

    [Fact]
    public async Task SwitchOn_WholeScenario_RunThroughAnyDesk_GivesTheSameOverlays()
    {
        SeedScenario();

        var fromDesk1 = Describe(await OverlaysAsync(switchOn: true, desk: Desk1));
        var fromDesk3 = Describe(await OverlaysAsync(switchOn: true, desk: Desk3));

        fromDesk3.Should().Equal(fromDesk1);
    }

    [Fact]
    public async Task SwitchOn_WholeScenario_OfMolecule2_ShowsTheMolecule2Chore()
    {
        SeedScenario();

        var overlays = await OverlaysAsync(switchOn: true, moleculeId: Molecule2);

        Describe(overlays).Should().Equal(
            "u23 +0: vacation=False chores=[DanChore] duty=[] shifts=[FND_M2_ALHUT-120]");
    }

    private static string OnDutyName(OnDutyType type) => type switch
    {
        OnDutyType.Lead => "מוביל",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    // ---- the real switch --------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheSwitchIsAskedOncePerCall()
    {
        SeedScenario();
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        var db = _world.ContextFor(Desk1);
        _disposables.Add(db);

        await CreateService(db, feature.Object).GetOverlaysAsync(Molecule1, D, WeekEnd);

        feature.Verify(f => f.IsEnabledAsync(), Times.Once, "one read of the switch per call, never one per person or day");
    }

    [Fact]
    public async Task RealFlag_NoRow_KeepsTodaysOverlays()
    {
        AddChore(Alice, D, "OtherMoleculeChore", Molecule2, Desk1);

        var overlays = await OverlaysThroughTheRealFlagAsync(flagRow: null);

        overlays.Should().ContainKey((Alice, D), "an older database without the flag row stays dark");
    }

    [Fact]
    public async Task RealFlag_Disabled_KeepsTodaysOverlays()
    {
        AddChore(Alice, D, "OtherMoleculeChore", Molecule2, Desk1);

        var overlays = await OverlaysThroughTheRealFlagAsync(flagRow: false);

        overlays.Should().ContainKey((Alice, D));
    }

    [Fact]
    public async Task RealFlag_Enabled_AppliesTheMoleculeFilter()
    {
        AddChore(Alice, D, "OtherMoleculeChore", Molecule2, Desk1);
        AddChore(Alice, D.AddDays(1), "OwnChore", Molecule1, Desk1);

        var overlays = await OverlaysThroughTheRealFlagAsync(flagRow: true);

        overlays.Should().NotContainKey((Alice, D));
        overlays.Should().ContainKey((Alice, D.AddDays(1)));
    }

    private async Task<Dictionary<(int UserId, DateOnly Date), FyiOverlayData>> OverlaysThroughTheRealFlagAsync(bool? flagRow)
    {
        if (flagRow is bool enabled)
        {
            _world.Db.FeatureFlags.Add(new FeatureFlag
            {
                Name = FeatureFlagSeed.Flags.CalendarAnnotations, IsEnabled = enabled,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            });
            _world.Db.SaveChanges();
            _world.Db.ChangeTracker.Clear();
        }

        var cache = new MemoryCache(new MemoryCacheOptions());
        _disposables.Add(cache);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string k) => new LocalizedString(k, k));
        var flagContext = _world.ContextFor(Desk1);
        _disposables.Add(flagContext);
        var flags = new FeatureFlagService(flagContext, cache, Mock.Of<ILogger<FeatureFlagService>>(), localizer.Object);

        var db = _world.ContextFor(Desk1);
        _disposables.Add(db);
        return await CreateService(db, new AnnotationFeature(flags)).GetOverlaysAsync(Molecule1, D, WeekEnd);
    }
}
