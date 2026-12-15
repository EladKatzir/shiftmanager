using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-25a (N9, O9): the sign-in flow leaves audit rows - a successful sign-in, a failed one (the account named only when the typed
/// e-mail matches a person, otherwise "an unknown account"), a lockout, a refused attempt on a locked account, and a sign-out. The
/// flow itself is unchanged (same results, same messages); only the rows are new. A row never holds the typed password.
/// </summary>
public sealed class AuditCoverageLoginTests : IDisposable
{
    private readonly LoginAuditKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task SuccessfulSignIn_WritesOneRow_ForThatPerson_UnderTheirDesk()
    {
        var id = _kit.AddUser("dana@desk.test", "Dana Levi", companyId: 2);

        var result = await _kit.NewLogin("dana@desk.test", LoginAuditKit.RightPassword).OnPostAsync();

        result.Should().BeAssignableTo<IActionResult>().And.NotBeOfType<PageResult>("a good password signs the person in");
        _kit.Authentication.Verify(a => a.SignInAsync(It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(), It.IsAny<string>(), It.IsAny<ClaimsPrincipal>(), It.IsAny<AuthenticationProperties>()), Times.Once);
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginSucceeded");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(id);
        row.ActorId.Should().Be(id);
        row.CompanyId.Should().Be(2, "the person is not signed in yet, so the row names their own desk");
        row.Description.Should().Be($"Signed in as Dana Levi ({id})");
    }

    [Fact]
    public async Task WrongPassword_OfAKnownAccount_WritesOneRow_NamingThePerson_AndTheCountedAttempt()
    {
        var id = _kit.AddUser("dana@desk.test", "Dana Levi");

        var model = _kit.NewLogin("dana@desk.test", "not-the-password");
        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        model.Error.Should().Be("Error_Login_InvalidCredentials", "the message the person sees is unchanged");
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginFailed");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(id);
        row.ActorId.Should().Be(id, "the Locked users page reads the row's person to find the last failing address");
        row.CompanyId.Should().Be(1);
        row.Description.Should().Be($"Failed sign-in for Dana Levi ({id}) (attempt 1 of 10)");
    }

    [Fact]
    public async Task TheTenthWrongPassword_WritesTheFailureAndThenTheLockout()
    {
        var id = _kit.AddUser("dana@desk.test", "Dana Levi", failedAttempts: 9);

        var model = _kit.NewLogin("dana@desk.test", "not-the-password");
        await model.OnPostAsync();

        model.IsAccountLocked.Should().BeTrue();
        _kit.Audit.Entries.Select(e => e.Action).Should().Equal("LoginFailed", "AccountLockedOut");
        var lockout = _kit.Audit.Entries[1];
        lockout.EntityType.Should().Be("User");
        lockout.EntityId.Should().Be(id);
        lockout.SubjectUserId.Should().Be(id);
        lockout.ActorId.Should().Be(id);
        lockout.CompanyId.Should().Be(1);
        lockout.Description.Should().Be($"Locked Dana Levi ({id}) out for 3 minutes after 10 failed sign-ins");
        _kit.Audit.Entries[0].Description.Should().Be($"Failed sign-in for Dana Levi ({id}) (attempt 10 of 10)");
    }

    [Fact]
    public async Task AnAttemptOnAnAlreadyLockedAccount_WritesOneRefusedRow()
    {
        var id = _kit.AddUser("dana@desk.test", "Dana Levi", failedAttempts: 10, lockoutEnd: DateTime.UtcNow.AddMinutes(3));

        var model = _kit.NewLogin("dana@desk.test", LoginAuditKit.RightPassword);
        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        model.IsAccountLocked.Should().BeTrue();
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginFailed");
        row.SubjectUserId.Should().Be(id);
        row.ActorId.Should().Be(id);
        row.Description.Should().Be($"Sign-in refused for Dana Levi ({id}): the account is locked");
    }

    [Fact]
    public async Task AnUnknownAccount_WritesOneRow_WithoutTheTypedAddress_UnderTheFirstDesk()
    {
        _kit.AddUser("dana@desk.test", "Dana Levi", companyId: 2);

        var model = _kit.NewLogin("ghost@nowhere.test", "not-the-password");
        await model.OnPostAsync();

        model.Error.Should().Be("Error_Login_InvalidCredentials");
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoginFailed");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().BeNull();
        row.SubjectUserId.Should().BeNull();
        row.ActorId.Should().BeNull("nobody is signed in: a system row");
        row.CompanyId.Should().Be(1, "a row needs an existing desk; the lowest-numbered one holds the unknown-account rows");
        row.Description.Should().Be("Failed sign-in for an unknown account");
        row.Details.Should().Be("FromIp=203.0.113.7");
        (row.Description + row.Details).Should().NotContain("ghost");
    }

    [Fact]
    public async Task RefusedBeforeThePasswordIsChecked_WritesNoRow()
    {
        _kit.AddUser("dana@desk.test", "Dana Levi");

        await _kit.NewLogin("dana@desk.test", LoginAuditKit.RightPassword, rateAllowed: false).OnPostAsync();   // rate limited
        await _kit.NewLogin("", "").OnPostAsync();                                                                // fields missing

        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SignOut_WritesOneRow_ForThePersonWhoSignedOut()
    {
        var id = _kit.AddUser("dana@desk.test", "Dana Levi");

        var result = await _kit.NewLogout(LoginAuditKit.SignedIn(id, "Dana Levi")).OnPostAsync();

        result.Should().BeOfType<PageResult>();
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("LoggedOut");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(id);
        row.ActorId.Should().Be(id);
        row.Description.Should().Be($"Signed out Dana Levi ({id})");
    }

    [Fact]
    public async Task SignOut_WhenNobodyIsSignedIn_WritesNoRow()
    {
        await _kit.NewLogout(null).OnPostAsync();

        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task LockedUsers_ShowsTheLastFailingAddress_FromTheRowsTheSignInNowWrites()
    {
        var id = _kit.AddUser("dana@desk.test", "Dana Levi");
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1);
        var http = _kit.Http("198.51.100.23");
        var accessor = new Mock<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        accessor.Setup(a => a.HttpContext).Returns(http);
        var realAudit = new AuditLogService(_kit.Db, tenant.Object, accessor.Object, NullLogger<AuditLogService>.Instance);

        // ten wrong passwords from one address lock the account; each writes its row through the REAL audit service
        for (var i = 0; i < 10; i++)
        {
            var model = _kit.NewLogin("dana@desk.test", "not-the-password", audit: realAudit, ip: "198.51.100.23");
            await model.OnPostAsync();
        }

        var rateLimiting = new Mock<IRateLimitingService>();
        rateLimiting.Setup(r => r.GetActiveEntries(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>())).Returns(Array.Empty<RateLimitInfo>());
        var page = new LockedUsersModel(_kit.Db, Mock.Of<IAuditLogService>(), NullLogger<LockedUsersModel>.Instance, rateLimiting.Object);

        await page.OnGetAsync();

        var locked = page.LockedUsers.Should().ContainSingle(u => u.UserId == id).Subject;
        locked.LastFailedIp.Should().Be("198.51.100.23", "the column was always empty: nothing wrote the LoginFailed rows it reads");
    }
}
