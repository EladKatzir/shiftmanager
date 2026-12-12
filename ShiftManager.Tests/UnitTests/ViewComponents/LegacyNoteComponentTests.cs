using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.Rendering;
using Moq;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// LEG-03: the grid component decides, once per render, whether person notes (type B) open their details
/// (<see cref="ExcelCalendarTableViewModel.LegacyNotesEnabled"/>: the switch is on AND the grid has a scope to open them
/// under — the grid's enabled <see cref="AnnotationConfig"/>, else the scope its page / builder named), and — with the
/// switch on — gives every note chip that carries no verdict yet (the Shifts By Person grid; Chores computes its own) the
/// viewer's removability from the shared <see cref="LegacyTextEntryRemovability"/> rule, so no × is drawn that
/// <c>DeleteTextEntry</c> would answer 403 and none is hidden that it would allow. Switch off: nothing is asked, nothing set.
/// </summary>
public sealed class LegacyNoteComponentTests
{
    private const int Me = 7, Colleague = 21, OtherDeskUser = 31;
    private static readonly DateOnly Day = new(2026, 12, 13);

    private static ExcelCalendarTableViewModel GridWithNotes(params (string RowId, int ChipId, bool? Verdict)[] chips)
    {
        var rows = new List<ExcelCalendarRow>();
        foreach (var rowGroup in chips.GroupBy(c => c.RowId))
        {
            var shiftChipId = 900 + rows.Count;   // one shift chip per row, each with an id of its own (the first row's is 900)
            var cell = new ExcelCalendarCell();
            foreach (var (_, chipId, verdict) in rowGroup)
                cell.Assignments.Add(new ExcelCalendarAssignment { Id = chipId, Name = "note " + chipId, Role = "text-entry", IsRemovableByViewer = verdict });
            cell.Assignments.Add(new ExcelCalendarAssignment { Id = shiftChipId, Name = "Morning", ShiftTypeId = 1 });   // not a note: never touched
            rows.Add(new ExcelCalendarRow { Id = rowGroup.Key, Label = rowGroup.Key, Cells = { [Day] = cell } });
        }
        return new ExcelCalendarTableViewModel { StartDate = Day, EndDate = Day, CalendarType = "shifts", Rows = rows };
    }

    private static ExcelCalendarAssignment ChipOf(ExcelCalendarTableViewModel model, int id) =>
        model.Rows.SelectMany(r => r.Cells.Values).SelectMany(c => c.Assignments).Single(a => a.Id == id);

    private sealed record Rig(
        ExcelCalendarTableViewComponent Component, Mock<IGrantService> Grants, Mock<ICalendarTextEntryService> Notes,
        SqliteDbContextFixture Db) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private static async Task<Rig> MakeAsync(bool switchOn, bool signedIn = true, bool notePermission = true)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        var grants = new Mock<IGrantService>(MockBehavior.Strict);
        var notes = new Mock<ICalendarTextEntryService>(MockBehavior.Strict);
        var db = await SqliteDbContextFixture.CreateAsync();
        db.Db.Users.AddRange(
            new AppUser { Id = Me, DisplayName = "Me", Email = "me@leg03.test", CompanyId = 1 },
            new AppUser { Id = Colleague, DisplayName = "Colleague", Email = "colleague@leg03.test", CompanyId = 1 },
            new AppUser { Id = OtherDeskUser, DisplayName = "Other desk", Email = "other@leg03.test", CompanyId = 2, IsActive = false });
        await db.Db.SaveChangesAsync();

