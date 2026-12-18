using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Middleware;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Moq;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11 B1: an ADFS (Griffin) sign-in leaves ONE audit row, whichever way it ends. A sign-in that works writes <c>LoginSucceeded</c>
/// naming the person (the person is actor and subject, the row sits on the desk of their <c>CompanyId</c> claim). Every other outcome
/// writes <c>LoginFailed</c>: for a refused person the callback can identify (a deactivated account) it names them; for everything
/// else it writes "Failed ADFS sign-in for an unknown account" under the lowest desk with the caller's address in <c>Details</c>. No
/// row ever holds the token, the e-mail or a claim. The per-request re-authentication in <c>GriffinAuthenticationMiddleware</c> is not a
/// sign-in and writes nothing. The callback page is the real one (<see cref="GriffinAuditKit"/>); the Griffin service is a double.
/// </summary>
public sealed class AuditCoverageGriffinTests : IDisposable
{
    private readonly GriffinAuditKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private static string AllFields(RecordedAudit row)
        => string.Join("|", row.Action, row.EntityType, row.EntityId, row.Description, row.Details, row.SubjectUserId, row.CompanyId, row.ActorId);

    private RecordedAudit TheUnknownAccountRow()
    {
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginFailed");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().BeNull();
        row.Description.Should().Be("Failed ADFS sign-in for an unknown account");
        row.Details.Should().Be("FromIp=10.0.0.5");
        row.SubjectUserId.Should().BeNull();
        row.ActorId.Should().BeNull("nobody is signed in");
        row.CompanyId.Should().Be(1, "an unknown account has no desk: the row goes under the lowest desk");
        return row;
    }

    [Fact]
    public async Task ASignInThatWorks_WritesOneLoginSucceededRow_ForThatPerson_OnTheDeskOfTheirClaim()
    {
        _kit.AddUser(12, "Dana Levi", companyId: 1);
        _kit.AuthenticationSucceeds(GriffinAuditKit.PrincipalOf(12, "Dana Levi", deskClaim: 3));

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Home/Index");
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginSucceeded");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(12);
        row.Description.Should().Be("Signed in with ADFS as Dana Levi (12)");
        row.SubjectUserId.Should().Be(12);
        row.CompanyId.Should().Be(3);
        row.ActorId.Should().Be(12, "the person is the actor of their own sign-in");
    }

    [Fact]
    public async Task ASignInThatWorks_WithoutADeskClaim_WritesTheRowWithNoDesk_SoTheServiceChoosesTheDesk()
    {
        _kit.AddUser(12, "Dana Levi", companyId: 1);
        _kit.AuthenticationSucceeds(GriffinAuditKit.PrincipalOf(12, "Dana Levi", deskClaim: null));

        await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginSucceeded");
        row.CompanyId.Should().BeNull("with no desk claim the entry names no desk (a 0 would be dropped by the audit service)");
    }

    [Fact]
    public async Task AnIdentityWithNoAccount_WhenSignUpIsOff_WritesTheUnknownAccountRow_AndShowsTheRefusalPage()
    {
        _kit.AllowSignups(false);
        _kit.AuthenticationFails(GriffinErrorCode.UserNotRegistered);

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<PageResult>();
        TheUnknownAccountRow();
    }

