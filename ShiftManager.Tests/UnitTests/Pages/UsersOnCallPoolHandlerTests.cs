using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// <c>OnPostUserOnCallPoolAsync</c> of Admin/Users (plan 6.4, W-B4d): the on-call pool tick boxes. The page model is built like the
/// other Users handler tests (real SQLite, mocked collaborators). The negatives come first: every forbidden write must leave the pool
/// rows and the audit log untouched.
/// </summary>
public sealed class UsersOnCallPoolHandlerTests : IDisposable
{
    private const int Caller = 999;
    private static readonly DateTime Early = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<IAuditLogService> _audit = new();
    private readonly Mock<IConcurrencyService> _concurrency = new();
    private int _deskA;
    private int _deskB;

    public UsersOnCallPoolHandlerTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _concurrency
            .Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int>()))
            .Returns<Func<Task<int>>, string, int>(async (save, _, __) => { await save(); return new ConcurrencySaveResult(Success: true); });
        SeedDesks();
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
        GC.SuppressFinalize(this);
    }

    private void SeedDesks()
    {
        var project = new Project { Name = "P", DisplayName = "P" };
        _db.Projects.Add(project);
        _db.SaveChanges();
        var area = new Area { ProjectId = project.Id, Name = "A", DisplayName = "A" };
        _db.Areas.Add(area);
        _db.SaveChanges();
        var molecule = new Molecule { AreaId = area.Id, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce };
        _db.Molecules.Add(molecule);
        _db.SaveChanges();
        var a = new Company { MoleculeId = molecule.Id, Name = "Desk A", DisplayName = "Desk A" };
        var b = new Company { MoleculeId = molecule.Id, Name = "Desk B", DisplayName = "Desk B" };
        _db.Companies.AddRange(a, b);
        _db.SaveChanges();
        (_deskA, _deskB) = (a.Id, b.Id);
    }

    private AppUser AddUser(string name, int? deskId = null, MilitaryRank rank = MilitaryRank.Turai)
    {
        var user = new AppUser
        {
            CompanyId = deskId ?? _deskA, Email = name.ToLowerInvariant().Replace(' ', '.') + "@test.com", DisplayName = name,
            Role = UserRole.Employee, Rank = rank, PasswordHash = Array.Empty<byte>(), PasswordSalt = Array.Empty<byte>(),
        };
        _db.Users.Add(user);
        _db.SaveChanges();
        return user;
    }

    private void Duty(AppUser user, int type = 0)
    {
        _db.OnDuties.Add(new OnDuty
        {
            UserId = user.Id, Date = new DateOnly(2026, 12, 20), Type = (OnDutyType)type, CreatedBy = user.Id, CreatedAt = Early,
        });
        _db.SaveChanges();
    }

    private void GrantAdmin() => _grants.Setup(g => g.HasGrantAsync(Caller, "AdminAccess")).ReturnsAsync(true);

    private UsersModel BuildModel()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        var model = new UsersModel(
            localizer.Object, _db, NullLogger<UsersModel>.Instance,
            Mock.Of<ICompanyContext>(), Mock.Of<IDirectorService>(), Mock.Of<ITraineeService>(),
            _audit.Object, Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            _grants.Object, Mock.Of<IRoleService>(), Mock.Of<IJobTypeService>(),
            _concurrency.Object, Mock.Of<ITenantResolver>(), Mock.Of<IHierarchyService>(),
            Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(),
            Mock.Of<ICompanyMembershipService>(), new ChoreCategoryService(_db));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Caller.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test")),
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private Task<IActionResult> PostAsync(int userId, params int[] types)
        => BuildModel().OnPostUserOnCallPoolAsync(new UsersModel.UserOnCallPoolRequest { UserId = userId, TypeValues = types.ToList() });

    private static JsonResult Json(IActionResult result) => result.Should().BeOfType<JsonResult>().Subject;

    private static T Prop<T>(JsonResult json, string name)
        => (T)json.Value!.GetType().GetProperty(name)!.GetValue(json.Value)!;

    private async Task<List<UserOnDutyPool>> RowsAsync()
    {
        _db.ChangeTracker.Clear();
        return await _db.UserOnDutyPools.AsNoTracking().OrderBy(r => r.UserId).ThenBy(r => r.TypeValue).ToListAsync();
    }

    private void NothingAudited() => _audit.Invocations.Should().BeEmpty("a refused request writes no audit row");

    // ---- negatives first ------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithoutAnyEditGrant_TheAnswerIs403_AndNothingIsWrittenOrAudited()
    {
        var target = AddUser("Target");

        var json = Json(await PostAsync(target.Id, 0));

        json.StatusCode.Should().Be(403);
        Prop<bool>(json, "success").Should().BeFalse();
        (await RowsAsync()).Should().BeEmpty();
        NothingAudited();
    }

    [Fact]
    public async Task ADeskScopedEditor_CannotChangeAUserOfAnotherDesk_ButCanChangeOneOfTheirOwnDesk()
    {
        _grants.Setup(g => g.HasGrantForCompanyAsync(Caller, "EditCompanyUsers", _deskA)).ReturnsAsync(true);
        var foreign = AddUser("Foreign", _deskB);
        var own = AddUser("Own", _deskA);

        var refused = Json(await PostAsync(foreign.Id, 0));

        refused.StatusCode.Should().Be(403, "the editor has no grant for the user's desk (IDOR)");
        (await RowsAsync()).Should().BeEmpty();
        NothingAudited();

        var allowed = Json(await PostAsync(own.Id, 0));

        allowed.StatusCode.Should().BeNull();
        Prop<bool>(allowed, "success").Should().BeTrue();
        (await RowsAsync()).Should().ContainSingle().Which.UserId.Should().Be(own.Id);
    }

    [Fact]
    public async Task AnUnknownDutyType_Is400_AndNothingAtAllIsWritten_EvenForTheValidTypesOfTheSameRequest()
    {
        GrantAdmin();
        var target = AddUser("Target");

        var json = Json(await PostAsync(target.Id, 0, 99));

        json.StatusCode.Should().Be(400);
        Prop<string>(json, "error").Should().Be("Error_OnCallPool_UnknownType");
        (await RowsAsync()).Should().BeEmpty();
        NothingAudited();
    }

    [Fact]
    public async Task AddingLead_ForAPersonBelowOfficerRank_Is400_ButAnOfficerMayBeAdded()
    {
        GrantAdmin();
        var enlisted = AddUser("Enlisted", rank: MilitaryRank.RavSamal);
        var officer = AddUser("Officer", rank: MilitaryRank.Seren);

        var refused = Json(await PostAsync(enlisted.Id, 0, 1));

        refused.StatusCode.Should().Be(400);
        Prop<string>(refused, "error").Should().Be("Error_OnCallPool_OfficerOnly");
        (await RowsAsync()).Should().BeEmpty("the valid Hakam tick of the same request is not written either");
        NothingAudited();

        var allowed = Json(await PostAsync(officer.Id, 1));

        Prop<bool>(allowed, "success").Should().BeTrue();
        (await RowsAsync()).Should().ContainSingle().Which.Should().Match<UserOnDutyPool>(r => r.UserId == officer.Id && r.TypeValue == 1 && r.Mode == OnCallPoolMode.On);
    }

    [Fact]
    public async Task ANullBodyOrAnInvalidUserId_Is400_AndNothingIsWritten()
    {
        GrantAdmin();
        var model = BuildModel();

        var nullBody = Json(await model.OnPostUserOnCallPoolAsync(null));
        var zero = Json(await PostAsync(0, 0));
        var negative = Json(await PostAsync(-5, 0));

        nullBody.StatusCode.Should().Be(400);
        zero.StatusCode.Should().Be(400);
        negative.StatusCode.Should().Be(400);
        (await RowsAsync()).Should().BeEmpty();
        NothingAudited();
    }

    [Fact]
    public void TheHandlerCarriesNoIgnoreAntiforgeryToken_AndThePageSendsTheTokenHeader()
    {
        typeof(UsersModel).GetCustomAttributes(typeof(IgnoreAntiforgeryTokenAttribute), inherit: true).Should().BeEmpty();
        var handler = typeof(UsersModel).GetMethod(nameof(UsersModel.OnPostUserOnCallPoolAsync));
        handler.Should().NotBeNull();
        handler!.GetCustomAttributes(typeof(IgnoreAntiforgeryTokenAttribute), inherit: true).Should().BeEmpty();

        CssTestHelpers.ReadRepoFile("Pages", "Admin", "Users.cshtml.cs").Should().NotContain("IgnoreAntiforgeryToken",
            "a POST without the antiforgery token must be rejected by the framework");
        var page = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Users.cshtml");
        page.Should().Contain("handler=UserOnCallPool").And.Contain("'RequestVerificationToken'");
    }

    // ---- what is allowed -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANonOfficerAlreadyInTheLeadPool_StaysIn_WhenTheRequestOmitsLead()
    {
        GrantAdmin();
        var target = AddUser("Veteran", rank: MilitaryRank.Samal);
        Duty(target, type: 1); // assigned a Lead duty in the past: derived member of the Lead pool

        var json = Json(await PostAsync(target.Id, 0)); // the dialog posts only Hakam

        Prop<bool>(json, "success").Should().BeTrue();
        var rows = await RowsAsync();
        rows.Should().ContainSingle().Which.Should().Match<UserOnDutyPool>(r => r.TypeValue == 0 && r.Mode == OnCallPoolMode.On);
        var states = await OnCallPool.GetStatesAsync(_db, [target.Id], [0, 1]);
        states[(target.Id, 1)].InPool.Should().BeTrue("an officer-only type keeps its current state when the request is silent about it");
        Prop<int[]>(json, "types").Should().Equal(0, 1);
    }

    [Fact]
    public async Task AValidChange_WritesOnlyTheDifferences_AndAuditsOnCallPoolChanged()
    {
        GrantAdmin();
        var target = AddUser("Officer Dana", rank: MilitaryRank.Seren);
        Duty(target, type: 0); // already a derived member of Hakam

        var json = Json(await PostAsync(target.Id, 0, 1));

        Prop<bool>(json, "success").Should().BeTrue();
        Prop<int[]>(json, "types").Should().Equal(0, 1);
        var rows = await RowsAsync();
        rows.Should().ContainSingle("Hakam was already in, so only Lead is written");
        (rows[0].UserId, rows[0].TypeValue, rows[0].Mode, rows[0].SetByUserId).Should().Be((target.Id, 1, OnCallPoolMode.On, (int?)Caller));
        _audit.Verify(a => a.LogUserActionAsync(
            Caller, "OnCallPoolChanged", "User", (int?)target.Id,
            It.Is<string>(d => d.Contains("Officer Dana", StringComparison.Ordinal) && d.Contains("Lead:On", StringComparison.Ordinal)
                               && !d.Contains("Hakam", StringComparison.Ordinal)),
            It.IsAny<string?>()), Times.Once);
        _audit.Invocations.Should().ContainSingle();

        // asking again for exactly what is now so changes nothing: no new row, no second audit entry
        var again = Json(await PostAsync(target.Id, 0, 1));
        Prop<bool>(again, "success").Should().BeTrue();
        (await RowsAsync()).Should().ContainSingle();
        _audit.Invocations.Should().ContainSingle();
    }

    [Fact]
    public async Task UntickingADerivedMember_WritesAnOffRow_AndTheAuditSaysSo()
    {
        GrantAdmin();
        var target = AddUser("Derived");
        Duty(target, type: 0);

        var json = Json(await PostAsync(target.Id)); // an empty selection

        Prop<int[]>(json, "types").Should().BeEmpty();
        var row = (await RowsAsync()).Should().ContainSingle().Subject;
        (row.TypeValue, row.Mode, row.SetByUserId).Should().Be((0, OnCallPoolMode.Off, (int?)Caller));
        (await OnCallPool.GetStatesAsync(_db, [target.Id], [0]))[(target.Id, 0)].ExplicitOff.Should().BeTrue();
        _audit.Verify(a => a.LogUserActionAsync(
            Caller, "OnCallPoolChanged", "User", (int?)target.Id,
            It.Is<string>(d => d.Contains("Hakam:Off", StringComparison.Ordinal)), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task SetAt_IsStampedInUtc_WithinAMinuteOfNow()
    {
        GrantAdmin();
        var target = AddUser("Clock");
        var before = DateTime.UtcNow;

        await PostAsync(target.Id, 0);

        var tracked = _db.UserOnDutyPools.Local.Should().ContainSingle().Subject;
        tracked.SetAt.Kind.Should().Be(DateTimeKind.Utc, "the stamp is written in UTC, never the machine's local time");
        var stored = DateTime.SpecifyKind((await RowsAsync()).Single().SetAt, DateTimeKind.Utc);
        stored.Should().BeOnOrAfter(before.AddSeconds(-60)).And.BeOnOrBefore(DateTime.UtcNow.AddSeconds(60));
    }

    [Fact]
    public async Task ReTicking_OffThenOnThenOff_LeavesOneRowForTheType_FinalOff_WithIncreasingStamps()
    {
        GrantAdmin();
        var target = AddUser("Flipper");
        Duty(target, type: 0); // a derived member

        await PostAsync(target.Id);                       // Off
        var first = (await RowsAsync()).Single();
        await Task.Delay(30);
        await PostAsync(target.Id, 0);                    // On
        var second = (await RowsAsync()).Single();
        await Task.Delay(30);
        var json = Json(await PostAsync(target.Id));      // Off again

        Prop<bool>(json, "success").Should().BeTrue("no unique-index exception");
        var last = (await RowsAsync()).Should().ContainSingle("one row per (user, type)").Subject;
        last.Mode.Should().Be(OnCallPoolMode.Off);
        (first.Mode, second.Mode).Should().Be((OnCallPoolMode.Off, OnCallPoolMode.On));
        second.SetAt.Should().BeAfter(first.SetAt);
        last.SetAt.Should().BeAfter(second.SetAt);
    }

    [Fact]
    public async Task DuplicateTypeValues_AreDeduped()
    {
        GrantAdmin();
        var target = AddUser("Twice");

        var json = Json(await PostAsync(target.Id, 0, 0, 0));

        Prop<bool>(json, "success").Should().BeTrue();
        Prop<int[]>(json, "types").Should().Equal(0);
        (await RowsAsync()).Should().ContainSingle();
    }
}