        var http = new DefaultHttpContext();
        if (signedIn)
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, Me.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"));
        var component = new ExcelCalendarTableViewComponent(
            Mock.Of<ICalendarRowOrderService>(), Mock.Of<ICalendarColumnWidthService>(), feature.Object,
            annotationGrid: null, grantService: grants.Object, textEntryService: notes.Object, db: db.Db)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };
        grants.Setup(g => g.HasCalendarNotePermissionAsync(Me)).ReturnsAsync(notePermission);
        return new Rig(component, grants, notes, db);
    }

    // ---- the decision ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, "overview:5", true)]
    [InlineData(false, "overview:5", false)]   // switch off: whatever the page named, nothing turns on
    [InlineData(true, "", false)]              // no scope: nothing to open a note under
    [InlineData(true, null, false)]
    public async Task ThePageNamedScope_TurnsPersonNotesOn_OnlyWithTheSwitchOnAndAScope(bool switchOn, string? scope, bool expected)
    {
        await using var rig = await MakeAsync(switchOn);
        var model = GridWithNotes();
        model.LegacyNoteScopeKey = scope;

        await rig.Component.InvokeAsync(model);

        model.LegacyNotesEnabled.Should().Be(expected);
    }

    [Fact]
    public async Task AnEnabledAnnotationConfig_ProvidesTheScope_AndWinsOverThePagesKey()
    {
        await using var rig = await MakeAsync(true);
        var model = GridWithNotes();
        model.AnnotationConfig = new AnnotationConfig { ScopeKey = "shifts:1:1:tab2", CalendarKey = "shifts:1:1" };
        model.LegacyNoteScopeKey = "overview:5";

        await rig.Component.InvokeAsync(model);

        model.AnnotationConfig.Enabled.Should().BeTrue();
        model.LegacyNotesEnabled.Should().BeTrue();
        model.LegacyNoteScopeKey.Should().Be("shifts:1:1:tab2", "the calendar level the grid shows");
    }

    [Fact]
    public async Task AConfigTheComponentCouldNotEnable_LeavesPersonNotesOff()
    {
        await using var rig = await MakeAsync(true);
        var model = GridWithNotes();
        model.AnnotationConfig = new AnnotationConfig { ScopeKey = "", CalendarKey = "" };   // the caller may not view any level

        await rig.Component.InvokeAsync(model);

        model.AnnotationConfig.Enabled.Should().BeFalse();
        model.LegacyNotesEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task AConfigTheComponentCouldNotEnable_YetThePageNamedAScope_TurnsPersonNotesOn_OnCallAllAreas()
    {
        // R126b: On-Call "all areas" has no calendar of its own (its config comes back without a scope), but every holder's note
        // opens under the holder's own area, which the badge carries; the page names a grid-level identity so the grid is on
        await using var rig = await MakeAsync(true);
        var model = GridWithNotes();
        model.AnnotationConfig = new AnnotationConfig { ScopeKey = "", CalendarKey = "" };
        model.LegacyNoteScopeKey = "onduty:all";

        await rig.Component.InvokeAsync(model);

        model.AnnotationConfig.Enabled.Should().BeFalse("the annotation surface stays off: there is no calendar to annotate");
        model.LegacyNotesEnabled.Should().BeTrue();
        model.LegacyNoteScopeKey.Should().Be("onduty:all");
    }

    [Fact]
    public async Task AConfigTheComponentCouldNotEnable_AndNoScopeNamedByThePage_StillLeavesPersonNotesOff()
    {
        await using var rig = await MakeAsync(true);
        var model = GridWithNotes();
        model.AnnotationConfig = new AnnotationConfig { ScopeKey = "", CalendarKey = "" };
        model.LegacyNoteScopeKey = null;

        await rig.Component.InvokeAsync(model);

        model.LegacyNotesEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task APageThatSetTheFlagItself_IsNotTrusted_WithTheSwitchOff()
    {
        await using var rig = await MakeAsync(false);
        var model = GridWithNotes();
        model.LegacyNoteScopeKey = "overview:5";
        model.LegacyNotesEnabled = true;

        await rig.Component.InvokeAsync(model);

        model.LegacyNotesEnabled.Should().BeFalse();
    }

    // ---- the removability of the chips without a verdict -------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOn_ANoteChipWithoutAVerdict_GetsTheServersAnswer()
    {
        await using var rig = await MakeAsync(true);
        rig.Notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>()))
            .ReturnsAsync(new Dictionary<int, int> { [1] = Colleague, [2] = Me, [3] = Colleague, [4] = Colleague });
        rig.Grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1)).ReturnsAsync(false);
        rig.Grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2)).ReturnsAsync(true);
        var model = GridWithNotes(
            ("user-21", 1, null),            // a colleague's row, written by the colleague, no assign tier for their desk: no
            ("user-21", 2, null),            // ... one the viewer wrote: yes
            ("user-7", 3, null),             // the viewer's own row: yes
            ("user-31", 4, null));           // a DEACTIVATED user of desk 2, where the viewer holds the assign tier: yes
        model.LegacyNoteScopeKey = "overview:1";

        await rig.Component.InvokeAsync(model);

        ChipOf(model, 1).IsRemovableByViewer.Should().BeFalse();
        ChipOf(model, 2).IsRemovableByViewer.Should().BeTrue();
        ChipOf(model, 3).IsRemovableByViewer.Should().BeTrue();
        ChipOf(model, 4).IsRemovableByViewer.Should().BeTrue();
        ChipOf(model, 900).IsRemovableByViewer.Should().BeNull("a shift chip is not a note: its rule is not this one");
    }

    [Fact]
    public async Task WithoutTheNotePermission_EveryNoteChipIsRefused_AndNothingElseIsAsked()
    {
        await using var rig = await MakeAsync(true, notePermission: false);
        var model = GridWithNotes(("user-7", 1, null), ("user-21", 2, null));

        await rig.Component.InvokeAsync(model);

        ChipOf(model, 1).IsRemovableByViewer.Should().BeFalse("DeleteTextEntry answers 403 before it looks at the row");
        ChipOf(model, 2).IsRemovableByViewer.Should().BeFalse();
        rig.Notes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AChipThatAlreadyHasAVerdict_IsNotAskedAgain_ChoresComputesItsOwn()
    {
        await using var rig = await MakeAsync(true);
        rig.Notes.Setup(n => n.GetAuthorIdsAsync(It.Is<IEnumerable<int>>(ids => ids.Single() == 2)))
            .ReturnsAsync(new Dictionary<int, int> { [2] = Colleague });
        rig.Grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1)).ReturnsAsync(true);
        var model = GridWithNotes(("user-21", 1, false), ("user-21", 2, null));

        await rig.Component.InvokeAsync(model);

        ChipOf(model, 1).IsRemovableByViewer.Should().BeFalse("the page's verdict stands");
        ChipOf(model, 2).IsRemovableByViewer.Should().BeTrue();
    }

    [Fact]
    public async Task ANoteChipOnARowThatIsNoPerson_IsRefused()
    {
        await using var rig = await MakeAsync(true);
        rig.Notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Me });
        var model = GridWithNotes(("shift-100", 1, null));

        await rig.Component.InvokeAsync(model);

        ChipOf(model, 1).IsRemovableByViewer.Should().BeFalse();
    }

    [Fact]
    public async Task WithTheSwitchOff_NoVerdictIsComputed_AndNothingIsAsked()
    {
        await using var rig = await MakeAsync(false);
        var model = GridWithNotes(("user-21", 1, null), ("user-7", 2, null));

        await rig.Component.InvokeAsync(model);

        ChipOf(model, 1).IsRemovableByViewer.Should().BeNull("the legacy rule (the grid's own read-only state) stays");
        ChipOf(model, 2).IsRemovableByViewer.Should().BeNull();
        rig.Grants.VerifyNoOtherCalls();
        rig.Notes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WithNoSignedInUser_NoVerdictIsComputed()
    {
        await using var rig = await MakeAsync(true, signedIn: false);
        var model = GridWithNotes(("user-21", 1, null));

        await rig.Component.InvokeAsync(model);

        ChipOf(model, 1).IsRemovableByViewer.Should().BeNull();
        rig.Grants.VerifyNoOtherCalls();
    }
}
