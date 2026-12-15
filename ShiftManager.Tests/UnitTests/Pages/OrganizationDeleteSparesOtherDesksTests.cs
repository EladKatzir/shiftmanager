using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Admin.Organization;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.DeskReleaseWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-16 (N1, S1): the second route that deletes a desk, /Admin/Organization (hierarchy page, <c>OnPostDeleteCompanyAsync</c>), had the
/// same cascade: it deleted every ShiftInstance stamped with the desk, and with them the assignments of every other desk. Same world,
/// same expectations as <see cref="CompanyDeleteSparesOtherDesksTests"/>. The page refuses to delete a desk with active users, so the
/// world's desk A has none active.
/// </summary>
public sealed class OrganizationDeleteSparesOtherDesksTests : IDisposable
{
    private readonly DeskReleaseWorld _world = Create();

    public void Dispose() => _world.Dispose();

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return loc;
    }

    private async Task<(IActionResult Result, IndexModel Model)> DeleteDeskAsync(int deskId)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), "ManageHierarchy", It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(true);

        using var db = _world.Filtered(DeskC);
        var model = new IndexModel(Localizer().Object, db, Mock.Of<IHierarchyService>(), NullLogger<IndexModel>.Instance,
            Mock.Of<ICompanyCacheService>(), grants.Object);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "999") }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        model.EntityId = deskId;

        var result = await model.OnPostDeleteCompanyAsync();
        return (result, model);
    }

    [Fact]
    public async Task DeleteDesk_KeepsTheInstancesThatCarryAnotherDesksAssignments_AndEveryOtherDesksRow()
    {
        var (result, model) = await DeleteDeskAsync(DeskA);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["SuccessMessage"].Should().NotBeNull("the delete succeeded: " + model.TempData["ErrorMessage"]);
        _world.AssignmentIds().Should().Contain(new[]
        {
            _world.BShared, _world.BThree, _world.CThree, _world.BForeign, _world.BOnB, _world.DArea
        }, "N1: the assignments of desks B, C and D on instances stamped with desk A must survive the delete of desk A");
        _world.InstanceIds().Should().Contain(new[] { _world.Shared, _world.ThreeDesk, _world.ForeignOnly, _world.AreaWide });
    }

    [Fact]
    public async Task DeleteDesk_RestampsTheKeptInstancesToADeskThatStays()
    {
        await DeleteDeskAsync(DeskA);

        _world.InstanceDesk(_world.Shared).Should().Be(DeskB, "R78 fallback: the lowest non-headquarters desk of the molecule other than the deleted one");
        _world.InstanceDesk(_world.ThreeDesk).Should().Be(DeskB);
        _world.InstanceDesk(_world.ForeignOnly).Should().Be(DeskB);
        using var db = _world.Raw();
        (await db.ShiftInstances.AnyAsync(i => i.CompanyId == DeskA)).Should().BeFalse("no instance may point at the deleted desk");
    }

    [Fact]
    public async Task DeleteDesk_StillDeletesTheDesksOwnShiftDataAndTheDeskItself()
    {
        await DeleteDeskAsync(DeskA);

        _world.AssignmentsOf(DeskA).Should().BeEmpty("the desk's own assignments go, as before");
        _world.InstanceIds().Should().NotContain(new[] { _world.OwnOnly, _world.Empty }, "instances nobody else has a row on go, as before");
        using var db = _world.Raw();
        (await db.Companies.AnyAsync(c => c.Id == DeskA)).Should().BeFalse("the desk is deleted");
        (await db.Companies.CountAsync()).Should().Be(7, "only desk A is removed");
        _world.InstanceDesk(_world.OnB).Should().Be(DeskB, "another desk's own instance is untouched");
    }
}
