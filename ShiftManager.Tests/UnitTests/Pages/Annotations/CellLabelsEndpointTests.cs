using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-04: <c>GET /Api/Calendar/Annotations/CellLabels?scope&amp;kind&amp;date&amp;target</c> — the calendar, level, date and
/// row of a cell for the Cell Notes panel. Same order as every annotation read: switch 404 → caller 401 → anchor 400 →
/// resolver 404 → cannot read the cell 404 (the same answer as a missing calendar: no title leaks). A GET that writes nothing.
/// </summary>
public sealed class CellLabelsEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> GetAsync(int userId, string query, int? switchedDesk = null) =>
        _h.GetAsync(userId, query, s => new CellLabelsModel(s, Labels(s)), p => p.OnGetAsync(), switchedDesk);

    private Task<IActionResult> GetAsync(int userId, CellAnchor anchor, int? switchedDesk = null) =>
        GetAsync(userId, H.CellQuery(anchor), switchedDesk);

    /// <summary>The real label service over the request's own context and validator (what DI builds); the shift-type
    /// name resolver is a mock, so the tenant it is asked with does not matter here (CellLabelServiceTests pins it).</summary>
    private static ICellLabelService Labels(AnnotationEndpointServices services)
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return new CellLabelService(services.Db, services.Validator, W.JobTypes(services.Db), names.Object,
            new W.FixedTenant(W.Desk1), localizer.Object);
    }


    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        _h.SwitchOn = false;

        H.StatusOf(await GetAsync(W.PEmployee, H.Header(H.ShiftsM1))).Should().Be(404);
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_AndSkipsAntiforgery()
    {
        typeof(CellLabelsModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(CellLabelsModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task ACallerWithoutAUserId_Is401()
    {
        var result = await _h.AnonymousAsync(null, H.CellQuery(H.Header(H.ShiftsM1)),
            s => new CellLabelsModel(s, Labels(s)), p => p.OnGetAsync());

        H.StatusOf(result).Should().Be(401);
    }

    [Fact]
    public async Task AReader_GetsTheLabelsOfTheCell()
    {
        var result = await GetAsync(W.PEmployee, H.Person(H.ShiftsM1, W.PEmployee));

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("calendar").GetString().Should().Be("ShiftsCalendar - M1 / Alhut");
        json.GetProperty("level").GetString().Should().Be("Calendar_Tab_All");
        json.GetProperty("date").GetString().Should().NotBeNullOrWhiteSpace();
        json.GetProperty("row").GetString().Should().Be("User 50");
        json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(new[] { "calendar", "level", "date", "row" },
            "nothing else leaks: no note text, no counts, no ids");
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task APersonWhoIsNotOnTheRoster_IsReadAsACell_ButNeverNamed()
    {
        // Like GET Cell, which reads a stale cell (a note can outlive its roster row): the cell answers, the row stays unnamed.
        var result = await GetAsync(W.PEmployee, H.Person(H.ShiftsM1, W.Pat));

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("row").GetString().Should().Be("CellNotes_RowUnavailable", "a user of another Project is no roster member of this calendar");
        H.JsonOf(result).GetProperty("calendar").GetString().Should().Be("ShiftsCalendar - M1 / Alhut");
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task CrossMolecule_CrossDesk_AndCrossProject_Are404_AndNameNothing()
    {
        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, H.Header(H.ShiftsM1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, H.Header(H.OverviewDesk1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.PP2Manager, H.Header(H.ShiftsM1))).Should().Be(404);
        H.StatusOf(await GetAsync(W.Owner, H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job)))).Should().Be(404);
    }

    [Theory]
    [InlineData("?scope=shifts:1:1&kind=duty&date=2026-12-13&target=0", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=4", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-13-40&target=0", "INVALID_DATE")]
    [InlineData("?kind=header&date=2026-12-13&target=0", "INVALID_SCOPE")]
    [InlineData("?scope=shifts:1:1&scope=shifts:1:2&kind=header&date=2026-12-13&target=0", "INVALID_SCOPE")]
    public async Task AMalformedQuery_Is400(string query, string error)
    {
        H.ShouldBeBadRequest(await GetAsync(W.PEmployee, query), error);
    }

    // ---- fix round 1, S-M2: the labels are read only AFTER the resolver and the read check (strict mocks) -------------------------

    private Task<IActionResult> GetWithAsync(int userId, string query, ICellLabelService labels) =>
        _h.GetAsync(userId, query, s => new CellLabelsModel(s, labels), p => p.OnGetAsync());

    [Fact]
    public async Task NothingIsAskedOfTheLabelService_WhenTheRequestIsRefusedBeforeTheLabels()
    {
        var labels = new Mock<ICellLabelService>(MockBehavior.Strict);          // any call at all throws
        var header = H.CellQuery(H.Header(H.ShiftsM1));

        H.StatusOf(await GetWithAsync(W.PP2Manager, header, labels.Object)).Should().Be(404, "another Project: the resolver says no");
        H.StatusOf(await GetWithAsync(W.POtherMoleculeAdmin, header, labels.Object)).Should().Be(404, "another molecule");
        H.StatusOf(await GetWithAsync(W.POtherMoleculeAdmin, H.CellQuery(H.Header(H.OverviewDesk1)), labels.Object)).Should().Be(404, "another desk");
        H.StatusOf(await GetWithAsync(W.PEmployee, "?scope=nonsense&kind=header&date=2026-12-13&target=0", labels.Object)).Should().Be(400);
        H.StatusOf(await GetWithAsync(W.PEmployee, "?scope=shifts:1:1&kind=duty&date=2026-12-13&target=0", labels.Object)).Should().Be(400);
        var anonymous = await _h.AnonymousAsync(null, header, s => new CellLabelsModel(s, labels.Object), p => p.OnGetAsync());
        H.StatusOf(anonymous).Should().Be(401);
        _h.SwitchOn = false;
        H.StatusOf(await GetWithAsync(W.PEmployee, header, labels.Object)).Should().Be(404, "switch off");

        labels.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheLabelService_IsGivenTheContextTheResolverReturnedForTheCaller_NotOneBuiltFromTheRequest()
    {
        CalendarContext? seen = null;
        var labels = new Mock<ICellLabelService>(MockBehavior.Strict);
        labels.Setup(l => l.GetLabelsAsync(It.IsAny<CellAnchor>(), It.IsAny<CalendarContext>()))
            .Callback<CellAnchor, CalendarContext>((_, context) => seen = context)
            .ReturnsAsync(new CellLabels("c", "l", "d", "r"));

        var result = await GetWithAsync(W.POtherDeskDirector, H.CellQuery(H.Person(H.OverviewDesk1, W.Alice)), labels.Object);

        H.StatusOf(result).Should().Be(200);
        seen.Should().NotBeNull();
        seen!.CanView.Should().BeTrue();
        seen.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection, "the context is the resolver's: Desk1 is a Team projection for this viewer");
        seen.Ref!.ScopeKey.Should().Be("overview:1");
        labels.Verify(l => l.GetLabelsAsync(It.IsAny<CellAnchor>(), It.IsAny<CalendarContext>()), Times.Once);
    }

    // ---- fix round 1, S-I2: the Team projection is no name oracle --------------------------------------------------------------

    [Fact]
    public async Task ATeamOnlyViewer_GetsTheSameAnswer_ForAHiddenPersonAsForAPersonWhoDoesNotExist()
    {
        // Ina: inactive. Rina: no job type. Mila: a Mil account. Bob: another desk. 9999: nobody. Carol: a person the Team page shows.
        string Row(IActionResult result) => H.JsonOf(result).GetProperty("row").GetString()!;
        var unknown = await GetAsync(W.POtherDeskDirector, H.Person(H.OverviewDesk1, 9999));
        H.StatusOf(unknown).Should().Be(200, "the cell itself is readable on a Team projection");

        foreach (var hidden in new[] { W.Ina, W.Rina, W.Mila, W.Bob })
        {
            var result = await GetAsync(W.POtherDeskDirector, H.Person(H.OverviewDesk1, hidden));

            H.StatusOf(result).Should().Be(200);
            H.JsonOf(result).GetRawText().Should().Be(H.JsonOf(unknown).GetRawText(), "user " + hidden + " must not be told apart from nobody");
            Row(result).Should().Be("CellNotes_RowUnavailable");
        }

        Row(await GetAsync(W.POtherDeskDirector, H.Person(H.OverviewDesk1, W.Alice))).Should().Be("User 20");
    }
}
