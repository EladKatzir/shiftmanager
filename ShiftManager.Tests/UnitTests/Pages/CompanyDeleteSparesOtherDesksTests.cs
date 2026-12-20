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
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.DeskReleaseWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-16 (N1, S1): deleting a desk on /Admin/Companies must not delete another desk's shift assignments.
/// <c>OnPostDeleteCompanyAsync</c> used to delete the desk's own assignments and then every ShiftInstance stamped with the desk;
/// the instances are molecule-wide, so the database cascade took the assignments of desks B, C and D on them. Real SQLite with
/// foreign keys ON, the page model built over a context whose tenant filter is the admin's own desk (<see cref="DeskC"/>).
/// </summary>
public sealed class CompanyDeleteSparesOtherDesksTests : IDisposable
{
    /// <summary>The caller is an administrator: these tests are about what the page does, not who may press the button.</summary>
    private static readonly IGrantService AdminGrants = ShiftManager.Tests.Helpers.RoleGuardWorld.AlwaysAdministrator();

    private readonly DeskReleaseWorld _world = Create();

    public void Dispose() => _world.Dispose();

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return loc;
    }

    private async Task<(IActionResult Result, CompaniesModel Model)> DeleteDeskAsync(int deskId)
    {
        var concurrency = new Mock<IConcurrencyService>();
        concurrency
            .Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });

        using var db = _world.Filtered(DeskC);
        var model = new CompaniesModel(
            Localizer().Object, db, NullLogger<CompaniesModel>.Instance, Mock.Of<ISetupTaskService>(),
            Mock.Of<ICompanyCacheService>(), Mock.Of<IRoleService>(), concurrency.Object, Mock.Of<ICompanyMoleculeTransferService>(), AdminGrants);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "999") }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());

        var result = await model.OnPostDeleteCompanyAsync(deskId);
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

    [Fact]
    public async Task DeleteDesk_ADeskWithoutSharedInstances_DeletesExactlyWhatItDeletedBefore()
    {
        // The headquarters desk owns no shift data: the delete is just the desk row, and nothing else moves.
        var (_, model) = await DeleteDeskAsync(HqM1);

        model.TempData["SuccessMessage"].Should().NotBeNull(model.TempData["ErrorMessage"] as string);
        _world.InstanceIds().Should().HaveCount(9, "no instance was stamped with the headquarters desk");
        _world.AssignmentIds().Should().HaveCount(12);
    }
}
