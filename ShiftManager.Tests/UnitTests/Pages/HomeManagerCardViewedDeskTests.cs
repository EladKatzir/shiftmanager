using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Home;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-15 fix round 1 (M-2): the Home manager card took its desk from the HOME claim (<c>ICompanyContext</c>), so a manager
/// looking at another desk (the switcher) saw the home desk's counts next to pending counts that were filtered for the viewed
/// desk. It now reads the switcher-aware <see cref="ITenantResolver"/> desk, the VIEWED desk, like the rest of the page.
/// Real SQLite; the claim says desk 3 (HQ), the tenant resolver says desk 1.
/// </summary>
public sealed class HomeManagerCardViewedDeskTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private IndexModel BuildModel(AppDbContext db, int homeClaimDesk, int viewedDesk)
    {
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(homeClaimDesk);
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), "AccessAdminNavigation")).ReturnsAsync(true);
        var model = new IndexModel(
            context: db,
            companyContext: company.Object,
            grantService: grants.Object,
            logger: NullLogger<IndexModel>.Instance,
            whoIsOnShiftService: Mock.Of<IWhoIsOnShiftService>(),
            announcementService: Mock.Of<IAnnouncementService>(),
            names: new ShiftNameResolverDouble().Object,
            tenantResolver: new PersonShiftWorld.PinnedDeskTenant(viewedDesk));
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, PersonShiftWorld.Colleague.ToString(CultureInfo.InvariantCulture)),
                    new Claim(ClaimTypes.Name, "Manager")
                }, "test"))
            }
        };
        return model;
    }

    /// <summary>Viewed desk 1: one never-staffed instance. Home desk 3 (HQ): two never-staffed instances.</summary>
    private void Seed()
    {
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(5), PersonShiftWorld.Own);
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(6), PersonShiftWorld.Hq);
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(7), PersonShiftWorld.Hq);
    }

    [Fact]
    public async Task ManagerCard_ForAManagerViewingAnotherDesk_CountsTheViewedDesk_NotTheHomeClaimDesk()
    {
        Seed();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, homeClaimDesk: PersonShiftWorld.Hq, viewedDesk: PersonShiftWorld.Own);

        await model.OnGetAsync();

        model.IsAdmin.Should().BeTrue();
        model.UnassignedShiftsCount.Should().Be(1, "the viewed desk (1) has one unassigned shift; the home claim desk (3, HQ) has two");
        model.UnderstaffedDaysCount.Should().Be(1);
    }

    [Fact]
    public async Task ManagerCard_WhenTheViewedDeskIsTheHomeDesk_IsUnchanged()
    {
        Seed();
        using var db = _world.ForDesk(PersonShiftWorld.Hq);
        var model = BuildModel(db, homeClaimDesk: PersonShiftWorld.Hq, viewedDesk: PersonShiftWorld.Hq);

        await model.OnGetAsync();

        model.UnassignedShiftsCount.Should().Be(2);
        model.UnderstaffedDaysCount.Should().Be(2);
    }
}
