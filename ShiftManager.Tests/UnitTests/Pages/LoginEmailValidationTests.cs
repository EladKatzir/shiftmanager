using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Auth;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// C30 - what the login POST tells the user for each outcome of the e-mail check. A check that could not finish (the
/// validator's regex timed out twice) is not a typo: the user gets the generic "try again" text, never "Invalid email
/// format.". Texts are unchanged; only the choice of text for the timeout case is new. The localizer returns the key,
/// so the assertions name the resx key.
/// </summary>
public sealed class LoginEmailValidationTests : IDisposable
{
    private const string Typed = "someone@example.test";

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly Mock<IValidationService> _validation = new();

    public LoginEmailValidationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task ACheckThatTimedOut_IsTheGenericFailure_NotInvalidEmailFormat()
    {
        _validation.Setup(v => v.ValidateEmail(It.IsAny<string?>())).Returns(ValidationVerdict.TimedOut);
        var model = NewModel();

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        model.Error.Should().Be("Error_UnexpectedError",
            "the user must not be told their valid address is malformed when the check merely failed to finish");
        _validation.Verify(v => v.ValidateEmail(Typed), Times.Once);
    }

    [Fact]
    public async Task ARefusedAddress_IsStillInvalidEmailFormat()
    {
        _validation.Setup(v => v.ValidateEmail(It.IsAny<string?>())).Returns(ValidationVerdict.Invalid);
        var model = NewModel();

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        model.Error.Should().Be("Error_InvalidEmailFormat");
        _validation.Verify(v => v.ValidateEmail(Typed), Times.Once);
    }

    [Fact]
    public async Task AnAcceptedAddress_GoesOnToTheCredentialCheck()
    {
        _validation.Setup(v => v.ValidateEmail(It.IsAny<string?>())).Returns(ValidationVerdict.Valid);
        var model = NewModel();

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        model.Error.Should().Be("Error_Login_InvalidCredentials",
            "no such user exists in the empty database: the flow reached the credential check");
    }

    private LoginModel NewModel()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(key => new LocalizedString(key, key));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()])
            .Returns<string, object[]>((key, args) => new LocalizedString(key, key));

        var rateLimiting = new Mock<IRateLimitingService>();
        rateLimiting.Setup(r => r.IsAllowed(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>())).Returns(true);

        var model = new LoginModel(
            _db,
            NullLogger<LoginModel>.Instance,
            localizer.Object,
            rateLimiting.Object,
            _validation.Object,
            Mock.Of<IGriffinConfigService>(),
            Mock.Of<IGriffinService>(),
            Mock.Of<IFeatureFlagService>(),
            Mock.Of<IHierarchyService>(),
            Mock.Of<IGrantService>(),
            Mock.Of<IRoleService>(),
            Mock.Of<ICompanyMembershipService>())
        {
            Email = Typed,
            Password = "not-the-real-secret",
        };

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Loopback;
        model.PageContext = new PageContext(new ActionContext(httpContext, new RouteData(), new PageActionDescriptor()));
        return model;
    }
}
