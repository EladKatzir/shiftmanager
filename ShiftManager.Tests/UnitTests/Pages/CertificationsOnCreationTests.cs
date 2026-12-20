using System.Globalization;
using System.Security.Claims;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// The optional "certifications" (הסמכות) free text typed when an account is created: on the Admin Users add form and on the
/// access request (stored on the join request, copied to the user when the request is approved, singly or in a batch). It lands
/// in <see cref="AppUser.Certifications"/> in the shape the profile editor writes (a JSON array), so the calendar chip reads it.
/// The real <see cref="UsersModel"/> over the real SQLite world.
/// </summary>
public sealed class CertificationsOnCreationTests : IDisposable
{
    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private UsersModel Model(Action<HttpContext>? configureHttp = null)
    {
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetAllJobTypesWithAreaAsync()).ReturnsAsync(new List<JobType>());
        var roles = new Mock<IRoleService>();
        roles.Setup(r => r.GetAssignableRoleTemplatesAsync()).ReturnsAsync(new List<RoleTemplate>());
        roles.Setup(r => r.GetRoleTemplateByKeyAsync(It.IsAny<string>())).ReturnsAsync((RoleTemplate?)null);
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);
        grants.Setup(g => g.HasGrantForCompanyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(true);
        grants.Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(),
            It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(new List<int> { W.DeskA, W.DeskB });
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new GrantScope(CompanyId: W.DeskA));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>())).ReturnsAsync(1);
        var directors = new Mock<IDirectorService>();
        directors.Setup(d => d.CanAssignRoleAsync(It.IsAny<UserRole>())).ReturnsAsync(true);
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(W.DeskA);
        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        var model = new UsersModel(
            loc.Object, _kit.Db, NullLogger<UsersModel>.Instance, company.Object, directors.Object,
            Mock.Of<ITraineeService>(), Mock.Of<IAuditLogService>(), Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            grants.Object, roles.Object, jobTypes.Object, concurrency.Object, Mock.Of<ITenantResolver>(),
            Mock.Of<IHierarchyService>(), Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(),
            Mock.Of<ICompanyMembershipService>(), new ChoreCategoryService(_kit.Db),
            _kit.Chores, _kit.Shifts, _kit.OnCall);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, W.Admin.ToString(CultureInfo.InvariantCulture)) }, "cert-test"))
        };
        configureHttp?.Invoke(http);
        model.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private UsersModel NewUserForm(string email, string? certifications)
    {
        var model = Model();
        model.NewEmail = email;
        model.NewDisplayName = "New Person";
        model.NewPassword = "Aa1!aaaaaa";
        model.NewRole = "Employee";
        model.NewUserCompanyId = W.DeskA;
        model.NewJobTypeId = null;
        model.NewCertifications = certifications;
        return model;
    }

    private Task<AppUser> UserAsync(string email) => _kit.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Email == email);

    private async Task<int> JoinRequestAsync(string email, string? certifications, JoinRequestStatus status = JoinRequestStatus.Pending)
    {
        var request = new UserJoinRequest
        {
            CompanyId = W.DeskA, JobTypeId = 5, Email = email, DisplayName = email, RequestedRole = UserRole.Employee, Status = status,
            PasswordHash = new byte[] { 1 }, PasswordSalt = new byte[] { 2 }, Certifications = certifications
        };
        _kit.Db.UserJoinRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return request.Id;
    }

    // ---- the parser's stored shape -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(" , ,, ", null)]
    [InlineData("Pilot", "[\"Pilot\"]")]
    [InlineData("Pilot, Medic", "[\"Pilot\",\"Medic\"]")]
    [InlineData("  Pilot ,medic, PILOT ", "[\"Pilot\",\"medic\"]")]
    [InlineData("[\"Pilot\",\"Medic\"]", "[\"Pilot\",\"Medic\"]")]
    public void ToStoredValue_IsNullOrAJsonArrayOfTheTrimmedDistinctItems(string? typed, string? expected)
    {
        QualificationsParser.ToStoredValue(typed).Should().Be(expected);
    }

    [Fact]
    public void ToStoredValue_RoundTripsThroughTheCalendarChipParser()
    {
        var stored = QualificationsParser.ToStoredValue("מ\"כ, Pilot");

        QualificationsParser.Parse(stored).Should().Equal("מ\"כ", "Pilot");
    }

    // ---- /Admin/Users add form -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AddUser_TypedCertifications_AreStoredOnTheNewUser()
    {
        await NewUserForm("cert.added@test.local", " Pilot, Medic ").OnPostAddAsync();

        (await UserAsync("cert.added@test.local")).Certifications.Should().Be("[\"Pilot\",\"Medic\"]");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AddUser_WithoutCertifications_StillCreatesTheUser_WithNone(string? typed)
    {
        await NewUserForm("cert.none@test.local", typed).OnPostAddAsync();

        (await UserAsync("cert.none@test.local")).Certifications.Should().BeNull("the field is optional");
    }

    [Fact]
    public async Task AddUser_CertificationsOverTheLimit_AreRefused_AndNoUserIsCreated()
    {
        var model = NewUserForm("cert.long@test.local", new string('x', QualificationsParser.MaxTypedLength + 1));

        await model.OnPostAddAsync();

        model.Error.Should().Be("Error_CertificationsTooLong");
        (await _kit.Db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == "cert.long@test.local")).Should().BeFalse();
    }

    // ---- approving an access request -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ApprovingAJoinRequest_CopiesItsCertificationsToTheNewUser()
    {
        var request = await JoinRequestAsync("cert.single@test.local", "[\"Pilot\",\"Medic\"]");

        await Model().OnPostApproveJoinRequestAsync(request);

        (await UserAsync("cert.single@test.local")).Certifications.Should().Be("[\"Pilot\",\"Medic\"]");
    }

    [Fact]
    public async Task ApprovingAJoinRequestWithoutCertifications_LeavesTheUsersEmpty()
    {
        var request = await JoinRequestAsync("cert.single.none@test.local", null);

        await Model().OnPostApproveJoinRequestAsync(request);

        (await UserAsync("cert.single.none@test.local")).Certifications.Should().BeNull();
    }

    [Fact]
    public async Task BatchApprovingJoinRequests_CopiesEachOnesCertifications()
    {
        var withCerts = await JoinRequestAsync("cert.batch.a@test.local", "[\"Pilot\"]");
        var without = await JoinRequestAsync("cert.batch.b@test.local", null);
        var model = Model(http => http.Request.Form = new FormCollection(new Dictionary<string, StringValues>()));
        model.SelectedRequests = new List<int> { withCerts, without };

        await model.OnPostBatchApproveJoinRequestsAsync();

        (await UserAsync("cert.batch.a@test.local")).Certifications.Should().Be("[\"Pilot\"]");
        (await UserAsync("cert.batch.b@test.local")).Certifications.Should().BeNull();
    }

    // ---- the words on the field ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Certifications", "Certifications", "הסמכות")]
    [InlineData("Optional", "Optional", "אופציונלי")]
    [InlineData("Error_CertificationsTooLong", null, null)]
    public void FieldLabelAndPlaceholder_ExistInBothLanguages(string key, string? en, string? he)
    {
        ResxStringLocalizer.Raw(key, "en-US").Should().NotBeNullOrWhiteSpace();
        ResxStringLocalizer.Raw(key, "he-IL").Should().NotBeNullOrWhiteSpace();
        if (en != null) ResxStringLocalizer.Raw(key, "en-US").Should().Be(en);
        if (he != null) ResxStringLocalizer.Raw(key, "he-IL").Should().Be(he, "the placeholder reads אופציונלי in Hebrew");
    }

    [Theory]
    [InlineData("Pages/Admin/Users.cshtml", "asp-for=\"NewCertifications\"")]
    [InlineData("Pages/Auth/Signup.cshtml", "name=\"Certifications\"")]
    [InlineData("Pages/Auth/GriffinSignup.cshtml", "name=\"Certifications\"")]
    public void EveryCreationFormOffersTheOptionalField_WithTheOptionalPlaceholder(string page, string fieldMarker)
    {
        var markup = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), page));
        var at = markup.IndexOf(fieldMarker, StringComparison.Ordinal);

        at.Should().BeGreaterThan(-1, $"{page} carries the certifications field");
        var tagStart = markup.LastIndexOf("<input", at, StringComparison.Ordinal);
        var inputTag = markup.Substring(tagStart, markup.IndexOf('>', at) - tagStart + 1);
        inputTag.Should().Contain("Localizer[\"Optional\"]", "the field says it is optional");
        inputTag.Should().Contain("maxlength=\"5000\"");
        inputTag.Should().NotContain("required", "an empty field must submit");
    }

    [Fact]
    public void AccessRequestPages_BindTheField_AndStoreItOnTheJoinRequest()
    {
        foreach (var page in new[] { "Pages/Auth/Signup.cshtml.cs", "Pages/Auth/GriffinSignup.cshtml.cs" })
        {
            var code = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), page));
            code.Should().Contain("public string? Certifications { get; set; }", page);
            code.Should().Contain("Certifications = QualificationsParser.ToStoredValue(Certifications)", page);
            code.Should().Contain("Error_CertificationsTooLong", page);
        }
    }

    [Fact]
    public void TheJoinRequestHasAColumnForIt_AndTheMigrationAddsItNullable()
    {
        typeof(UserJoinRequest).GetProperty(nameof(UserJoinRequest.Certifications))!.PropertyType.Should().Be(typeof(string));
        var migration = Directory.GetFiles(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Migrations"), "*_AddJoinRequestCertifications.cs")
            .Single(f => !f.EndsWith(".Designer.cs", StringComparison.Ordinal));
        var text = File.ReadAllText(migration);
        text.Should().Contain("table: \"UserJoinRequests\"").And.Contain("name: \"Certifications\"").And.Contain("nullable: true");
    }

    // ---- חפיפה, not צל ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Shadowing", "חפיפה")]
    [InlineData("Timeline_ShiftTitleShadowing", "משמרת — {0} (חפיפה)")]
    [InlineData("Timeline_Shadowing", "חפיפה: {0}")]
    public void HebrewShadowing_ReadsChafifa(string key, string expected)
    {
        ResxStringLocalizer.Raw(key, "he-IL").Should().Be(expected);
    }

    [Fact]
    public void NoHebrewResourceCallsShadowingTzel()
    {
        var path = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", "SharedResources.he-IL.resx");
        var standaloneTzel = new System.Text.RegularExpressions.Regex("(^|[^\u05D0-\u05EA])\u05E6\u05DC([^\u05D0-\u05EA]|$)");

        var offenders = XDocument.Load(path).Root!.Elements("data")
            .Where(d => standaloneTzel.IsMatch((string?)d.Element("value") ?? ""))
            .Select(d => (string)d.Attribute("name")!)
            .ToList();

        offenders.Should().BeEmpty("users asked for חפיפה everywhere: the word צל has another meaning");
    }
}