    [Fact]
    public async Task AnInboundTokenOfTheWrongShape_WritesTheUnknownAccountRow_AndNeverCallsGriffin()
    {
        var result = await _kit.NewPage().OnGetAsync("not a token!", null, null);

        result.Should().BeOfType<PageResult>();
        TheUnknownAccountRow();
        _kit.Griffin.Verify(g => g.ExchangeTokenAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        _kit.Audit.Entries[0].Details.Should().NotContain("not a token", "the rejected value is not recorded");
    }

    [Fact]
    public async Task AnExceptionWhileAuthenticating_WritesTheUnknownAccountRow_WithoutTheExceptionText()
    {
        _kit.AuthenticationThrows(new InvalidOperationException($"boom {GriffinAuditKit.SentinelEmail} {GriffinAuditKit.SentinelClaim}"));

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<PageResult>();
        var row = TheUnknownAccountRow();
        AllFields(row).Should().NotContain("boom");
    }

    [Fact]
    public async Task AnIdentityWithNoAccount_WhenSignUpIsOn_WritesTheUnknownAccountRow_AndSendsThePersonToSignUp()
    {
        _kit.AllowSignups(true);
        _kit.AuthenticationFails(GriffinErrorCode.UserNotRegistered);

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Auth/GriffinSignup");
        TheUnknownAccountRow();
    }

    [Fact]
    public async Task ADeactivatedPerson_WritesOneLoginFailedRow_NamingThem_OnTheirOwnDesk()
    {
        var person = _kit.AddUser(12, "Dana Levi", companyId: 2, active: false);
        person.Email.Should().NotBeNullOrEmpty();
        _kit.AuthenticationFails(GriffinErrorCode.UserDeactivated, claimsEmail: person.Email);

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<PageResult>();
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginFailed");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(12);
        row.Description.Should().Be("ADFS sign-in refused for Dana Levi (12): the account is deactivated");
        row.SubjectUserId.Should().Be(12);
        row.CompanyId.Should().Be(2);
        AllFields(row).Should().NotContain(person.Email, "the address used to find the person is never recorded");
    }

    [Fact]
    public async Task ADeactivatedAccountWhoseAddressCannotBeRead_WritesTheUnknownAccountRow()
    {
        _kit.AddUser(12, "Dana Levi", companyId: 2, active: false);
        _kit.AuthenticationFails(GriffinErrorCode.UserDeactivated, claimsEmail: null);

        await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        TheUnknownAccountRow();
    }

    [Fact]
    public async Task ACallbackWithNoToken_WritesTheUnknownAccountRow()
    {
        var result = await _kit.NewPage().OnGetAsync(null, null, null);

        result.Should().BeOfType<PageResult>();
        TheUnknownAccountRow();
    }

    // ---- The callback is anonymous, so what it writes before anyone is identified is bounded: nothing while ADFS sign-in is off, and
    // ---- at most 10 unknown-account rows per caller address per 15 minutes (the same limit as the password sign-in's IP limit).

    [Fact]
    public async Task ACallbackWithNoToken_WhileAdfsIsSwitchedOff_WritesNoRow_AndStillShowsTheFailurePage()
    {
        _kit.Config(enabled: false);

        var page = _kit.NewPage();
        var result = await page.OnGetAsync(null, null, null);

        result.Should().BeOfType<PageResult>();
        page.FailureErrorToken.Should().NotBeNull("the failure page is shown as before");
        _kit.Audit.Entries.Should().BeEmpty("nobody can be signing in while ADFS is off, and an anonymous caller must not fill the log");
    }

    [Fact]
    public async Task AnInboundTokenOfTheWrongShape_WhileAdfsIsSwitchedOff_WritesNoRow_AndStillShowsTheFailurePage()
    {
        _kit.Config(enabled: false);

        var page = _kit.NewPage();
        var result = await page.OnGetAsync("not a token!", null, null);

        result.Should().BeOfType<PageResult>();
        page.FailureErrorToken.Should().NotBeNull("the failure page is shown as before");
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ElevenBadCallbacksFromOneAddress_WriteTenRows_AndTheEleventhStillShowsTheFailurePage()
    {
        PageResult? last = null;
        for (var i = 0; i < 11; i++)
            last = await _kit.NewPage().OnGetAsync("not a token!", null, null) as PageResult;

        last.Should().NotBeNull("the failure page is shown for every request, written row or not");
        _kit.Audit.Entries.Should().HaveCount(10);
        _kit.Audit.Entries.Should().OnlyContain(r => r.Description == "Failed ADFS sign-in for an unknown account" && r.Details == "FromIp=10.0.0.5");
    }

    [Fact]
    public async Task AnotherAddress_StillGetsItsRow_WhenTheFirstAddressHasUsedUpItsTen()
    {
        for (var i = 0; i < 11; i++)
            await _kit.NewPage().OnGetAsync("not a token!", null, null);
        _kit.Audit.Entries.Should().HaveCount(10);

        await _kit.NewPage("10.0.0.6").OnGetAsync("not a token!", null, null);

        _kit.Audit.Entries.Should().HaveCount(11);
        _kit.Audit.Entries[^1].Details.Should().Be("FromIp=10.0.0.6");
    }

    [Fact]
    public async Task AnAddressThatUsedUpItsUnknownAccountRows_CanStillSignIn_AndTheSignInIsRecorded()
    {
        for (var i = 0; i < 11; i++)
            await _kit.NewPage().OnGetAsync("not a token!", null, null);
        _kit.AddUser(12, "Dana Levi", companyId: 1);
        _kit.AuthenticationSucceeds(GriffinAuditKit.PrincipalOf(12, "Dana Levi", deskClaim: 1));

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Home/Index");
        _kit.Audit.Entries.Should().HaveCount(11, "the 10 failed rows, then the sign-in's own row: the limit holds back only the unknown-account rows");
        _kit.Audit.Entries[^1].Action.Should().Be("LoginSucceeded");
    }

    [Fact]
    public async Task AFailedTokenExchange_WritesTheUnknownAccountRow()
    {
        _kit.Griffin.Setup(g => g.ExchangeTokenAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(GriffinApiResult<string>.Fail(new GriffinApiError(GriffinStage.TokenExchange, GriffinErrorCode.NetworkTimeout, "slow")));

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<PageResult>();
        TheUnknownAccountRow();
        _kit.Griffin.Verify(g => g.AuthenticateUserAsync(It.IsAny<string>(), It.IsAny<GriffinConfig>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AnyOtherRefusalOfTheService_WritesTheUnknownAccountRow()
    {
        _kit.AuthenticationFails(GriffinErrorCode.UserLookupQueryFailed);

        var result = await _kit.NewPage().OnGetAsync(GriffinAuditKit.SentinelToken, null, null);

        result.Should().BeOfType<PageResult>();
        TheUnknownAccountRow();
    }

    [Fact]
    public async Task TheMiddlewareReAuthenticationOfALaterRequest_WritesNoRow()
    {
        _kit.AddUser(12, "Dana Levi", companyId: 1);
        _kit.AuthenticationSucceeds(GriffinAuditKit.PrincipalOf(12, "Dana Levi", deskClaim: 1));
        _kit.Kit.Double<IGriffinConfigService>().Setup(c => c.GetGriffinConfigByCompanyIdAsync(It.IsAny<int>()))
            .ReturnsAsync(new GriffinConfig { Enabled = true, BaseUrl = "http://griffin.test", TimeoutSeconds = 30 });
        var http = _kit.Kit.Http(GriffinAuditKit.PrincipalOf(12, "Dana Levi", deskClaim: 1));
        http.Request.Path = "/Calendar/Shifts";
        http.Request.Headers.Cookie = $"griffin.token={GriffinAuditKit.SentinelJwt}";
        var reached = false;
        var middleware = new GriffinAuthenticationMiddleware(_ => { reached = true; return Task.CompletedTask; },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GriffinAuthenticationMiddleware>.Instance);

        await middleware.InvokeAsync(http, _kit.Kit.Double<IGriffinConfigService>().Object, _kit.Griffin.Object);

        reached.Should().BeTrue();
        _kit.Griffin.Verify(g => g.AuthenticateUserAsync(GriffinAuditKit.SentinelJwt, It.IsAny<GriffinConfig>(), It.IsAny<string>()), Times.Once,
            "the middleware really re-authenticated the request");
        _kit.Audit.Entries.Should().BeEmpty("a re-authentication of an existing session is not a sign-in");
        CssTestHelpers.ReadRepoFile("Middleware", "GriffinAuthenticationMiddleware.cs").Should().NotContain("Audit",
            "the middleware does not write audit rows");
    }
}
