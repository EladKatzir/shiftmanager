using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// SEC-1: GET CellFragment on a Team projection. The fragment is the server-rendered annotation layer of ONE person's day
/// (their Free Text and notes, as HTML), so a person the Team page does not list must come back exactly as a person with
/// nothing stored: <c>{ version: 0, html: "", indicators: [{ rowId, hasAnnotations: false }] }</c>. Same viewer and people as
/// <see cref="TeamProjectionReadGateTests"/>; this class needs the Razor host that renders the real partial.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class TeamProjectionCellFragmentGateTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;
    private const int DeskMember = W.PEmployee;
    private const int Nobody = 987654;

    private static readonly CalendarRef Desk1 = H.OverviewDesk1;
    private static readonly int[] Listed = { W.Alice, W.Carol };
    private static readonly int[] Hidden = { W.Ina, W.Rina, W.Mila, W.Bob };

    private readonly RazorPartialRenderer _host;
    private IServiceScope _scope = null!;
    private ICellAnnotationHtmlRenderer _renderer = null!;
    private DraftAnnotationTestKit _kit = null!;

    public TeamProjectionCellFragmentGateTests(RazorPartialRenderer host)
    {
        _host = host;
        English();
    }

    private static void English() => CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;

    private H _h => _kit.H;

    public async Task InitializeAsync()
    {
        _scope = _host.Services.CreateScope();
        _renderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
        _kit = await DraftAnnotationTestKit.CreateAsync();
        foreach (var person in Listed.Concat(Hidden))
        {
            var anchor = H.Person(Desk1, person);
            await _h.SaveFreeTextAsync(anchor, FreeTextOf(person), 0, W.PEmployee);
            await _h.CreateNoteAsync(anchor, NoteOf(person), W.PEmployee);
        }
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        _scope.Dispose();
        return Task.CompletedTask;
    }

    private static string FreeTextOf(int person) => "FT-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private static string NoteOf(int person) => "NOTE-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private sealed record Probe(int Status, string? ContentType, string Body, string Headers)
    {
        /// <summary>The caller's own echo of the target (<c>rowId: "user-N"</c>) blanked.</summary>
        public Probe WithoutEchoOf(int target) =>
            this with { Body = Regex.Replace(Body, "user-" + target.ToString(CultureInfo.InvariantCulture) + "(?!\\d)", "user-0") };
    }

    private async Task<Probe> FragmentAsync(int viewer, int person, string extra = "")
    {
        English();
        using var caller = _h.World.As(viewer);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(H.CellQuery(H.Person(Desk1, person)) + extra);
        var services = _h.ServicesFor(caller);
        var page = new CellFragmentModel(services, _renderer, DraftAnnotationTestKit.Staging(services))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        var result = await page.OnGetAsync();
        return new Probe(H.StatusOf(result), (result as JsonResult)?.ContentType,
            result is JsonResult ? H.JsonOf(result).GetRawText() : string.Empty,
            string.Join("|", caller.Http.Response.Headers.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => h.Key + "=" + h.Value)));
    }

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    [InlineData(W.Mila)]
    [InlineData(W.Bob)]
    public async Task ATeamViewer_IsGivenTheFragmentOfAHiddenPerson_ExactlyAsOfAnUnknownId(int hidden)
    {
        var unknown = (await FragmentAsync(TeamViewer, Nobody)).WithoutEchoOf(Nobody);
        unknown.Status.Should().Be(200);
        JsonDocument.Parse(unknown.Body).RootElement.GetProperty("html").GetString().Should().BeEmpty("the premise: nothing stored, nothing drawn");

        var probe = await FragmentAsync(TeamViewer, hidden);

        probe.Body.Should().NotContain(FreeTextOf(hidden)).And.NotContain(NoteOf(hidden));
        probe.WithoutEchoOf(hidden).Should().Be(unknown);
    }

    [Fact]
    public async Task ATeamViewer_IsGivenTheFragmentOfAMemberWhoseJobTypeIsOfAnotherMolecule_ExactlyAsOfAnUnknownId()
    {
        _h.World.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Carol).JobTypeId = W.P2Job;
        await _h.World.Db.SaveChangesAsync();
        _h.World.Db.ChangeTracker.Clear();

        var probe = await FragmentAsync(TeamViewer, W.Carol);

        probe.Body.Should().NotContain(FreeTextOf(W.Carol)).And.NotContain(NoteOf(W.Carol));
        probe.WithoutEchoOf(W.Carol).Should().Be((await FragmentAsync(TeamViewer, Nobody)).WithoutEchoOf(Nobody));
    }

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Carol)]
    public async Task ATeamViewer_StillGetsTheFragmentOfAListedPerson(int listed)
    {
        var probe = await FragmentAsync(TeamViewer, listed);

        probe.Status.Should().Be(200);
        var html = JsonDocument.Parse(probe.Body).RootElement.GetProperty("html").GetString()!;
        html.Should().Contain(FreeTextOf(listed));
        JsonDocument.Parse(probe.Body).RootElement.GetProperty("indicators")[0].GetProperty("hasAnnotations").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData(DeskMember, W.Ina)]
    [InlineData(DeskMember, W.Rina)]
    [InlineData(W.PLead, W.Ina)]
    public async Task TheDesksOwnViewers_StillGetTheFragmentOfAnInactiveOrJobTypelessMember(int viewer, int member)
    {
        var probe = await FragmentAsync(viewer, member);

        probe.Status.Should().Be(200);
        JsonDocument.Parse(probe.Body).RootElement.GetProperty("html").GetString().Should().Contain(FreeTextOf(member));
    }
}
