using System.Data.Common;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-02: what a Shifts grid loads as annotations (05 §9) — through the REAL <see cref="ExcelCalendarTableViewComponent"/>
/// and <see cref="CalendarAnnotationGridBuilder"/> over real SQLite and the real resolver / authorizer:
/// <list type="bullet">
/// <item>annotations load ONLY while the switch is on (and then exactly two annotation queries, whatever the grid's size);</item>
/// <item>the page's tab id reaches the read: a tab sees its own level plus the calendar level as the inherited level;</item>
/// <item>the Text calendar (a second job type of the molecule, not Tech) never shows Alhut's slot text;</item>
/// <item>a calendar the caller may not view loads nothing and turns the surface off for the render;</item>
/// <item>write rights are the authorizer's, per row — never inferred from the grid's read-only state.</item>
/// </list>
/// </summary>
public sealed class ShiftsAnnotationLoadTests : IAsyncLifetime
{
    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static List<ExcelCalendarRow> ShiftRows(params int[] shiftTypeIds) =>
        shiftTypeIds.Select(id => new ExcelCalendarRow { Id = $"shift-{id}", Label = $"S{id}" }).ToList();

    private static ExcelCalendarTableViewModel Grid(AnnotationConfig? config, List<ExcelCalendarRow> rows, bool readOnly = false) => new()
    {
        StartDate = W.D,
        EndDate = W.D.AddDays(6),
        ViewMode = "week",
        CalendarType = "shifts",
        Rows = rows,
        TotalRows = rows.Count + 1,
        IsReadOnly = readOnly,
        AnnotationConfig = config
    };

    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int AnnotationQueries { get; private set; }
        public int Total { get; private set; }

