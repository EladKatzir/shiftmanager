using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>The note × on the Chores grid must match DeleteTextEntry's rule: row owner, author, or assigner.</summary>
public sealed class ChoresTextEntryRemovabilityTests
{
    private const int Me = 7, Other = 8;

    private static (ChoresModel model, Mock<ICalendarTextEntryService> notes, Mock<IGrantService> grants) Make()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var notes = new Mock<ICalendarTextEntryService>();
        var grants = new Mock<IGrantService>();
        var model = new ChoresModel(
            db: null!, choreService: Mock.Of<IChoreService>(), choreTypeService: Mock.Of<IChoreTypeService>(),
            choreCategoryService: Mock.Of<IChoreCategoryService>(), grantService: grants.Object,
            companyContext: Mock.Of<ICompanyContext>(), localizer: localizer.Object,
            logger: NullLogger<ChoresModel>.Instance, textEntryService: notes.Object,
            calendarService: Mock.Of<IShiftCalendarService>(), justiceService: Mock.Of<IJusticeService>(),
            draftChoreService: Mock.Of<IDraftChoreService>(), draftLifecycle: Mock.Of<IDraftLifecycle>())
        { CurrentUserId = Me };
        return (model, notes, grants);
    }

    private static ExcelCalendarRow RowWithNote(int rowUserId, int noteId, out ExcelCalendarAssignment chip)
    {
        chip = new ExcelCalendarAssignment { Id = noteId, Name = "note", Role = "text-entry" };
        var cell = new ExcelCalendarCell();
        cell.Assignments.Add(chip);
        return new ExcelCalendarRow
        {
            Id = $"user-{rowUserId}",
            Cells = new Dictionary<DateOnly, ExcelCalendarCell> { [new DateOnly(2026, 10, 9)] = cell }
        };
    }

    private static List<AppUser> Users() => new()
    {
        new AppUser { Id = Me, CompanyId = 1 }, new AppUser { Id = Other, CompanyId = 1 }
    };

    [Fact]
    public async Task OwnRow_IsRemovable_WithoutConsultingGrants()
    {
        var (model, notes, grants) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });
        var row = RowWithNote(Me, 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, Users());

        chip.IsRemovableByViewer.Should().BeTrue();
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task NoteIAuthored_OnSomeoneElsesRow_IsRemovable()
    {
        var (model, notes, _) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Me });
        var row = RowWithNote(Other, 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, Users());

        chip.IsRemovableByViewer.Should().BeTrue();
    }

    [Fact]
    public async Task SomeoneElsesNote_OnSomeoneElsesRow_IsNotRemovable_ForANonAssigner()
    {
        var (model, notes, grants) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1)).ReturnsAsync(false);
        var row = RowWithNote(Other, 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, Users());

        chip.IsRemovableByViewer.Should().BeFalse();
    }

    [Fact]
    public async Task AnAssignerForTheRowsCompany_CanRemove()
    {
        var (model, notes, grants) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1)).ReturnsAsync(true);
        var row = RowWithNote(Other, 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, Users());

        chip.IsRemovableByViewer.Should().BeTrue();
    }

    [Fact]
    public async Task ChoreChips_AreLeftOnTheLegacyRule()
    {
        var (model, notes, _) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int>());
        var choreChip = new ExcelCalendarAssignment { Id = 5, Name = "Kitchen", Role = "#aabbcc" };
        var cell = new ExcelCalendarCell(); cell.Assignments.Add(choreChip);
        var row = new ExcelCalendarRow { Id = $"user-{Other}", Cells = new() { [new DateOnly(2026, 10, 9)] = cell } };

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, Users());

        choreChip.IsRemovableByViewer.Should().BeNull();
    }
}
