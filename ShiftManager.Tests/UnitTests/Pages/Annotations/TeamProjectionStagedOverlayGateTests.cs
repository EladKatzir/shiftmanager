using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// TM-01 (carried from the OV-01 re-review, N-4): the Draft staged overlay of <c>GET CellFragment</c> and <c>GET Cell</c>
/// (<c>draftSessionId</c>) is drawn from the CALLER's own staged rows of the asked cell. It used to bypass the SEC-1 roster gate:
/// a Team-only viewer (a Team projection, <see cref="W.POtherDeskDirector"/> on Desk1's Overview) whose own draft holds a staged
/// value for a person the Team page does not list got that value back, while the live read of the same cell is answered "empty,
/// as for an unknown id". The two reads must agree: a hidden person is an unknown id, staged values included.
///
/// <para>Overview has no draft of its own (<see cref="DraftAnnotationStaging"/> writes none), so the staged rows here are inserted
/// raw — what a draft that predates a change of the viewer's desk, or a crafted row, would hold. FX-6 (TM-01 review M-4): this is
/// DEFENSE IN DEPTH against a future change, not a closed live hole - all four staging entry points call <c>IsInDraft</c>, which needs
/// the anchor to lie on the draft's own Shifts / Chores / On-Call calendar, and <c>DraftCalendarOf</c> never yields Overview, so no
/// current path creates such a row. (<c>Draft/Changes</c> and <c>Draft/CommitPreview</c> list the owner's whole session without this
/// gate; safe for the same reason, and they need it the day Overview drafts are allowed.) Same people as
/// <see cref="TeamProjectionReadGateTests"/>: Alice is listed; Ina (inactive), Rina (no job type), Mila (Mil) and Bob (Desk2) are
/// hidden; <see cref="Nobody"/> does not exist and holds no staged row.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class TeamProjectionStagedOverlayGateTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;
    private const int Nobody = 987654;

    private static readonly CalendarRef Desk1 = H.OverviewDesk1;
    private static readonly int[] Hidden = { W.Ina, W.Rina, W.Mila, W.Bob };

    private readonly RazorPartialRenderer _host;
    private IServiceScope _scope = null!;
    private ICellAnnotationHtmlRenderer _renderer = null!;
    private DraftAnnotationTestKit _kit = null!;
    private int _session;

    public TeamProjectionStagedOverlayGateTests(RazorPartialRenderer host)
    {
        _host = host;
        English();
    }

    private static void English() => System.Globalization.CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;

    private H _h => _kit.H;

    public async Task InitializeAsync()
    {
        _scope = _host.Services.CreateScope();
        _renderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
        _kit = await DraftAnnotationTestKit.CreateAsync();
        _session = await _kit.AddSessionAsync(TeamViewer);
        foreach (var person in Hidden.Append(W.Alice))
        {
            _h.World.Db.DraftAnnotationChanges.Add(new DraftAnnotationChange
            {
                DraftSessionId = _session,
                Op = DraftAnnotationOp.FreeTextSet,
                ScopeKey = Desk1.ScopeKey,
                CalendarKey = Desk1.CalendarKey,
                CalendarKind = AnnotationCalendarKind.Overview,
                DeskCompanyId = W.Desk1,
                AnchorKind = AnnotationAnchorKind.PersonDay,
                Date = W.D,
                TargetId = person,
                SubjectUserId = person,
                Text = StagedOf(person),
                BaseVersion = 0,
                UpdatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc)
            });
        }
        await _h.World.Db.SaveChangesAsync();
        _h.World.Db.ChangeTracker.Clear();
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        _scope.Dispose();
        return Task.CompletedTask;
    }

    private static string StagedOf(int person) => "STAGED-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private sealed record Probe(int Status, string Body)
    {
        public Probe WithoutEchoOf(int target)
        {
            var id = target.ToString(CultureInfo.InvariantCulture);
            var body = Regex.Replace(Body, "\"target\":" + id + "(?!\\d)", "\"target\":0");
            body = Regex.Replace(body, "user-" + id + "(?!\\d)", "user-0");
            return this with { Body = body };
        }
    }

    private async Task<Probe> FragmentAsync(int person)
    {
        English();
        using var caller = _h.World.As(TeamViewer);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(H.CellQuery(H.Person(Desk1, person)) + $"&draftSessionId={_session}");
        var services = _h.ServicesFor(caller);
        var page = new CellFragmentModel(services, _renderer, DraftAnnotationTestKit.Staging(services))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        var result = await page.OnGetAsync();
        return new Probe(H.StatusOf(result), result is JsonResult ? H.JsonOf(result).GetRawText() : string.Empty);
    }

    private async Task<Probe> CellAsync(int person)
    {
        English();
        using var caller = _h.World.As(TeamViewer);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(H.CellQuery(H.Person(Desk1, person)) + $"&draftSessionId={_session}");
        var services = _h.ServicesFor(caller);
        var page = new CellModel(services, DraftAnnotationTestKit.Staging(services))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        var result = await page.OnGetAsync();
        return new Probe(H.StatusOf(result), result is JsonResult ? H.JsonOf(result).GetRawText() : string.Empty);
    }

    [Fact]
    public async Task ThePositiveControl_AListedPersonsStagedValue_IsDrawnByTheFragmentAndReadByTheCell()
    {
        var fragment = await FragmentAsync(W.Alice);
        fragment.Status.Should().Be(200);
        JsonDocument.Parse(fragment.Body).RootElement.GetProperty("html").GetString().Should().Contain(StagedOf(W.Alice),
            "the overlay is the caller's own staged value: the control that proves the harness sees staged rows");

        var cell = await CellAsync(W.Alice);
        cell.Body.Should().Contain(StagedOf(W.Alice));
    }

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    [InlineData(W.Mila)]
    [InlineData(W.Bob)]
    public async Task CellFragment_OfAHiddenPerson_IsTheFragmentOfAnUnknownId_StagedValuesIncluded(int hidden)
    {
        var unknown = (await FragmentAsync(Nobody)).WithoutEchoOf(Nobody);
        JsonDocument.Parse(unknown.Body).RootElement.GetProperty("html").GetString().Should().BeEmpty("the premise: nothing stored, nothing staged");

        var probe = await FragmentAsync(hidden);

        probe.Body.Should().NotContain(StagedOf(hidden), "the Team-only viewer must not learn a hidden person's staged value");
        probe.WithoutEchoOf(hidden).Should().Be(unknown);
    }

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    [InlineData(W.Mila)]
    [InlineData(W.Bob)]
    public async Task Cell_OfAHiddenPerson_IsTheCellOfAnUnknownId_StagedValuesIncluded(int hidden)
    {
        var unknown = (await CellAsync(Nobody)).WithoutEchoOf(Nobody);

        var probe = await CellAsync(hidden);

        probe.Body.Should().NotContain(StagedOf(hidden), "GET Cell with a draftSessionId must not hand the staged value of a hidden person back");
        probe.WithoutEchoOf(hidden).Should().Be(unknown);
    }
}
