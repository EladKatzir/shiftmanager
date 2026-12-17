using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Services.Justice;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 section 6.3 / 4.9 / 7.7: the three calendar hosts' candidate-helper handlers (<c>OnGetJusticeEligibilityAsync</c> /
/// <c>OnGetJusticePreviewAsync</c>) that no C# test covered before (only e2e <c>p0_07</c> / <c>p0_09</c> did). The real page models run over a
/// real SQLite world with the real <see cref="JusticeService"/>; the grant service answers the molecules the viewer may read Justice for. The JSON
/// is read back as the browser reads it, so a renamed key fails here, not in the drawer.
/// <para>The host models have no <see cref="TimeProvider"/> (they read <c>DateTime.Today</c> in <c>CalculateDateRange()</c>), so the "no dates
/// given" case is pinned by equality with the explicit range of the same <c>ViewMode</c> / <c>Start</c>, never by a clock edge.</para>
/// </summary>
public sealed class JusticeHostHandlerTests
{
    private const int Molecule = 1;
    private const int OtherMolecule = 2;
    private const int Desk = 10;
    private const int OtherDesk = 20;
    private const int JobA = 1;
    private const int JobB = 2;
    private const int TypeA = 100;
    private const int TypeU = 102;
    private const int ViewerId = 7;

    private static readonly DateOnly Hole = new(2026, 12, 20);

    // ---- harness ------------------------------------------------------------------------------------------------------

