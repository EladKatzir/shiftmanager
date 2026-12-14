using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Pages.Api.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-6 (FX-1 re-review m-1): the forged-switcher-cookie rows of <see cref="DataEndpointBoundTests"/> use callers with NO
/// <c>MemberCompanyIds</c> claim, so they pin only the "claim absent" branch of <c>TenantResolver</c>. This pins the other branch:
/// a MEMBER of {home, Desk7} (the claim is present) whose <c>member_selected_company</c> cookie names a desk that is not in the claim
/// (Desk3, Desk4). The cookie is ignored: the active desk stays the one the claim allows, the forged desk is the unauthorized answer,
/// and both the login desk and the legitimately switched desk still answer.
/// </summary>
public sealed class ForgedCookieWithMembershipClaimTests : IAsyncLifetime
{
    private const string Start = "2026-12-13", End = "2026-12-19";

    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static GetOverviewDataModel OverviewModel(W.Caller caller)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string key) => new LocalizedString(key, key));
        var textEntry = new Mock<ICalendarTextEntryService>();
        textEntry.Setup(s => s.GetOverviewNotesForCompanyAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), string>());
        textEntry.Setup(s => s.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, ShiftManager.Models.CalendarTextEntryType EntryType, int CompanyId)>>());
        return new GetOverviewDataModel(textEntry.Object, caller.Tenant, caller.Db,
            NullLogger<GetOverviewDataModel>.Instance, localizer.Object)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
    }

    private static int StatusOf(IActionResult result) => result.Should().BeOfType<JsonResult>().Subject.StatusCode ?? 200;

    private static string BodyOf(IActionResult result) => JsonSerializer.Serialize(((JsonResult)result).Value);

    [Theory]
    [InlineData(W.Desk3)]
    [InlineData(W.Desk4)]
    public async Task AMemberWithAClaim_WhoseCookieNamesADeskOutsideIt_GetsTheForgedDeskDenied_AndTheirOwnDesksStillAnswered(int forgedDesk)
    {
        // The claim of this caller is "home,Desk7" (World.As builds it for a switched member); the cookie is then replaced by the forgery.
        using var caller = _world.As(W.MultiDesk, switchedDesk: W.Desk7);
        caller.Http.User.FindFirst("MemberCompanyIds")!.Value.Should().Contain(W.Desk7.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "the membership claim IS present: this is the branch the claim-less rows do not reach");
        caller.Http.Request.Headers["Cookie"] = $"member_selected_company={forgedDesk}";

        var forged = await OverviewModel(caller).OnGetAsync(forgedDesk, Start, End);
        StatusOf(forged).Should().Be(403);
        BodyOf(forged).Should().Contain("\"success\":false").And.Contain("\"message\":\"Access denied\"");

        // the forged cookie named no member desk, so the active desk is the login desk: it answers
        var home = await OverviewModel(caller).OnGetAsync(W.HomeDeskOf(W.MultiDesk), Start, End);
        StatusOf(home).Should().Be(200, BodyOf(home));

        // and the desk the claim lists is still reachable by a cookie that names it (a fresh request: the resolver is per request)
        using var legitimate = _world.As(W.MultiDesk, switchedDesk: W.Desk7);
        var switched = await OverviewModel(legitimate).OnGetAsync(W.Desk7, Start, End);
        StatusOf(switched).Should().Be(200, BodyOf(switched));
    }
}
