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
using ShiftManager.Hubs;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FND-01 (fix round 1): the Overview grid and the annotation anchor validator must agree on who an Overview calendar
/// (desk) shows. The page's roster is <see cref="OverviewModel.LoadUsersAsync"/>; it lists active people by default and
/// inactive people under its "inactive" filter, so the people the validator accepts as PersonDay anchors on
/// <c>overview:{c}</c> must be exactly the union of the two lists.
///
/// <para><c>ThePageRoster…</c> pins the page's rows for Desk1 of the <see cref="CalendarAnnotationWorld"/> fixture
/// under both filters, and who it does not show (Mil and GroupUser accounts, people of other desks). It was written
/// against the page's own predicate BEFORE that predicate moved into <c>CalendarRosterQueries</c>, so it proves the
/// move behavior-preserving.</para>
///
/// <para><c>TheValidatorAcceptsExactlyThePageRoster</c> compares the page with the validator for every desk of the
/// fixture that holds people, over every person of the fixture; a person of another desk is refused as Forbidden
/// (SubjectOtherDesk), a person of the desk the page does not list as Invalid (SubjectNotInRoster).</para>
///
/// <para>Real SQLite; the page model runs over a context carrying the tenant query filters of the viewed desk, the
/// validator over one carrying those of Desk7, as a request's context does in production.</para>
/// </summary>
public sealed class OverviewRosterParityTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>Every desk of the fixture that holds people (Desk8 holds none).</summary>
    public static TheoryData<int> Desks => new() { W.Desk1, W.Desk2, W.Desk3, W.Desk4, W.Desk6, W.Desk7 };

    [Fact]
    public async Task ThePageRoster_OfDesk1_ListsItsStandardAccounts_ActiveByDefaultAndInactiveUnderTheInactiveFilter()
    {
        var active = await PageRosterAsync(W.Desk1, "active");
        var byDefault = await PageRosterAsync(W.Desk1, null);
        var inactive = await PageRosterAsync(W.Desk1, "inactive");

        // DisplayName is "User {id:D2}", so display-name order is id order.
        active.Select(u => u.Id).Should().Equal(
            W.Owner, W.Employee, W.Lead, W.MultiDesk, W.AreaViewer, W.ChoreAssigner, W.M2ShiftViewer, // Desk1 actors
            W.Alice, W.Carol,
            W.Noa,   // does no chores: Overview does not care
            W.Rina);
        byDefault.Select(u => u.Id).Should().Equal(active.Select(u => u.Id));
        inactive.Select(u => u.Id).Should().Equal(W.Ina);

        var listed = active.Concat(inactive).Select(u => u.Id).ToList();
        listed.Should().NotContain(new[]
        {
            W.Mila, // AccountType Mil
            W.Gus,  // AccountType GroupUser
            W.Bob, W.Eve, W.Tali, // Desk2
            W.Dan,  // Desk3
            W.Pat,  // Desk4 (Project 2)
            W.OnCallEditor // Desk7
        });
        active.Concat(inactive).Should().OnlyContain(u =>
            u.CompanyId == W.Desk1 && u.AccountType == AccountType.Standard);
    }

    [Theory]
    [MemberData(nameof(Desks))]
    public async Task TheValidatorAcceptsExactlyThePageRoster(int deskId)
    {
        var pageRoster = (await PageRosterAsync(deskId, "active"))
            .Concat(await PageRosterAsync(deskId, "inactive"))
            .Select(u => u.Id)
            .ToList();

        using var validatorDb = _world.ContextFor(W.Desk7);
        var validator = W.Validator(validatorDb);
        var accepted = new List<int>();
        foreach (var userId in EveryPerson())
        {
            var result = await validator.ValidateAsync(
                new CellAnchor(CalendarRef.Overview(deskId), AnnotationAnchorKind.PersonDay, W.D, userId));
            if (result.Ok)
            {
                accepted.Add(userId);
                continue;
            }

            if (W.HomeDeskOf(userId) == deskId)
            {
                result.Error.Should().Be(AnchorValidationError.Invalid, "person {0} is of desk {1}", userId, deskId);
                result.Reason.Should().Be(AnchorRejection.SubjectNotInRoster);
            }
            else
            {
                result.Error.Should().Be(AnchorValidationError.Forbidden, "person {0} is not of desk {1}", userId, deskId);
                result.Reason.Should().Be(AnchorRejection.SubjectOtherDesk);
            }
        }

        pageRoster.Should().NotBeEmpty();
        accepted.Should().BeEquivalentTo(pageRoster, "Overview calendar of desk {0}", deskId);
    }

    /// <summary>The rows <see cref="OverviewModel.LoadUsersAsync"/> lists for a desk under a users filter.</summary>
    private async Task<List<ShiftManager.Models.AppUser>> PageRosterAsync(int deskId, string? usersFilter)
    {
        using var pageDb = _world.ContextFor(deskId);
        var model = Model(pageDb);
        model.CompanyId = deskId;
        model.UsersFilter = usersFilter;
        await model.LoadUsersAsync();
        return model.Users;
    }

    /// <summary>Every person the fixture holds, whatever their desk, account type or state.</summary>
    private List<int> EveryPerson()
    {
        // SECURITY-AUDITED: SAFE — test fixture; enumerates every seeded person so the comparison misses nobody.
        var everyone = _world.Db.Users.IgnoreQueryFilters().Select(u => u.Id).ToList();
        everyone.Should().BeEquivalentTo(W.AllUserIds);
        return everyone;
    }

    /// <summary>An OverviewModel over the real SQLite context; services LoadUsersAsync does not use are no-op mocks
    /// (as in <see cref="OverviewRosterAccountTypeTests"/>).</summary>
    private static OverviewModel Model(AppDbContext db)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var model = new OverviewModel(
            db: db,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            companyLocalizationService: Mock.Of<ICompanyLocalizationService>(),
            tenantResolver: Mock.Of<ITenantResolver>(),
            auditLogService: Mock.Of<IAuditLogService>(),
            notificationService: Mock.Of<ICalendarNotificationService>(),
            calendarBuilder: Mock.Of<IOverviewCalendarBuilder>(),
            logger: NullLogger<OverviewModel>.Instance);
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
