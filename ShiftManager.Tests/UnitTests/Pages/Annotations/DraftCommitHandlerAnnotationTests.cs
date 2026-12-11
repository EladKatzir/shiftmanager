using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Services.Remediation;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-07 (PDR-05): the three Draft Mode commit handlers (Table, Chores, OnCall) accept <c>annotationResolutions</c>
/// while the annotation switch is on, answer an unresolved clash 409 <c>ANNOTATION_CLASHES</c> with the clash list, a
/// foreign changeId or a malformed list 400, and add the annotation summary to the response. With the switch off the
/// resolutions are ignored and the response is byte-for-byte what it was before FND-07.
/// </summary>
public sealed class DraftCommitHandlerAnnotationTests : IAsyncLifetime
{
    private const int Owner = 7;
    private SqliteDbContextFixture _fx = null!;
    private int _shiftsDraft, _choresDraft, _onCallDraft;
    private readonly Mock<IDraftLifecycle> _lifecycle = new();
    private bool _switchOn = true;

    public async Task InitializeAsync()
    {
        _fx = await SqliteDbContextFixture.CreateAsync();
        // Only the draft rows the handlers' ownership checks read are needed here (the lifecycle is a mock): their
        // owner/molecule/area references are not seeded, so this test's own connection skips the FK check.
        await _fx.Db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
        var drafts = new[]
        {
            new DraftSession { OwnerUserId = Owner, Surface = DraftSurface.Shifts, MoleculeId = 1, JobTypeId = 1, WeekStart = Day, WeekEnd = Day.AddDays(6), Status = DraftSessionStatus.Active },
            new DraftSession { OwnerUserId = Owner, Surface = DraftSurface.Chores, MoleculeId = 1, WeekStart = Day, WeekEnd = Day.AddDays(6), Status = DraftSessionStatus.Active },
            new DraftSession { OwnerUserId = Owner, Surface = DraftSurface.OnCall, AreaId = 1, WeekStart = Day, WeekEnd = Day.AddDays(6), Status = DraftSessionStatus.Active }
        };
        _fx.Db.DraftSessions.AddRange(drafts);
        await _fx.Db.SaveChangesAsync();
        (_shiftsDraft, _choresDraft, _onCallDraft) = (drafts[0].Id, drafts[1].Id, drafts[2].Id);
    }

    public async Task DisposeAsync() => await _fx.DisposeAsync();

    private static readonly DateOnly Day = new(2026, 12, 13);
    private static readonly int[] KeptFive = { 5 };
    private static readonly int[] ForeignIds = { 999 };

    private static readonly DraftCommitResult Plain = new(true,
        new[] { new CellRef(DraftSurface.Shifts, 3, Day, "Morning") },
        Array.Empty<CellRef>(), Array.Empty<CellRef>(), Array.Empty<DraftValidationIssue>(), new[] { "shifts-1-1" });

