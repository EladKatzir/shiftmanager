using System.Globalization;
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
/// PT-13b (O4c, PD-1): the Admin/Users role-change guards ("cannot become a Trainee while holding upcoming shifts", "a
/// Trainee's upcoming shadowing is cancelled on promotion") counted the person's assignments through the tenant filter on
/// the instance. A person whose shifts sit on instances stamped with another desk passed the guard (the role changed under
/// live shifts; a trainee's shadowing was not cancelled). Real SQLite, the viewed desk's tenant filters ON.
/// </summary>
public sealed class UsersRoleChangeGuardCrossDeskTests : IDisposable
{
    private static readonly DateOnly UtcToday = DateOnly.FromDateTime(DateTime.UtcNow);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<ITraineeService> _trainees = new();
    private readonly Mock<IDirectorService> _director = new();

    public UsersRoleChangeGuardCrossDeskTests()
    {
        _grants.Setup(g => g.HasGrantAsync(ShiftAssignScopeWorld.Admin, "AdminAccess")).ReturnsAsync(true);
        _director.Setup(d => d.CanAssignRoleAsync(It.IsAny<UserRole>())).ReturnsAsync(true);
        _trainees.Setup(t => t.CancelAllShadowingAssignmentsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(1);
    }

    public void Dispose() => _world.Dispose();

    private UsersModel Build(AppDbContext db, out TempDataDictionary tempData)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int>()))
            .Returns<Func<Task<int>>, string, int>(async (save, _, _) =>
            {
                await save();
                return new ConcurrencySaveResult(Success: true);
            });

        var model = new UsersModel(
            localizer.Object, db, NullLogger<UsersModel>.Instance,
            Mock.Of<ICompanyContext>(), _director.Object, _trainees.Object,
            Mock.Of<IAuditLogService>(), Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            _grants.Object, Mock.Of<IRoleService>(), Mock.Of<IJobTypeService>(),
            concurrency.Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own), Mock.Of<IHierarchyService>(),
            Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(),
            Mock.Of<ICompanyMembershipService>(), new ChoreCategoryService(db));

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, ShiftAssignScopeWorld.Admin.ToString(CultureInfo.InvariantCulture))
            }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = http };
        tempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        model.TempData = tempData;
        return model;
    }

    private async Task<UserRole> RoleOfAsync(int userId)
        => (await _world.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == userId)).Role;

    [Fact]
    public async Task ToTrainee_IsRefused_WhenTheUserHoldsAnUpcomingShiftOnAnHqStampedInstance()
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Build(db, out var tempData);

        var result = await model.OnPostRoleAsync(PersonShiftWorld.Viewer, roleTemplateId: 0, role: nameof(UserRole.Trainee));

        result.Should().BeOfType<RedirectToPageResult>();
        ((string?)tempData["ErrorMessage"]).Should().StartWith("Error_CannotChangeToTrainee_ActiveShifts",
            "the person has an upcoming shift whichever desk stamped its instance");
        (await RoleOfAsync(PersonShiftWorld.Viewer)).Should().Be(UserRole.Employee, "the guard refused: nothing changed");
    }

    [Fact]
    public async Task ToTrainee_IsRefused_WhenTheUserHoldsAnUpcomingShiftOnTheirOwnDesksInstance()
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Build(db, out var tempData);

        await model.OnPostRoleAsync(PersonShiftWorld.Viewer, 0, nameof(UserRole.Trainee));

        ((string?)tempData["ErrorMessage"]).Should().StartWith("Error_CannotChangeToTrainee_ActiveShifts");
        (await RoleOfAsync(PersonShiftWorld.Viewer)).Should().Be(UserRole.Employee);
    }

    [Fact]
    public async Task ToTrainee_IsNotRefused_ForAUserWhoseOnlyShiftsAreAnotherPersons()
    {
        // Viewer's row is on the instance; the person being demoted (Other) has none: the guard is per person.
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Build(db, out var tempData);

        await model.OnPostRoleAsync(PersonShiftWorld.Other, 0, nameof(UserRole.Trainee));

        tempData.ContainsKey("ErrorMessage").Should().BeFalse("the guard does not refuse a person with no upcoming shift of their own");
        (await RoleOfAsync(PersonShiftWorld.Other)).Should().Be(UserRole.Trainee);
    }

    [Fact]
    public async Task ToTrainee_IgnoresPastShifts()
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(-2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Build(db, out var tempData);

        await model.OnPostRoleAsync(PersonShiftWorld.Viewer, 0, nameof(UserRole.Trainee));

        tempData.ContainsKey("ErrorMessage").Should().BeFalse();
        (await RoleOfAsync(PersonShiftWorld.Viewer)).Should().Be(UserRole.Trainee);
    }

    [Fact]
    public async Task TraineePromotion_CancelsUpcomingShadowing_OnAnHqStampedInstance()
    {
        var shadowed = _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var slot = await _world.Db.ShiftAssignments.IgnoreQueryFilters().SingleAsync(a => a.Id == shadowed.SlotIds[0]);
        slot.TraineeUserId = PersonShiftWorld.Trainee;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Build(db, out _);

        await model.OnPostRoleAsync(PersonShiftWorld.Trainee, 0, nameof(UserRole.Employee));

        _trainees.Verify(t => t.CancelAllShadowingAssignmentsAsync(PersonShiftWorld.Trainee, "RoleChanged", ShiftAssignScopeWorld.Admin), Times.Once,
            "the trainee's upcoming shadowing is cancelled whichever desk stamped the instance");
    }

    [Fact]
    public async Task TraineePromotion_DoesNotCancel_WhenNothingIsShadowed()
    {
        _world.Add(PersonShiftWorld.Normal, UtcToday.AddDays(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Build(db, out _);

        await model.OnPostRoleAsync(PersonShiftWorld.Trainee, 0, nameof(UserRole.Employee));

        _trainees.Verify(t => t.CancelAllShadowingAssignmentsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }
}
