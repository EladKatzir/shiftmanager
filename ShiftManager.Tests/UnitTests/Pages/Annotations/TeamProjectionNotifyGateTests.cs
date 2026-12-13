using System.Globalization;
using FluentAssertions;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-04 fix round (SEC-1 audit of the Cell Notes routes): the LEG-04 routes (NotifyPreview, Notify) are the only Cell Notes
/// endpoints the SEC-1 suites did not probe. For a Team-only viewer a person the Team page does not list must answer exactly
/// as an unknown id (and as a listed person: a Team projection is read-only, so nothing is sent for anybody).
/// </summary>
public sealed class TeamProjectionNotifyGateTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;
    private const int Nobody = 987654;

    private H _h = null!;
    private AnnotationNotifyTestKit _kit = null!;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        _kit = new AnnotationNotifyTestKit();
        foreach (var person in new[] { W.Alice, W.Ina, W.Rina })
            await _h.CreateNoteAsync(H.Person(H.OverviewDesk1, person), "SECRET-" + person, W.PEmployee);
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private AnnotationNotifyService NotifyFor(AnnotationEndpointServices s) =>
        _kit.Build(s.Db, s.Authorizer, s.Audit, new W.FixedTenant(W.Desk2));

    private static string Blank(string body, int id) => body.Replace("\"target\":" + id.ToString(CultureInfo.InvariantCulture), "\"target\":0");

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    public async Task NotifyPreview_ATeamViewer_ReadsAHiddenPerson_ExactlyAsAnUnknownId(int hidden)
    {
        var a = await _h.GetAsync(TeamViewer, H.CellQuery(H.Person(H.OverviewDesk1, hidden)),
            s => new NotifyPreviewModel(s, NotifyFor(s)), m => m.OnGetAsync());
        var b = await _h.GetAsync(TeamViewer, H.CellQuery(H.Person(H.OverviewDesk1, Nobody)),
            s => new NotifyPreviewModel(s, NotifyFor(s)), m => m.OnGetAsync());

        H.StatusOf(a).Should().Be(H.StatusOf(b));
        a.GetType().Should().Be(b.GetType());
        if (a is Microsoft.AspNetCore.Mvc.JsonResult)
            Blank(H.JsonOf(a).GetRawText(), hidden).Should().Be(Blank(H.JsonOf(b).GetRawText(), Nobody));
        _kit.Mail.Should().BeEmpty();
    }

    [Fact]
    public async Task NotifyPreview_ATeamViewer_WithAHiddenPersonsNoteId_IsExactlyAnUnknownNoteId()
    {
        var hiddenNote = _h.World.Db.CalendarCellNotes.Where(n => n.SubjectUserId == W.Ina).Select(n => n.Id).Single();
        string Q(int id) => H.CellQuery(H.Person(H.OverviewDesk1, W.Ina)) + "&noteId=" + id.ToString(CultureInfo.InvariantCulture);

        var a = await _h.GetAsync(TeamViewer, Q(hiddenNote), s => new NotifyPreviewModel(s, NotifyFor(s)), m => m.OnGetAsync());
        var b = await _h.GetAsync(TeamViewer, Q(Nobody), s => new NotifyPreviewModel(s, NotifyFor(s)), m => m.OnGetAsync());

        H.StatusOf(a).Should().Be(H.StatusOf(b));
        a.GetType().Should().Be(b.GetType());
    }
}
