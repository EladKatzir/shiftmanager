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
using ShiftManager.Models.Validation;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using RequestsIndexModel = ShiftManager.Pages.Requests.IndexModel;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-18 review I-1 (and M-6): "every writer of a filled assignment uses the assignee's home desk". Two writers still put a
/// NEW person into an existing row and kept the old stamp: the Table's "change the person on a slot" handler and the manager's
/// swap approval, so the receiver's shift was stamped with the giver's desk (the N4 class PT-18 closes). The REST v1 swap
/// approval (<c>SwapRequestApiService</c>) is a protected contract (Q11) and is NOT changed here. M-6: a multi-desk person
/// (home desk A, member of desk B) filled from desk B's Table is stamped with A and still shows on B through the D10 membership
/// rule. Real SQLite, tenant filters ON.
/// </summary>
public sealed class SlotFillStampWritersTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static bool Succeeded(IActionResult result)
    {
        var value = result.Should().BeOfType<JsonResult>().Subject.Value!;
        return (bool)value.GetType().GetProperty("success")!.GetValue(value)!;
    }

    // ---- Table: change the person on a slot -----------------------------------------------------------------------

    [Fact]
    public async Task Table_ChangingThePersonOnASlot_StampsTheNewPersonsHomeDesk()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var req = _world.World.As(PersonShiftWorld.Colleague);

        var result = await req.Table().OnPostChangeUserAsync(new TableModel.ChangeUserRequest { AssignmentId = hq.SlotIds[0], NewUserId = PersonShiftWorld.Other });

        Succeeded(result).Should().BeTrue();
        var slot = (await _world.World.SlotAsync(hq.SlotIds[0]))!;
        slot.UserId.Should().Be(PersonShiftWorld.Other);
        slot.CompanyId.Should().Be(PersonShiftWorld.Foreign, "the slot now belongs to the desk of the person who holds it, not the previous holder's desk");
    }

    [Fact]
    public async Task Table_ChangingThePerson_TheNewPersonsDeskReadsTheRow_AndTheOldOneNoLonger()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using (var req = _world.World.As(PersonShiftWorld.Colleague))
            await req.Table().OnPostChangeUserAsync(new TableModel.ChangeUserRequest { AssignmentId = hq.SlotIds[0], NewUserId = PersonShiftWorld.Other });

        using var foreign = _world.ForDesk(PersonShiftWorld.Foreign);
        using var own = _world.ForDesk(PersonShiftWorld.Own);

        PersonShiftQueries.AssignmentsOfDesk(foreign, PersonShiftWorld.Foreign).Where(a => a.Id == hq.SlotIds[0]).Should().ContainSingle();
        PersonShiftQueries.AssignmentsOfDesk(own, PersonShiftWorld.Own).Where(a => a.Id == hq.SlotIds[0]).Should().BeEmpty();
    }

    // ---- Swap approval -------------------------------------------------------------------------------------------

    private RequestsIndexModel ApprovalPage(AppDbContext db)
    {
        var l = new Mock<IStringLocalizer<SharedResources>>();
        l.Setup(x => x[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        l.Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        var grants = new Mock<IGrantService>();
        grants.Setup(x => x.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync((int _, string key) => key == "ManagerHomeAccess");
        var assignment = new Mock<IShiftAssignmentService>();
        assignment.Setup(a => a.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        var director = new Mock<IDirectorService>();
        director.Setup(d => d.GetDirectorCompanyIdsAsync(It.IsAny<int>())).ReturnsAsync(new List<int>());
        var localization = new Mock<ICompanyLocalizationService>();
        localization.Setup(c => c.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync("Shift");
        var page = new RequestsIndexModel(l.Object, db, assignment.Object, Mock.Of<INotificationService>(),
            Mock.Of<ITraineeService>(), NullLogger<RequestsIndexModel>.Instance, director.Object, grants.Object,
            new ConcurrencyService(NullLogger<ConcurrencyService>.Instance), Mock.Of<IVacationApprovalService>(),
            Mock.Of<IFeatureFlagService>(), localization.Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, ShiftAssignScopeWorld.Admin.ToString(CultureInfo.InvariantCulture)),
                new Claim("CompanyId", PersonShiftWorld.Own.ToString(CultureInfo.InvariantCulture))
            }, "test"))
        };
        page.PageContext = new PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return page;
    }

    [Fact]
    public async Task SwapApproval_StampsTheReceiversHomeDesk_OnTheRowThatChangesHands()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Today.AddDays(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var swap = new SwapRequest
        {
            CompanyId = PersonShiftWorld.Own, FromAssignmentId = hq.SlotIds[0], FromUserId = PersonShiftWorld.Viewer,
            ToUserId = PersonShiftWorld.Other, Status = RequestStatus.Pending
        };
        _world.Db.SwapRequests.Add(swap);
        await _world.Db.SaveChangesAsync();
        using (var db = _world.ForDesk(PersonShiftWorld.Own))
        {
            var approved = await ApprovalPage(db).OnPostApproveSwapAsync(swap.Id);
            approved.Should().BeOfType<RedirectToPageResult>();
        }

        var row = await _world.Db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == hq.SlotIds[0]);
        row.UserId.Should().Be(PersonShiftWorld.Other, "the shift changed hands");
        row.CompanyId.Should().Be(PersonShiftWorld.Foreign, "the receiver's desk (home desk), not the giver's");
    }

    // ---- M-6: a multi-desk assignee -------------------------------------------------------------------------------

    [Fact]
    public async Task MultiDeskAssignee_FilledFromTheSecondDesk_IsStampedWithTheHomeDesk_AndStillShowsOnTheSecondDesk()
    {
        var slot = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Foreign, (null, null));
        using (var req = _world.World.As(PersonShiftWorld.Colleague))
        {
            var result = await req.Table().OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest { AssignmentId = slot.SlotIds[0], UserId = PersonShiftWorld.MultiDesk });
            Succeeded(result).Should().BeTrue();
        }

        (await _world.World.SlotAsync(slot.SlotIds[0]))!.CompanyId.Should().Be(PersonShiftWorld.Own, "her home desk");
        using var foreign = _world.ForDesk(PersonShiftWorld.Foreign);
        PersonShiftQueries.AssignmentsOfDesk(foreign, PersonShiftWorld.Foreign).Where(a => a.Id == slot.SlotIds[0]).Should()
            .ContainSingle("she is a member of desk B, so desk B keeps showing her shift (D10)");
    }
}
