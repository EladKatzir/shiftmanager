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

/// <summary>
/// The note × on the Chores grid must follow DeleteTextEntry's rules: the viewer needs note permission first
/// (the endpoint 403s without it), then must be the row owner, the note's author, or an assigner for the row
/// user's company.
/// </summary>
public sealed class ChoresTextEntryRemovabilityTests
{
    private const int Me = 7, Other = 8, OtherCompanyUser = 9, UnknownUser = 99;

    private static (ChoresModel model, Mock<ICalendarTextEntryService> notes, Mock<IGrantService> grants) Make()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var notes = new Mock<ICalendarTextEntryService>();
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasCalendarNotePermissionAsync(Me)).ReturnsAsync(true);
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
        => RowWithNote($"user-{rowUserId}", noteId, out chip);

    private static ExcelCalendarRow RowWithNote(string rowId, int noteId, out ExcelCalendarAssignment chip)
    {
        chip = new ExcelCalendarAssignment { Id = noteId, Name = "note", Role = "text-entry" };
        var cell = new ExcelCalendarCell();
        cell.Assignments.Add(chip);
        return new ExcelCalendarRow
        {
            Id = rowId,
            Cells = new Dictionary<DateOnly, ExcelCalendarCell> { [new DateOnly(2026, 10, 9)] = cell }
        };
    }

    private static List<AppUser> Users() => new()
    {
        new AppUser { Id = Me, CompanyId = 1 }, new AppUser { Id = Other, CompanyId = 1 }
    };

    [Fact]
    public async Task OwnRow_IsRemovable_WithoutConsultingTheAssignCheck()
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
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1), Times.Once);
    }

    [Fact]
    public async Task WithoutNotePermission_NoNoteIsRemovable_EvenOnTheViewersOwnRow()
    {
        var (model, notes, grants) = Make();
        grants.Setup(g => g.HasCalendarNotePermissionAsync(Me)).ReturnsAsync(false);
        // Set up so that, absent the gate, the viewer's authorship would make the other row's note removable too.
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [2] = Me });
        var ownRow = RowWithNote(Me, 1, out var ownChip);
        var otherRow = RowWithNote(Other, 2, out var otherChip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { ownRow, otherRow }, Users());

        ownChip.IsRemovableByViewer.Should().BeFalse("DeleteTextEntry 403s without note permission, even for the row owner");
        otherChip.IsRemovableByViewer.Should().BeFalse();
        notes.Verify(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>()), Times.Never);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AnAssignerForOnlyTheRowUsersCompany_CanRemove_ANoteOnAnotherCompanysRow()
    {
        var (model, notes, grants) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1)).ReturnsAsync(false);
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2)).ReturnsAsync(true);
        var users = Users();
        users.Add(new AppUser { Id = OtherCompanyUser, CompanyId = 2 });
        var row = RowWithNote(OtherCompanyUser, 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, users);

        chip.IsRemovableByViewer.Should().BeTrue();
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2), Times.Once);
    }

    [Fact]
    public async Task AnAssignerForOnlyTheViewersOwnCompany_CannotRemove_ANoteOnAnotherCompanysRow()
    {
        var (model, notes, grants) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1)).ReturnsAsync(true);
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2)).ReturnsAsync(false);
        var users = Users();
        users.Add(new AppUser { Id = OtherCompanyUser, CompanyId = 2 });
        var row = RowWithNote(OtherCompanyUser, 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, users);

        chip.IsRemovableByViewer.Should().BeFalse();
    }

    [Fact]
    public async Task ARowThatIsNotAUserRow_IsNotRemovable_EvenForTheNotesAuthor()
    {
        var (model, notes, grants) = Make();
        // The viewer authored the note, so only the row-id parse can refuse it.
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Me });
        var row = RowWithNote("dutytype-5", 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, Users());

        chip.IsRemovableByViewer.Should().BeFalse();
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task ARowUserAbsentFromTheUserList_IsNotRemovable_AndTheAssignCheckIsNotAsked()
    {
        var (model, notes, grants) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });
        var row = RowWithNote(UnknownUser, 1, out var chip);

        await model.ApplyTextEntryRemovabilityAsync(new List<ExcelCalendarRow> { row }, Users());

        chip.IsRemovableByViewer.Should().BeFalse("without the row user's company there is no company to check the assign tier against");
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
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