    private static readonly AnnotationClash SampleClash = new(41, DraftAnnotationOp.FreeTextSet,
        new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.DateHeader, Day, 0),
        new AnnotationLiveState("live text", 2, "Dana", new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), false),
        "draft text", false);

    // ---- page construction (only what the commit handlers touch is real) ------------------------------------------

    private IAnnotationFeature Feature()
    {
        var f = new Mock<IAnnotationFeature>();
        f.Setup(x => x.IsEnabledAsync()).ReturnsAsync(() => _switchOn);
        return f.Object;
    }

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var l = new Mock<IStringLocalizer<SharedResources>>();
        l.Setup(x => x[It.IsAny<string>()]).Returns((string k) => new LocalizedString(k, k));
        return l.Object;
    }

    private static T WithUser<T>(T page) where T : PageModel
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Owner.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "Test"))
        };
        page.PageContext = new PageContext { HttpContext = http };
        return page;
    }

    private TableModel Table() => WithUser(new TableModel(_fx.Db, Mock.Of<ICompanyContext>(), NullLogger<TableModel>.Instance,
        Mock.Of<IBusyUserService>(), Mock.Of<IShiftTypeCacheService>(), Mock.Of<IShiftProgramService>(),
        Mock.Of<IShiftAssignmentService>(), Mock.Of<ICalendarNotificationService>(), Mock.Of<IConcurrencyService>(),
        Mock.Of<IGrantService>(), Mock.Of<IJobTypeService>(), Mock.Of<ICompanyLocalizationService>(),
        Mock.Of<ITenantResolver>(), Localizer(), Mock.Of<IAuditLogService>(), Mock.Of<IDraftModeService>(),
        _lifecycle.Object, Mock.Of<IShiftTabService>(), Mock.Of<IFailureRemediationService>(), Mock.Of<IShiftAssignScope>(),
        Feature()));

    private ChoresModel Chores() => WithUser(new ChoresModel(_fx.Db, Mock.Of<IChoreService>(), Mock.Of<IChoreTypeService>(),
        Mock.Of<IChoreCategoryService>(), Mock.Of<IGrantService>(), Mock.Of<ICompanyContext>(), Localizer(),
        NullLogger<ChoresModel>.Instance, Mock.Of<ICalendarTextEntryService>(), Mock.Of<IShiftCalendarService>(),
        Mock.Of<IJusticeService>(), Mock.Of<IDraftChoreService>(), _lifecycle.Object, Feature()));

    private OnCallModel OnCall() => WithUser(new OnCallModel(_fx.Db, Mock.Of<IOnDutyService>(), Mock.Of<IGrantService>(),
        Mock.Of<ICompanyContext>(), Localizer(), NullLogger<OnCallModel>.Instance, Mock.Of<ICalendarTextEntryService>(),
        Mock.Of<IJusticeService>(), Mock.Of<IDraftDutyService>(), _lifecycle.Object, Feature()));

    /// <summary>Commits through one page, with <paramref name="resolutionsJson"/> as the request's
    /// <c>annotationResolutions</c> (null = absent).</summary>
    private Task<IActionResult> CommitAsync(string page, string? resolutionsJson)
    {
        JsonElement? resolutions = resolutionsJson is null ? null : JsonDocument.Parse(resolutionsJson).RootElement.Clone();
        return page switch
        {
            "table" => Table().OnPostCommitDraftAsync(new TableModel.DraftActionRequest
                { DraftSessionId = _shiftsDraft, AnnotationResolutions = resolutions }),
            "chores" => Chores().OnPostCommitChoreDraftAsync(new ChoresModel.DraftChoreActionRequest
                { DraftSessionId = _choresDraft, AnnotationResolutions = resolutions }),
            _ => OnCall().OnPostCommitDraftAsync(new OnCallModel.DraftActionRequest
                { DraftSessionId = _onCallDraft, AnnotationResolutions = resolutions })
        };
    }

    private static (int Status, JsonElement Body) Read(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        var text = json.SerializerSettings is JsonSerializerOptions o
            ? JsonSerializer.Serialize(json.Value, o)
            : JsonSerializer.Serialize(json.Value);
        return (json.StatusCode ?? 200, JsonDocument.Parse(text).RootElement.Clone());
    }

    // =================================================================================================================

    [Theory]
    [InlineData("table")]
    [InlineData("chores")]
    [InlineData("oncall")]
    public async Task AnUnresolvedClash_Is409AnnotationClashes_WithTheClashList(string page)
    {
        _lifecycle.Setup(l => l.CommitAsync(It.IsAny<int>(), Owner, It.IsAny<IReadOnlyList<AnnotationResolution>?>()))
            .ThrowsAsync(new AnnotationClashException(new[] { SampleClash }));

        var (status, body) = Read(await CommitAsync(page, null));

        status.Should().Be(409);
        body.GetProperty("success").GetBoolean().Should().BeFalse();
        body.GetProperty("error").GetString().Should().Be("ANNOTATION_CLASHES");
        var clash = body.GetProperty("clashes").EnumerateArray().Single();
        clash.GetProperty("changeId").GetInt32().Should().Be(41);
        clash.GetProperty("op").GetString().Should().Be("freeTextSet");
        clash.GetProperty("anchor").GetProperty("scope").GetString().Should().Be("shifts:1:1");
        clash.GetProperty("anchor").GetProperty("kind").GetString().Should().Be("header");
        clash.GetProperty("anchor").GetProperty("date").GetString().Should().Be("2026-12-13");
        clash.GetProperty("live").GetProperty("text").GetString().Should().Be("live text");
        clash.GetProperty("live").GetProperty("version").GetInt32().Should().Be(2);
        clash.GetProperty("live").GetProperty("updatedByName").GetString().Should().Be("Dana");
        clash.GetProperty("draft").GetProperty("text").GetString().Should().Be("draft text");
        clash.GetProperty("keepLiveOnly").GetBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData("table")]
    [InlineData("chores")]
    [InlineData("oncall")]
    public async Task ResolutionsAreParsed_AndPassedToTheLifecycle(string page)
    {
        IReadOnlyList<AnnotationResolution>? seen = null;
        _lifecycle.Setup(l => l.CommitAsync(It.IsAny<int>(), Owner, It.IsAny<IReadOnlyList<AnnotationResolution>?>()))
            .Callback<int, int, IReadOnlyList<AnnotationResolution>?>((_, _, r) => seen = r)
            .ReturnsAsync(Plain with { Annotations = new DraftAnnotationCommitSummary(1, 0, KeptFive, Array.Empty<RefusedAnnotation>(), Array.Empty<RefusedAnnotation>()) });

        var (status, body) = Read(await CommitAsync(page,
            """[{"changeId":4,"choice":"useDraft","liveVersion":3},{"changeId":5,"choice":"keepLive"}]"""));

        status.Should().Be(200);
        seen.Should().Equal(new AnnotationResolution(4, AnnotationResolutionChoice.UseDraft, 3),
            new AnnotationResolution(5, AnnotationResolutionChoice.KeepLive));
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        body.GetProperty("annotationsApplied").GetInt32().Should().Be(1);
        body.GetProperty("annotationsNotPublished").GetInt32().Should().Be(0);
        body.GetProperty("annotationsKeptLive").EnumerateArray().Select(e => e.GetInt32()).Should().Equal(5);
        body.GetProperty("annotationsUnauthorized").GetArrayLength().Should().Be(0);
        body.GetProperty("annotationsRejected").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("chores")]
    [InlineData("oncall")]
    public async Task AForeignChangeId_Is400_WithTheIds(string page)
    {
        _lifecycle.Setup(l => l.CommitAsync(It.IsAny<int>(), Owner, It.IsAny<IReadOnlyList<AnnotationResolution>?>()))
            .ThrowsAsync(new AnnotationResolutionException(ForeignIds));

        var (status, body) = Read(await CommitAsync(page, """[{"changeId":999,"choice":"keepLive"}]"""));

        status.Should().Be(400);
        body.GetProperty("success").GetBoolean().Should().BeFalse();
        body.GetProperty("error").GetString().Should().Be("INVALID_ANNOTATION_RESOLUTIONS");
        body.GetProperty("changeIds").EnumerateArray().Select(e => e.GetInt32()).Should().Equal(999);
    }

    [Theory]
    [InlineData("table", """[{"changeId":1,"choice":"maybe"}]""")]
    [InlineData("chores", """[{"changeId":0,"choice":"keepLive"}]""")]
    [InlineData("oncall", """{"changeId":1}""")]
    [InlineData("table", """[{"changeId":1,"choice":1}]""")]
    [InlineData("table", """[{"changeId":1,"choice":"useDraft"}]""")]
    [InlineData("chores", """[{"changeId":1,"choice":"useDraft","liveVersion":null}]""")]
    [InlineData("oncall", """[{"changeId":1,"choice":"useDraft"}]""")]
    [InlineData("oncall", """[{"changeId":1,"choice":"useDraft","liveVersion":-1}]""")]
    public async Task AMalformedResolutionList_Is400_AndNothingIsCommitted(string page, string json)
    {
        var (status, body) = Read(await CommitAsync(page, json));

        status.Should().Be(400);
        body.GetProperty("error").GetString().Should().Be("INVALID_ANNOTATION_RESOLUTIONS");
        _lifecycle.Verify(l => l.CommitAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<IReadOnlyList<AnnotationResolution>?>()), Times.Never);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("chores")]
    [InlineData("oncall")]
    public async Task SwitchOff_ResolutionsAreIgnored_AndTheResponseIsThePreFnd07Shape(string page)
    {
        _switchOn = false;
        IReadOnlyList<AnnotationResolution>? seen = new List<AnnotationResolution>();
        _lifecycle.Setup(l => l.CommitAsync(It.IsAny<int>(), Owner, It.IsAny<IReadOnlyList<AnnotationResolution>?>()))
            .Callback<int, int, IReadOnlyList<AnnotationResolution>?>((_, _, r) => seen = r)
            .ReturnsAsync(Plain);

        var (status, body) = Read(await CommitAsync(page, """[{"changeId":1,"choice":"nonsense"}]"""));

        status.Should().Be(200, "with the switch off a malformed list is ignored, never a 400");
        seen.Should().BeNull();
        body.EnumerateObject().Select(p => p.Name).Should().Equal(
            "success", "applied", "appliedCount", "skipped", "unauthorized", "issues", "notifiedGroups");
        body.GetProperty("appliedCount").GetInt32().Should().Be(1);
        body.GetProperty("applied")[0].GetProperty("date").GetString().Should().Be("2026-12-13");
    }

    [Theory]
    [InlineData("table")]
    [InlineData("chores")]
    [InlineData("oncall")]
    public async Task SwitchOff_StagedAnnotationsDropped_AreReportedAsNotPublished(string page)
    {
        _switchOn = false;
        _lifecycle.Setup(l => l.CommitAsync(It.IsAny<int>(), Owner, It.IsAny<IReadOnlyList<AnnotationResolution>?>()))
            .ReturnsAsync(Plain with { Annotations = new DraftAnnotationCommitSummary(0, 3, Array.Empty<int>(), Array.Empty<RefusedAnnotation>(), Array.Empty<RefusedAnnotation>()) });

        var (status, body) = Read(await CommitAsync(page, null));

        status.Should().Be(200);
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        body.GetProperty("annotationsNotPublished").GetInt32().Should().Be(3);
        body.GetProperty("annotationsApplied").GetInt32().Should().Be(0);
    }
}