        private void Count(DbCommand command)
        {
            Total++;
            if (command.CommandText.Contains("CalendarFreeText", StringComparison.Ordinal)
                || command.CommandText.Contains("CalendarCellNote", StringComparison.Ordinal))
                AnnotationQueries++;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }
    }

    private async Task<ExcelCalendarTableViewModel> InvokeAsync(int userId, ExcelCalendarTableViewModel model,
        bool switchOn = true, QueryCounter? counter = null)
    {
        using var caller = World.As(userId);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        // Annotation reads go through a context that counts the SQL the render issues.
        var db = counter is null
            ? caller.Db
            : new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(World.Options).AddInterceptors(counter).Options, caller.Tenant);
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(db, new W.FixedTime(W.D)), new W.FixedTime(W.D));
        var component = new ExcelCalendarTableViewComponent(Mock.Of<ICalendarRowOrderService>(),
            Mock.Of<ICalendarColumnWidthService>(), feature.Object, builder)
        {
            // View(model) only builds the result; nothing is rendered here (the grid markup has its own render tests).
            ViewEngine = Mock.Of<Microsoft.AspNetCore.Mvc.ViewEngines.ICompositeViewEngine>(),
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = caller.Http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };

        await component.InvokeAsync(model);
        if (counter is not null)
            db.Dispose();
        return model;
    }

    // ---- the switch ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOff_NothingIsLoaded_AndNoAnnotationQueryRuns()
    {
        await _h.SaveFreeTextAsync(H.Slot(H.ShiftsM1, W.AlhutMorning), "slot text", 0, W.PMoleculeAdmin);
        var counter = new QueryCounter();

        var model = await InvokeAsync(W.PEmployee, Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning)),
            switchOn: false, counter);

        model.Annotations.Should().BeNull();
        model.AnnotationConfig!.Enabled.Should().BeFalse();
        counter.AnnotationQueries.Should().Be(0);
    }

    [Fact]
    public async Task WithoutAConfig_ThePageNamedNoCalendar_NothingIsLoaded()
    {
        var counter = new QueryCounter();

        var model = await InvokeAsync(W.PEmployee, Grid(null, ShiftRows(W.AlhutMorning)), switchOn: true, counter);

        model.Annotations.Should().BeNull();
        counter.AnnotationQueries.Should().Be(0);
    }

    [Fact]
    public async Task WithTheSwitchOn_TheGridLoadsItsSlotTextAndCounts_WithExactlyTwoAnnotationQueries()
    {
        var slot = H.Slot(H.ShiftsM1, W.AlhutMorning);
        await _h.SaveFreeTextAsync(slot, "Gate closed", 0, W.PMoleculeAdmin);
        await _h.CreateNoteAsync(slot, "bring keys", W.PEmployee);
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "Holiday", 0, W.PMoleculeAdmin);
        var counter = new QueryCounter();

        var model = await InvokeAsync(W.PEmployee,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning, W.AlhutEvening, W.SharedTactical)),
            switchOn: true, counter);

        model.AnnotationConfig!.Enabled.Should().BeTrue();
        counter.AnnotationQueries.Should().Be(2, "one read of the free texts and one of the notes, whatever the grid's size");
        var view = model.Annotations!.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!;
        view.Preview.Should().Be("Gate closed");
        view.NoteCount.Should().Be(1);
        view.Version.Should().Be(1);
        model.Annotations.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!.Preview.Should().Be("Holiday");
        model.Annotations.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutEvening).Should().BeNull("a slot with nothing has no entry");
    }

    [Fact]
    public async Task TheTabIdIsPassed_ATabSeesItsOwnLevel_AndTheCalendarLevelAsInherited()
    {
        var slotAll = H.Slot(H.ShiftsM1, W.AlhutMorning);
        var slotGeo = H.Slot(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo), W.AlhutMorning);
        var slotTacti = H.Slot(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabTacti), W.AlhutMorning);
        await _h.SaveFreeTextAsync(slotAll, "all level", 0, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(slotGeo, "geo level", 0, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(slotTacti, "tacti level", 0, W.PMoleculeAdmin);

        var onGeo = (await InvokeAsync(W.PEmployee,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, W.TabGeo), ShiftRows(W.AlhutMorning)))).Annotations!
            .Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!;
        var onAll = (await InvokeAsync(W.PEmployee,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning)))).Annotations!
            .Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!;

        onGeo.Preview.Should().Be("geo level");
        onGeo.Inherited.Should().ContainSingle().Which.Should().Match<InheritedAnnotationView>(
            i => i.IsCalendarLevel && i.Preview == "all level");
        onAll.Preview.Should().Be("all level");
        onAll.Inherited.Select(i => (i.Name, i.Preview)).Should().BeEquivalentTo(new[] { ("Geo", "geo level"), ("Tacti", "tacti level") });
    }

    [Fact]
    public async Task TheTextCalendar_ExcludesAlhutsSlotText()
    {
        // A shift type with no job type is shared by the Alhut and Text calendars, but an annotation belongs to ONE calendar:
        // what is written on Alhut's calendar must not show on the Text calendar (same molecule, other job type).
        await _h.SaveFreeTextAsync(H.Slot(H.ShiftsM1, W.SharedTactical), "alhut only", 0, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "alhut header", 0, W.PMoleculeAdmin);

        var text = await InvokeAsync(W.PMoleculeAdmin,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Text, null), ShiftRows(W.TextOnly, W.SharedTactical)));
        var alhut = await InvokeAsync(W.PMoleculeAdmin,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning, W.SharedTactical)));

        text.Annotations!.Cells.Should().BeEmpty("nothing of Alhut's calendar leaks into the Text calendar");
        alhut.Annotations!.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.SharedTactical)!.Preview.Should().Be("alhut only");
        alhut.Annotations.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!.Preview.Should().Be("alhut header");
    }

    [Fact]
    public async Task OnlyTheDisplayedRowsAnchorsAreLoaded_AndOnlyTheDisplayedDays()
    {
        await _h.SaveFreeTextAsync(H.Person(H.ShiftsM1, W.PEmployee), "a person's day", 0, W.PEmployee);
        await _h.SaveFreeTextAsync(H.Slot(H.ShiftsM1, W.AlhutMorning, W.D.AddDays(30)), "next month", 0, W.PMoleculeAdmin);

        var model = await InvokeAsync(W.PEmployee,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning)));

        model.Annotations!.Cells.Should().BeEmpty("a By Shift grid draws no person-day anchors, and the range is the displayed week");
    }

    // ---- who may see it ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ACalendarTheCallerMayNotView_LoadsNothing_AndTurnsTheSurfaceOffForTheRender()
    {
        await _h.SaveFreeTextAsync(H.Slot(H.ShiftsM1, W.AlhutMorning), "hidden", 0, W.PMoleculeAdmin);
        var counter = new QueryCounter();

        var otherMolecule = await InvokeAsync(W.POtherMoleculeAdmin,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning)), switchOn: true, counter);
        var otherProject = await InvokeAsync(W.PP2Manager,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning)));

        otherMolecule.Annotations.Should().BeNull();
        otherMolecule.AnnotationConfig!.Enabled.Should().BeFalse();
        counter.AnnotationQueries.Should().Be(0, "the resolver says no before any annotation is read");
        otherProject.Annotations.Should().BeNull();
        otherProject.AnnotationConfig!.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task WriteRights_AreTheAuthorizersPerRow_NotTheGridsReadOnlyState()
    {
        var rows = ShiftRows(W.AlhutMorning);
        rows.Add(new ExcelCalendarRow { Id = $"user-{W.PEmployee}", Label = "me" });
        rows.Add(new ExcelCalendarRow { Id = $"user-{W.PLead}", Label = "lead" });
        await _h.SaveFreeTextAsync(H.Slot(H.ShiftsM1, W.AlhutMorning), "slot", 0, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(H.Person(H.ShiftsM1, W.PEmployee), "mine", 0, W.PEmployee);

        var employee = await InvokeAsync(W.PEmployee, Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), rows, readOnly: true));
        var admin = await InvokeAsync(W.PMoleculeAdmin, Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), rows, readOnly: true));

        employee.Annotations!.Row($"shift-{W.AlhutMorning}")!.Value.Writable.Should().BeFalse("an employee does not write a slot");
        employee.Annotations.Row($"user-{W.PEmployee}")!.Value.Writable.Should().BeTrue("Self: an employee writes their own day, even on a read-only grid");
        employee.Annotations.Row($"user-{W.PLead}")!.Value.Writable.Should().BeFalse();
        employee.Annotations.HeaderWritable.Should().BeFalse();
        employee.Annotations.Cell(AnnotationAnchorKind.PersonDay, W.D, W.PEmployee)!.CanWrite.Should().BeTrue();
        employee.Annotations.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!.CanWrite.Should().BeFalse();

        admin.Annotations!.Row($"shift-{W.AlhutMorning}")!.Value.Writable.Should().BeTrue();
        admin.Annotations.HeaderWritable.Should().BeTrue();
        admin.Annotations.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!.CanWrite.Should().BeTrue();
    }

    [Fact]
    public async Task ARowThatIsNoAnchor_HasNoRowAnchor()
    {
        var rows = new List<ExcelCalendarRow> { new() { Id = "weird-row", Label = "x" }, new() { Id = "shift-abc", Label = "y" } };

        var model = await InvokeAsync(W.PMoleculeAdmin, Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), rows));

        model.Annotations!.Rows.Should().BeEmpty();
    }

    // ---- the other grid calendars: the same loader, their own row ids ----------------------------------------------------

    [Fact]
    public async Task TheChoresGrid_LoadsPersonDayAnchors_FromItsUserRows()
    {
        var chores = CalendarRef.Chores(W.Molecule1);
        await _h.SaveFreeTextAsync(H.Person(chores, W.PEmployee), "mine", 0, W.PEmployee);
        var model = Grid(AnnotationConfig.ForChores(W.Molecule1), new List<ExcelCalendarRow>
        {
            new() { Id = $"user-{W.PEmployee}", Label = "me" }, new() { Id = $"user-{W.PLead}", Label = "lead" }
        });
        model.CalendarType = "chores";

        var result = await InvokeAsync(W.PEmployee, model);

        result.Annotations!.Cell(AnnotationAnchorKind.PersonDay, W.D, W.PEmployee)!.Preview.Should().Be("mine");
        result.Annotations.Row($"user-{W.PEmployee}")!.Value.Should().Be(new AnnotationRowAnchor(AnnotationAnchorKind.PersonDay, W.PEmployee, true));
        result.Annotations.Row($"user-{W.PLead}")!.Value.Writable.Should().BeFalse();
    }

    [Fact]
    public async Task TheOnCallGrid_LoadsDutySlotAnchors_FromItsDutyTypeRows()
    {
        var onDuty = CalendarRef.OnDuty(W.Area1);
        await _h.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D, 0), "hakam note", 0, W.PAssigner);
        var model = Grid(AnnotationConfig.ForOnDuty(W.Area1), new List<ExcelCalendarRow> { new() { Id = "dutytype-0", Label = "Hakam" } });
        model.CalendarType = "oncall";

        var asAssigner = await InvokeAsync(W.PAssigner, model);

        asAssigner.Annotations!.Cell(AnnotationAnchorKind.DutySlot, W.D, 0)!.Preview.Should().Be("hakam note");
        asAssigner.Annotations.Row("dutytype-0")!.Value.Should().Be(new AnnotationRowAnchor(AnnotationAnchorKind.DutySlot, 0, true));
    }

    [Fact]
    public async Task TheCellsViewsCarryTheTabColorForTheDot_AsStored()
    {
        // The dot colour travels as stored; the partial sanitises it (ColorUtilities.SanitizeHexColor) before it is a style.
        var tab = await World.Db.ShiftTabs.IgnoreQueryFilters().SingleAsync(t => t.Id == W.TabGeo);
        tab.Color = "#F0C14B";
        await World.Db.SaveChangesAsync();
        World.Db.ChangeTracker.Clear();
        await _h.SaveFreeTextAsync(H.Slot(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo), W.AlhutMorning), "geo", 0, W.PMoleculeAdmin);

        var model = await InvokeAsync(W.PEmployee,
            Grid(AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null), ShiftRows(W.AlhutMorning)));

        var inherited = model.Annotations!.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning)!.Inherited.Single();
        inherited.TabColor.Should().Be("#F0C14B");
        ColorUtilities.SanitizeHexColor(inherited.TabColor).Should().Be("#F0C14B");
    }
}
