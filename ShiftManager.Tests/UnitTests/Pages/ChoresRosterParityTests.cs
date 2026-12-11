using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FND-01 (fix round 1): the Chores grid and the annotation anchor validator must agree on who a Chores calendar
/// (molecule) shows. The page's roster is <see cref="ChoresModel.GetUsersForMoleculeAsync"/>, the rows the user-based
/// grid renders; the validator's is the set of people it accepts as PersonDay anchors on <c>chores:{m}</c>.
///
/// <para><c>ThePageRoster…</c> pins the page's rows for Molecule 1 of the <see cref="CalendarAnnotationWorld"/>
/// fixture: who it shows, in which order and with which projection, and who it does not show (an inactive person, a
/// Mil and a GroupUser account, a person who does no chores, people of other molecules). It was written against the
/// page's own predicate BEFORE that predicate moved into <c>CalendarRosterQueries</c>, so it proves the move
/// behavior-preserving.</para>
///
/// <para><c>TheValidatorAcceptsExactlyThePageRoster</c> compares the page with the validator for every Chores
/// calendar of the fixture (every active molecule), over every person of the fixture.</para>
///
/// <para>Real SQLite; the page model runs over a context carrying the tenant query filters of Desk1, the validator over
/// one carrying those of Desk7 (a desk of neither roster), as a request's context does in production.</para>
/// </summary>
public sealed class ChoresRosterParityTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();
    private readonly AppDbContext _pageDb;

    public ChoresRosterParityTests()
    {
        _pageDb = _world.ContextFor(W.Desk1);
    }

    public void Dispose()
    {
        _pageDb.Dispose();
        _world.Dispose();
    }

    /// <summary>Every Chores calendar of the fixture: an active molecule (CalendarLookup). Molecule 8 is inactive.</summary>
    public static TheoryData<int> ChoresCalendars => new()
    {
        W.Molecule1, W.Molecule2, W.Molecule4, W.Molecule6Tech, W.Molecule7NoJobTypes
    };

    [Fact]
    public async Task ThePageRoster_OfMolecule1_ShowsTheActiveStandardChorePeopleOfItsDesks_InDisplayNameOrder()
    {
        var roster = await Model().GetUsersForMoleculeAsync(W.Molecule1);

        // DisplayName is "User {id:D2}", so display-name order is id order.
        roster.Select(u => u.Id).Should().Equal(
            W.Owner, W.Employee, W.Lead, W.MultiDesk, W.AreaViewer, W.ChoreAssigner, W.M2ShiftViewer, // Desk1 actors
            W.Alice, W.Bob, W.Carol, W.Eve, W.Frank, W.Gil, W.Hana, W.Tali,
            W.Rina); // DoesChores = false, but a member of a chore category

        roster.Select(u => u.Id).Should().NotContain(new[]
        {
            W.Ina,  // inactive
            W.Mila, // AccountType Mil
            W.Gus,  // AccountType GroupUser
            W.Noa,  // DoesChores = false and no chore category
            W.Dan,  // Desk3 (Molecule 2)
            W.Tom,  // Desk6 (Molecule 6)
            W.Pat,  // Desk4 (Molecule 4, Project 2)
            W.OnCallEditor, W.AreaChoreViewer // Desk7 (Molecule 7)
        });

        // The projection: Id, DisplayName and CompanyId only.
        var unprojected = new AppUser();
        foreach (var user in roster)
        {
            user.DisplayName.Should().Be(string.Create(CultureInfo.InvariantCulture, $"User {user.Id:D2}"));
            user.CompanyId.Should().Be(W.HomeDeskOf(user.Id));
            user.Email.Should().Be(unprojected.Email);
            user.IsActive.Should().Be(unprojected.IsActive);
        }
    }

    [Theory]
    [MemberData(nameof(ChoresCalendars))]
    public async Task TheValidatorAcceptsExactlyThePageRoster(int moleculeId)
    {
        var pageRoster = (await Model().GetUsersForMoleculeAsync(moleculeId)).Select(u => u.Id).ToList();

        using var validatorDb = _world.ContextFor(W.Desk7);
        var validator = W.Validator(validatorDb);
        var accepted = new List<int>();
        var refused = new List<AnchorValidationResult>();
        foreach (var userId in EveryPerson())
        {
            var result = await validator.ValidateAsync(
                new CellAnchor(CalendarRef.Chores(moleculeId), AnnotationAnchorKind.PersonDay, W.D, userId));
            if (result.Ok)
                accepted.Add(userId);
            else
                refused.Add(result);
        }

        pageRoster.Should().NotBeEmpty();
        accepted.Should().BeEquivalentTo(pageRoster, "Chores calendar of molecule {0}", moleculeId);
        refused.Should().NotBeEmpty().And.OnlyContain(r =>
            r.Error == AnchorValidationError.Invalid && r.Reason == AnchorRejection.SubjectNotInRoster);
    }

    /// <summary>Every person the fixture holds, whatever their desk, account type or state.</summary>
    private List<int> EveryPerson()
    {
        // SECURITY-AUDITED: SAFE — test fixture; enumerates every seeded person so the comparison misses nobody.
        var everyone = _world.Db.Users.IgnoreQueryFilters().Select(u => u.Id).ToList();
        everyone.Should().BeEquivalentTo(W.AllUserIds);
        return everyone;
    }

    /// <summary>A ChoresModel over the real SQLite context; services GetUsersForMoleculeAsync does not use are
    /// no-op mocks (as in <see cref="ChoresRosterAccountTypeTests"/>).</summary>
    private ChoresModel Model()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var model = new ChoresModel(
            db: _pageDb,
            choreService: Mock.Of<IChoreService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            choreCategoryService: new ChoreCategoryService(_pageDb),
            grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            logger: NullLogger<ChoresModel>.Instance,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            calendarService: Mock.Of<IShiftCalendarService>(),
            justiceService: Mock.Of<IJusticeService>(),
            draftChoreService: Mock.Of<IDraftChoreService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>());
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.NameIdentifier, W.Owner.ToString(CultureInfo.InvariantCulture)) },
                    "test"))
            }
        };
        return model;
    }
}
