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
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.DeskReleaseWorld;
using OrganizationIndexModel = ShiftManager.Pages.Admin.Organization.IndexModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// D3 (PT-16 follow-up): both desk-delete pages, and the move handler's message, for a desk whose OWN shift types carry other desks'
/// assignments. The delete deletes the types and ShiftInstance.ShiftTypeId is ON DELETE CASCADE, so the delete refuses with the
/// number of shifts in the way and changes nothing; with nothing in the way it behaves as before. The localizer here returns
/// "key|arg,arg" so the test can see that the count reaches the message.
/// </summary>
public sealed class DeskDeleteRefusesOwnShiftTypesTests : IDisposable
{
    /// <summary>The caller is an administrator: these tests are about what the page does, not who may press the button.</summary>
    private static readonly IGrantService AdminGrants = ShiftManager.Tests.Helpers.RoleGuardWorld.AlwaysAdministrator();

    private const string RefusalKey = "Error_DeskShiftTypesCarryOtherDesksShifts";

    private readonly DeskReleaseWorld _world = Create();

    public void Dispose() => _world.Dispose();

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()])
            .Returns<string, object[]>((k, args) => new LocalizedString(k, k + "|" + string.Join(",", args)));
        return loc;
    }

    private static void Attach(PageModel model)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "999") }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
    }

    private async Task<(IActionResult Result, PageModel Model)> DeleteOnCompaniesPageAsync(int desk)
    {
        var concurrency = new Mock<IConcurrencyService>();
        concurrency
            .Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });

        using var db = _world.Filtered(DeskC);
        var model = new CompaniesModel(Localizer().Object, db, NullLogger<CompaniesModel>.Instance, Mock.Of<ISetupTaskService>(),
            Mock.Of<ICompanyCacheService>(), Mock.Of<IRoleService>(), concurrency.Object, Mock.Of<ICompanyMoleculeTransferService>(), AdminGrants);
        Attach(model);
        return (await model.OnPostDeleteCompanyAsync(desk), model);
    }

    private async Task<(IActionResult Result, PageModel Model)> DeleteOnOrganizationPageAsync(int desk)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), "ManageHierarchy", It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(true);

        using var db = _world.Filtered(DeskC);
        var model = new OrganizationIndexModel(Localizer().Object, db, Mock.Of<IHierarchyService>(), NullLogger<OrganizationIndexModel>.Instance,
            Mock.Of<ICompanyCacheService>(), grants.Object) { EntityId = desk };
        Attach(model);
        return (await model.OnPostDeleteCompanyAsync(), model);
    }

    [Fact]
    public async Task CompaniesPage_RefusesTheDelete_WithTheCount_AndChangesNothing()
    {
        _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 2);
        var before = _world.TakeSnapshot();

        var (result, model) = await DeleteOnCompaniesPageAsync(DeskA);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["ErrorMessage"].Should().Be(RefusalKey + "|2");
        model.TempData["SuccessMessage"].Should().BeNull();
        _world.TakeSnapshot().Should().BeEquivalentTo(before, "the refusal rolled everything back, desk A included");
    }

    [Fact]
    public async Task OrganizationPage_RefusesTheDelete_WithTheCount_AndChangesNothing()
    {
        _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 3);
        var before = _world.TakeSnapshot();

        var (result, model) = await DeleteOnOrganizationPageAsync(DeskA);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["ErrorMessage"].Should().Be(RefusalKey + "|3");
        model.TempData["SuccessMessage"].Should().BeNull();
        _world.TakeSnapshot().Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task CompaniesPage_StillDeletes_WhenTheDesksOwnTypesCarryOnlyItsOwnAssignments()
    {
        var own = _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 0);

        var (result, model) = await DeleteOnCompaniesPageAsync(DeskA);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["SuccessMessage"].Should().NotBeNull("the delete went through: " + model.TempData["ErrorMessage"]);
        using var db = _world.Raw();
        (await db.Companies.AnyAsync(c => c.Id == DeskA)).Should().BeFalse();
        (await db.ShiftTypes.AnyAsync(t => t.Id == own.TypeId)).Should().BeFalse("behaviour as before: the desk's own types go with it");
    }

    [Fact]
    public async Task OrganizationPage_StillDeletes_WhenTheDesksOwnTypesCarryOnlyItsOwnAssignments()
    {
        var own = _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 0);

        var (result, model) = await DeleteOnOrganizationPageAsync(DeskA);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["SuccessMessage"].Should().NotBeNull("the delete went through: " + model.TempData["ErrorMessage"]);
        using var db = _world.Raw();
        (await db.ShiftTypes.AnyAsync(t => t.Id == own.TypeId)).Should().BeFalse();
    }

    [Fact]
    public async Task CompaniesPage_ShowsTheMoveRefusalWithItsArgument()
    {
        var transfer = new Mock<ICompanyMoleculeTransferService>();
        transfer.Setup(t => t.MoveCompanyToMoleculeAsync(DeskA, M2, It.IsAny<int>()))
            .ReturnsAsync(new CompanyMoveResult(false, RefusalKey, "4"));

        using var db = _world.Filtered(DeskC);
        var model = new CompaniesModel(Localizer().Object, db, NullLogger<CompaniesModel>.Instance, Mock.Of<ISetupTaskService>(),
            Mock.Of<ICompanyCacheService>(), Mock.Of<IRoleService>(), Mock.Of<IConcurrencyService>(), transfer.Object, AdminGrants)
        {
            MoveCompanyId = DeskA,
            MoveTargetMoleculeId = M2
        };
        Attach(model);

        var result = await model.OnPostMoveCompanyAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["ErrorMessage"].Should().Be(RefusalKey + "|4", "the service's ErrorArg (the number of shifts) must reach the message");
    }

    [Fact]
    public async Task CompaniesPage_ShowsAnArgumentlessMoveErrorAsBefore()
    {
        var transfer = new Mock<ICompanyMoleculeTransferService>();
        transfer.Setup(t => t.MoveCompanyToMoleculeAsync(DeskA, M2, It.IsAny<int>()))
            .ReturnsAsync(new CompanyMoveResult(false, "Error_MoveSameMolecule"));

        using var db = _world.Filtered(DeskC);
        var model = new CompaniesModel(Localizer().Object, db, NullLogger<CompaniesModel>.Instance, Mock.Of<ISetupTaskService>(),
            Mock.Of<ICompanyCacheService>(), Mock.Of<IRoleService>(), Mock.Of<IConcurrencyService>(), transfer.Object, AdminGrants)
        {
            MoveCompanyId = DeskA,
            MoveTargetMoleculeId = M2
        };
        Attach(model);

        await model.OnPostMoveCompanyAsync();

        model.TempData["ErrorMessage"].Should().Be("Error_MoveSameMolecule");
    }
}