    /// <summary>Molecule 1 (desk 10: a1, a2 of job type A with 2 and 4 December shifts; n1 without a job type) and molecule 2 (desk 20, one person).</summary>
    private static JusticeB3World World(out int instanceId, out int otherInstanceId)
    {
        var w = new JusticeB3World();
        w.Hierarchy();
        w.Hierarchy(OtherMolecule);
        w.JobType(JobA, "A"); w.JobType(JobB, "B");
        w.Desk(Desk, "D"); w.Desk(OtherDesk, "E", OtherMolecule);
        w.User(1, Desk, "a1", jobTypeId: JobA); w.User(2, Desk, "a2", jobTypeId: JobA); w.User(5, Desk, "n1", jobTypeId: null);
        w.User(21, OtherDesk, "e1", jobTypeId: JobA);
        w.ShiftType(TypeA, "TA", 8, 16, jobTypeId: JobA);
        w.ShiftType(TypeU, "TU", 8, 16, jobTypeId: null);
        w.ShiftType(110, "TO", 8, 16, moleculeId: OtherMolecule, jobTypeId: JobA);
        for (var i = 0; i < 2; i++) w.Shift(1, TypeA, new DateOnly(2026, 12, 2 + i), Desk);
        for (var i = 0; i < 4; i++) w.Shift(2, TypeA, new DateOnly(2026, 12, 2 + i), Desk);
        w.Shift(5, TypeU, new DateOnly(2026, 12, 4), Desk);
        instanceId = w.EmptyInstance(TypeA, Hole, Desk, 1);
        otherInstanceId = w.EmptyInstance(110, Hole, OtherDesk, 1);
        w.Chore(1, Desk, new DateOnly(2026, 12, 2)); w.Chore(2, Desk, new DateOnly(2026, 12, 3), minutes: 240);
        w.Seed.OnDuties.Add(new OnDuty { UserId = 1, Date = new DateOnly(2026, 12, 2), Type = OnDutyType.Hakam, CreatedBy = 1, CreatedAt = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc) });
        w.Seed.OnDuties.Add(new OnDuty { UserId = 2, Date = new DateOnly(2026, 12, 3), Type = OnDutyType.Hakam, CreatedBy = 1, CreatedAt = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc) });
        w.Save();
        return w;
    }

    private static JusticeService Justice(AppDbContext db, int[]? blocked = null)
    {
        var shifts = new Mock<IShiftAssignmentService>();
        shifts.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((int userId, int _) => blocked is not null && blocked.Contains(userId)
                ? new ShiftAssignmentValidation(false, [new ValidationIssue("blocked", "Blocked for the test", ValidationSeverity.Error, ValidationCategory.JobType)], [])
                : new ShiftAssignmentValidation(true, [], []));
        var chores = new Mock<IChoreService>();
        chores.Setup(s => s.ValidateChoreAssignmentAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChoreAssignmentValidation(true, [], []));
        var duties = new Mock<IOnDutyService>();
        duties.Setup(s => s.ValidateOnDutyAssignmentAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<OnDutyType>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OnDutyAssignmentValidation(true, [], []));
        duties.Setup(s => s.IsValidDutyTypeAsync(It.IsAny<int>())).ReturnsAsync(true);
        return new JusticeService(db, shifts.Object, chores.Object, duties.Object, FixedClock.OnLocalDate(JusticeB3World.Today));
    }

    private static Mock<IGrantService> Grants(params int[] molecules)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(ViewerId, "ViewJusticeTable")).ReturnsAsync(molecules.ToList());
        return grants;
    }

    private static PageContext Context() => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, ViewerId.ToString(System.Globalization.CultureInfo.InvariantCulture))], "Test"))
        }
    };

    private static ShiftsModel ShiftsPage(AppDbContext db, int[] allowed, int? molecule = Molecule, string? viewMode = null, string? start = null, int? jobTypeId = null, int[]? blocked = null)
        => new(db, Mock.Of<IShiftCalendarService>(), Grants(allowed).Object, new ResxStringLocalizer(), Mock.Of<ICompanyLocalizationService>(),
            Mock.Of<ITenantResolver>(), NullLogger<ShiftsModel>.Instance, Mock.Of<IJobTypeService>(), Mock.Of<ITraineeService>(), Mock.Of<IChoreTypeService>(),
            Mock.Of<ICalendarTextEntryService>(), Mock.Of<ICalendarDayNoteService>(), Justice(db, blocked), Mock.Of<IDistributionListService>(),
            Mock.Of<IShiftCategoryService>(), Mock.Of<IShiftTabService>(), Mock.Of<IDraftModeService>(), Mock.Of<IFeatureFlagService>())
        {
            PageContext = Context(), MoleculeId = molecule, ViewMode = viewMode ?? "week", Start = start, JobTypeId = jobTypeId
        };

    private static ChoresModel ChoresPage(AppDbContext db, int[] allowed, int? molecule = Molecule)
        => new(db, Mock.Of<IChoreService>(), Mock.Of<IChoreTypeService>(), Mock.Of<IChoreCategoryService>(), Grants(allowed).Object,
            Mock.Of<ICompanyContext>(), new ResxStringLocalizer(), NullLogger<ChoresModel>.Instance, Mock.Of<ICalendarTextEntryService>(),
            Mock.Of<IShiftCalendarService>(), Justice(db), Mock.Of<IDraftChoreService>(), Mock.Of<IDraftLifecycle>())
        {
            PageContext = Context(), MoleculeId = molecule, ViewMode = "week", Start = "2026-12-13"
        };

    private static OnCallModel OnCallPage(AppDbContext db, int[] allowed, int? area = 1, int callerDesk = Desk)
    {
        var company = new Mock<ICompanyContext>();
        company.SetupGet(c => c.CompanyId).Returns(callerDesk);
        var duties = new Mock<IOnDutyService>();
        duties.Setup(s => s.IsValidDutyTypeAsync(It.IsAny<int>())).ReturnsAsync(true);
        return new(db, duties.Object, Grants(allowed).Object, company.Object, new ResxStringLocalizer(), NullLogger<OnCallModel>.Instance,
            Mock.Of<ICalendarTextEntryService>(), Justice(db), Mock.Of<IDraftDutyService>(), Mock.Of<IDraftLifecycle>())
        {
            PageContext = Context(), AreaId = area, ViewMode = "week", Start = "2026-12-13"
        };
    }

    /// <summary>The JSON as the browser reads it.</summary>
    private static JsonElement Json(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        return JsonSerializer.SerializeToElement(json.Value);
    }

    private static string[] Keys(JsonElement element) => element.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static string[] Sorted(params string[] keys) => keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

    private static readonly string[] CandidateKeys = Sorted("userId", "displayName", "avatarUrl", "total", "totalLabel", "average", "averageLabel",
        "difference", "differenceLabel", "flag", "inPool", "isHardBlocked", "warnings");

    private static readonly string[] BlockedKeys = Sorted("userId", "displayName", "avatarUrl", "hardBlockReason", "inPool");

    private static readonly string[] PreviewKeys = Sorted("totalBefore", "totalAfter", "averageBefore", "averageAfter", "totalText", "averageText",
        "flagAfter", "chipAfter", "inPool");

    private static decimal TotalOf(JsonElement response, int userId)
        => response.GetProperty("candidates").EnumerateArray().Single(c => c.GetProperty("userId").GetInt32() == userId).GetProperty("total").GetDecimal();

    // ---- JSON key sets ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Shifts_Eligibility_AndPreview_ReturnExactlyTheContractedKeys()
    {
        using var w = World(out var instance, out _);
        using var db = w.NewDb();
        var page = ShiftsPage(db, [Molecule]);

        var eligibility = Json(await page.OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", null, null, default));
        Keys(eligibility).Should().Equal(Sorted("shiftInstanceId", "shiftTypeId", "date", "kind", "candidates", "hardBlocked"));
        eligibility.GetProperty("kind").GetString().Should().Be("shift");
        eligibility.GetProperty("candidates").EnumerateArray().Should().NotBeEmpty().And.OnlyContain(c => Keys(c).SequenceEqual(CandidateKeys));
        var first = eligibility.GetProperty("candidates")[0];
        first.GetProperty("differenceLabel").GetString().Should().MatchRegex("^[+−0]", "the difference is signed with the real minus sign U+2212, not a hyphen");

        var preview = Json(await page.OnGetJusticePreviewAsync(1, instance, null, null, default));
        Keys(preview).Should().Equal(PreviewKeys);
        preview.GetProperty("totalText").GetString().Should().Contain("→");
    }

    [Fact]
    public async Task Shifts_HardBlockedEntries_CarryTheContractedKeys_AndLeaveTheCandidateList()
    {
        using var w = World(out var instance, out _);
        using var db = w.NewDb();
        var page = ShiftsPage(db, [Molecule], blocked: [2]);

        var response = Json(await page.OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", null, null, default));

        var blocked = response.GetProperty("hardBlocked").EnumerateArray().Should().ContainSingle().Subject;
        Keys(blocked).Should().Equal(BlockedKeys);
        blocked.GetProperty("userId").GetInt32().Should().Be(2);
        blocked.GetProperty("hardBlockReason").GetString().Should().Be("Blocked for the test");
        response.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("userId").GetInt32()).Should().NotContain(2);
    }

    [Fact]
    public async Task WithoutAMolecule_TheShiftsAndChoresHandlers_AnswerNoScope_BeforeReadingAnything()
    {
        using var w = World(out var instance, out _);
        using var db = w.NewDb();

        Json(await ShiftsPage(db, [Molecule], molecule: null).OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", null, null, default))
            .GetProperty("error").GetString().Should().Be("no_scope");
        Json(await ShiftsPage(db, [Molecule], molecule: null).OnGetJusticePreviewAsync(1, instance, null, null, default))
            .GetProperty("error").GetString().Should().Be("no_scope");
        Json(await ChoresPage(db, [Molecule], molecule: null).OnGetJusticeEligibilityAsync("user-1", "2026-12-20", null, null, default))
            .GetProperty("error").GetString().Should().Be("no_scope");
    }

    [Fact]
    public async Task Chores_AndOnCall_Eligibility_ReturnTheirTopLevelKeys_AndTheSameCandidateKeys()
    {
        using var w = World(out _, out _);
        using var db = w.NewDb();

        var chores = Json(await ChoresPage(db, [Molecule]).OnGetJusticeEligibilityAsync("user-1", "2026-12-20", null, null, default));
        Keys(chores).Should().Equal(Sorted("kind", "date", "moleculeId", "targetUserId", "candidates", "hardBlocked"));
        chores.GetProperty("targetUserId").GetInt32().Should().Be(1);
        chores.GetProperty("candidates").EnumerateArray().Should().NotBeEmpty().And.OnlyContain(c => Keys(c).SequenceEqual(CandidateKeys));

        var onCall = Json(await OnCallPage(db, [Molecule]).OnGetJusticeEligibilityAsync("dutytype-0", "2026-12-20", null, null, default));
        Keys(onCall).Should().Equal(Sorted("kind", "date", "dutyTypeValue", "moleculeId", "candidates", "hardBlocked"));
        onCall.GetProperty("dutyTypeValue").GetInt32().Should().Be(0);
        onCall.GetProperty("candidates").EnumerateArray().Should().NotBeEmpty().And.OnlyContain(c => Keys(c).SequenceEqual(CandidateKeys));

        Keys(Json(await ChoresPage(db, [Molecule]).OnGetJusticePreviewAsync(1, "2026-12-20", null, null, null, default))).Should().Equal(PreviewKeys);
        Keys(Json(await OnCallPage(db, [Molecule]).OnGetJusticePreviewAsync(1, 0, "2026-12-20", null, null, default))).Should().Equal(PreviewKeys);
    }

    // ---- the period -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task FromAndTo_AreHonoured_AndACustomRangeIsCappedAt92Days()
    {
        using var w = World(out var instance, out _);
        w.Shift(1, TypeA, new DateOnly(2026, 1, 5), Desk);       // inside a 92-day cap that starts on 1 Jan
        w.Shift(1, TypeA, new DateOnly(2026, 6, 1), Desk);       // beyond it
        w.Save();
        using var db = w.NewDb();
        var page = ShiftsPage(db, [Molecule]);

        var one = Json(await page.OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 2), default));
        TotalOf(one, 1).Should().Be(1m, "a1 has one shift on 2 December");
        TotalOf(one, 2).Should().Be(1m);

        var capped = Json(await page.OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30), default));
        TotalOf(capped, 1).Should().Be(1m, "1 January .. 2 April: the January shift counts, the June one does not");
    }

    [Fact]
    public async Task MissingFromOrTo_FallsBackToTheCalendarsOwnRange_SameAsGivingThatRangeExplicitly()
    {
        using var w = World(out var instance, out _);
        w.Shift(1, TypeA, new DateOnly(2026, 12, 14), Desk);
        w.Shift(1, TypeA, new DateOnly(2026, 12, 21), Desk);     // after the week
        w.Save();
        using var db = w.NewDb();

        // the calendar shows the week of Sunday 13 December: 13 .. 19 December
        var page = ShiftsPage(db, [Molecule], viewMode: "week", start: "2026-12-13");
        var fallback = Json(await page.OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", null, null, default));
        var oneOfTwo = Json(await ShiftsPage(db, [Molecule], viewMode: "week", start: "2026-12-13")
            .OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", new DateOnly(2026, 12, 13), null, default));
        var explicitRange = Json(await ShiftsPage(db, [Molecule], viewMode: "week", start: "2026-12-13")
            .OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", new DateOnly(2026, 12, 13), new DateOnly(2026, 12, 19), default));

        TotalOf(fallback, 1).Should().Be(1m, "only the 14 December shift is in the visible week");
        fallback.GetRawText().Should().Be(explicitRange.GetRawText());
        oneOfTwo.GetRawText().Should().Be(explicitRange.GetRawText(), "a lone from (or to) is ignored: both or neither");
    }

    // ---- the Shifts hole --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Shifts_Preview_UsesTheShiftTypesJobType_AsEligibilityDoes()
    {
        using var w = World(out var instance, out _);
        using var db = w.NewDb();

        // the instance is a type-A shift: group = job type A people (a1 2 and a2 4 shifts: average 3.0), so a1 is in the pool
        var preview = Json(await ShiftsPage(db, [Molecule], viewMode: "month", start: "2026-12-01").OnGetJusticePreviewAsync(1, instance, null, null, default));

        preview.GetProperty("inPool").GetBoolean().Should().BeTrue();
        preview.GetProperty("totalBefore").GetDecimal().Should().Be(2m);
        preview.GetProperty("averageBefore").GetDecimal().Should().Be(3m);
    }

    [Fact]
    public async Task Shifts_TheCalendarsJobType_NamesTheGroupOfAnUntypedShiftType_OnlyWhenTheMoleculeOffersIt()
    {
        using var w = World(out _, out _);
        var untyped = w.EmptyInstance(TypeU, Hole, Desk, 1);
        w.Save();
        using var db = w.NewDb();

        // an untyped shift type with the calendar on job type A: group A (a1, a2: average 3.0)
        var withCalendar = Json(await ShiftsPage(db, [Molecule], viewMode: "month", start: "2026-12-01", jobTypeId: JobA).OnGetJusticePreviewAsync(1, untyped, null, null, default));
        withCalendar.GetProperty("averageBefore").GetDecimal().Should().Be(3m);
        withCalendar.GetProperty("inPool").GetBoolean().Should().BeTrue();

        // a job type id the molecule does not offer is ignored: the untyped shift type then has no group job type, so the pool is the whole
        // roster (a1, a2, n1) counting only untyped shifts (n1's single one): average 1/3, not job type A's 3.0
        var foreign = Json(await ShiftsPage(db, [Molecule], viewMode: "month", start: "2026-12-01", jobTypeId: 999).OnGetJusticePreviewAsync(1, untyped, null, null, default));
        foreign.GetProperty("averageBefore").GetDecimal().Should().BeApproximately(1m / 3m, 0.001m);
    }

    // ---- on-call ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnCall_TheCallersMoleculeInAnotherArea_AnswersOtherArea()
    {
        using var w = World(out _, out _);
        w.Seed.Areas.Add(new Area { Id = 2, ProjectId = 0, Name = "Elsewhere", DisplayName = "Elsewhere" });
        w.Save();
        using var db = w.NewDb();

        var result = Json(await OnCallPage(db, [Molecule], area: 2).OnGetJusticeEligibilityAsync("dutytype-0", "2026-12-20", null, null, default));
        Keys(result).Should().Equal("error");
        result.GetProperty("error").GetString().Should().Be("other_area");

        var preview = Json(await OnCallPage(db, [Molecule], area: 2).OnGetJusticePreviewAsync(1, 0, "2026-12-20", null, null, default));
        preview.GetProperty("error").GetString().Should().Be("other_area");
    }

    // ---- IDOR and malformed ids -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Shifts_AMoleculeTheViewerMayNotRead_IsForbidden_ForEligibilityAndPreview()
    {
        using var w = World(out var instance, out _);
        using var db = w.NewDb();
        var page = ShiftsPage(db, [OtherMolecule], molecule: Molecule);

        (await page.OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", null, null, default)).Should().BeOfType<ForbidResult>();
        (await page.OnGetJusticePreviewAsync(1, instance, null, null, default)).Should().BeOfType<ForbidResult>();
    }

    [Fact]
    public async Task Shifts_AnInstanceOfAnotherMolecule_IsForbidden_EvenWhenTheViewerMayReadThePageMolecule()
    {
        using var w = World(out _, out var otherInstance);
        using var db = w.NewDb();
        var page = ShiftsPage(db, [Molecule, OtherMolecule], molecule: Molecule);

        (await page.OnGetJusticeEligibilityAsync(null, otherInstance, "2026-12-20", null, null, default)).Should().BeOfType<ForbidResult>();
        (await page.OnGetJusticePreviewAsync(1, otherInstance, null, null, default)).Should().BeOfType<ForbidResult>();
    }

    [Fact]
    public async Task Chores_ATargetOfAnotherMolecule_IsForbidden_ForEligibilityAndPreview()
    {
        using var w = World(out _, out _);
        using var db = w.NewDb();
        var page = ChoresPage(db, [Molecule, OtherMolecule], molecule: Molecule);

        (await page.OnGetJusticeEligibilityAsync("user-21", "2026-12-20", null, null, default)).Should().BeOfType<ForbidResult>();
        (await page.OnGetJusticePreviewAsync(21, "2026-12-20", null, null, null, default)).Should().BeOfType<ForbidResult>();
    }

    /// <summary>
    /// Review round 1 (I1): the preview takes the candidate's <c>userId</c> from the query string. A viewer who may read Justice for ONE molecule must not read
    /// the figures of a person the helper would never list for that hole (the on-call day count reads the global duty table): the user has to be inside the
    /// hole's reach, the same people the eligibility list offers, and a person outside it is a 403 before the service is asked anything.
    /// </summary>
    [Theory]
    [InlineData(21, "a person of a desk of another molecule")]
    [InlineData(999, "nobody")]
    public async Task Shifts_Preview_AUserOutsideTheInstancesReach_IsForbidden(int userId, string why)
    {
        using var w = World(out var instance, out _);
        using var db = w.NewDb();

        (await ShiftsPage(db, [Molecule, OtherMolecule]).OnGetJusticePreviewAsync(userId, instance, null, null, default))
            .Should().BeOfType<ForbidResult>(why);
    }

    [Fact]
    public async Task Shifts_Preview_AReachableCandidate_StillAnswers200_WithTheContractedKeys()
    {
        using var w = World(out var instance, out _);
        using var db = w.NewDb();
        var page = ShiftsPage(db, [Molecule]);

        var listed = Json(await page.OnGetJusticeEligibilityAsync(null, instance, "2026-12-20", null, null, default)).GetProperty("candidates").EnumerateArray()
            .Select(c => c.GetProperty("userId").GetInt32()).ToList();
        listed.Should().NotBeEmpty();

        foreach (var userId in listed)
            Keys(Json(await ShiftsPage(db, [Molecule]).OnGetJusticePreviewAsync(userId, instance, null, null, default))).Should().Equal(PreviewKeys, "user {0} is a listed candidate", userId);
    }

    [Theory]
    [InlineData(21, "a person of a desk of another molecule")]
    [InlineData(999, "nobody")]
    public async Task OnCall_Preview_AUserOutsideTheMoleculesDesks_IsForbidden(int userId, string why)
    {
        using var w = World(out _, out _);
        using var db = w.NewDb();

        (await OnCallPage(db, [Molecule, OtherMolecule]).OnGetJusticePreviewAsync(userId, 0, "2026-12-20", null, null, default))
            .Should().BeOfType<ForbidResult>(why);
    }

    [Fact]
    public async Task OnCall_Preview_AReachableCandidate_StillAnswers200_WithTheContractedKeys()
    {
        using var w = World(out _, out _);
        using var db = w.NewDb();

        var listed = Json(await OnCallPage(db, [Molecule]).OnGetJusticeEligibilityAsync("dutytype-0", "2026-12-20", null, null, default)).GetProperty("candidates").EnumerateArray()
            .Select(c => c.GetProperty("userId").GetInt32()).ToList();
        listed.Should().NotBeEmpty();

        foreach (var userId in listed)
            Keys(Json(await OnCallPage(db, [Molecule]).OnGetJusticePreviewAsync(userId, 0, "2026-12-20", null, null, default))).Should().Equal(PreviewKeys, "user {0} is a listed candidate", userId);
    }

    [Fact]
    public async Task GarbageRowIds_AreABadRequest_NeverAnException()
    {
        using var w = World(out _, out _);
        using var db = w.NewDb();

        (await ChoresPage(db, [Molecule]).OnGetJusticeEligibilityAsync("dutytype-1", "2026-12-20", null, null, default)).Should().BeOfType<BadRequestObjectResult>();
        (await ChoresPage(db, [Molecule]).OnGetJusticeEligibilityAsync("user-abc", "2026-12-20", null, null, default)).Should().BeOfType<BadRequestObjectResult>();
        (await OnCallPage(db, [Molecule]).OnGetJusticeEligibilityAsync("user-1", "2026-12-20", null, null, default)).Should().BeOfType<BadRequestObjectResult>();
        (await OnCallPage(db, [Molecule]).OnGetJusticeEligibilityAsync("../..", "2026-12-20", null, null, default)).Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task Chores_Preview_AChoreTypeOfAnotherMolecule_IsIgnored_TheDefaultWeightApplies()
    {
        using var w = World(out _, out _);
        w.Seed.ChoreTypes.Add(new ChoreType { Id = 8, MoleculeId = OtherMolecule, Name = "Foreign", DisplayName = "Foreign", DefaultWeightMinutes = 60 });
        w.Seed.ChoreTypes.Add(new ChoreType { Id = 7, MoleculeId = Molecule, Name = "Own", DisplayName = "Own", DefaultWeightMinutes = 120 });
        w.Save();
        using var db = w.NewDb();
        var page = ChoresPage(db, [Molecule, OtherMolecule]);

        var foreign = Json(await page.OnGetJusticePreviewAsync(1, "2026-12-20", 8, null, null, default));
        var own = Json(await ChoresPage(db, [Molecule, OtherMolecule]).OnGetJusticePreviewAsync(1, "2026-12-20", 7, null, null, default));

        (foreign.GetProperty("totalAfter").GetDecimal() - foreign.GetProperty("totalBefore").GetDecimal()).Should().Be(480m);
        (own.GetProperty("totalAfter").GetDecimal() - own.GetProperty("totalBefore").GetDecimal()).Should().Be(120m);
    }
}
