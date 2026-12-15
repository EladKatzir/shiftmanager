using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Assignments;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-12b (O4e + sweep 2): the assign sheet's heading printed <c>Type.Name</c> / the raw resx key (English) and the "removed
/// from a shift" notification asked the resolver for the INSTANCE's desk. The heading is resolved in the viewer's language and
/// the notification names the shift for the viewing desk. Real SQLite with the real tenant resolver (request scope of the kit).
/// </summary>
public sealed class AssignmentsManageNamesTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public AssignmentsManageNamesTests()
    {
        var type = _world.Db.ShiftTypes.Find(PersonShiftWorld.Normal)!;
        type.NameEn = "manager morning";
        type.NameHe = "אחמש בוקר";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose() => _world.Dispose();

    private static ManageModel Manage(ShiftAssignScopeWorld.RequestScope req, ICompanyLocalizationService names, INotificationService notifications, int shiftTypeId)
    {
        var model = ActivatorUtilities.CreateInstance<ManageModel>(req.Services, names, notifications);
        model.PageContext = new PageContext { HttpContext = req.Http };
        model.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(req.Http, Mock.Of<Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider>());
        model.ShiftTypeId = shiftTypeId;
        model.Date = PersonShiftWorld.Day(2);
        return model;
    }

    [Fact]
    public async Task Heading_InHebrew_IsTheHebrewTypeName()
    {
        using var he = UiCulture.Set("he-IL");
        using var req = _world.World.As(PersonShiftWorld.Colleague);
        var model = Manage(req, new ShiftNameResolverDouble().Object, Mock.Of<INotificationService>(), PersonShiftWorld.Normal);

        await model.OnGetAsync();

        model.TypeDisplayName.Should().Be("אחמש בוקר");
    }

    [Fact]
    public async Task Heading_InEnglish_IsTheEnglishTypeName()
    {
        using var en = UiCulture.Set("en-US");
        using var req = _world.World.As(PersonShiftWorld.Colleague);
        var model = Manage(req, new ShiftNameResolverDouble().Object, Mock.Of<INotificationService>(), PersonShiftWorld.Normal);

        await model.OnGetAsync();

        model.TypeDisplayName.Should().Be("manager morning");
    }

    [Fact]
    public async Task Heading_IsResolvedForTheViewersDesk()
    {
        using var he = UiCulture.Set("he-IL");
        using var req = _world.World.As(PersonShiftWorld.Colleague);
        var resolver = new ShiftNameResolverDouble();
        var model = Manage(req, resolver.Object, Mock.Of<INotificationService>(), PersonShiftWorld.Normal);

        await model.OnGetAsync();

        resolver.Calls.Should().NotBeEmpty();
        resolver.Calls.Should().OnlyContain(c => c.CompanyId == ShiftAssignScopeWorld.HomeDeskOf(PersonShiftWorld.Colleague) && c.Culture == "he-IL");
    }

    [Fact]
    public async Task RemoveNotification_NamesTheShiftForTheViewingDesk_NotTheInstancesDesk()
    {
        // The instance is stamped with ANOTHER desk (the creator's); the person who removes the slot views from their own desk.
        var created = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Foreign, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");
        using var req = _world.World.As(PersonShiftWorld.Colleague);
        var resolver = new ShiftNameResolverDouble();
        var notifications = new Mock<INotificationService>();
        var model = Manage(req, resolver.Object, notifications.Object, PersonShiftWorld.Normal);

        await model.OnPostRemoveAsync(created.SlotIds[0]);

        var viewerDesk = ShiftAssignScopeWorld.HomeDeskOf(PersonShiftWorld.Colleague);
        viewerDesk.Should().NotBe(PersonShiftWorld.Foreign);
        resolver.Calls.Should().ContainSingle().Which.CompanyId.Should().Be(viewerDesk);
        notifications.Verify(n => n.CreateShiftRemovedNotificationAsync(PersonShiftWorld.Viewer, "אחמש בוקר",
            PersonShiftWorld.Day(2), It.IsAny<TimeOnly>(), It.IsAny<TimeOnly>()), Times.Once);
    }
}
