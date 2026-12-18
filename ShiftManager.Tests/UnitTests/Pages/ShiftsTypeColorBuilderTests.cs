using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11 (A2, A.3.4 / A.3.7): what the Shifts page builders put on the grid model for a CUSTOM shift type that carries a colour: the By Shift row
/// (<see cref="ExcelCalendarRow.TypeColor"/> / <see cref="ExcelCalendarRow.TypeText"/>), every chip of a coloured type (<see cref="ExcelCalendarAssignment.TypeFill"/> /
/// <see cref="ExcelCalendarAssignment.TypeText"/>, By Shift and By Person, live and staged in a draft), and the colour key
/// (<see cref="ExcelCalendarTableViewModel.TypeColorLegend"/>). A type that is not custom (HOME, a built-in key, OFFLINE, the Tech types) is never coloured, whatever
/// <c>RowColor</c> it carries (the seed writes one for HOME and the Tech types). The page runs for real over the FND-01 world (<see cref="ShiftsPageKit"/>).
/// <para>The world: Molecule 1 / Alhut. AlhutMorning has Bob (Desk 2) on <see cref="W.D"/>, AlhutEvening has Frank, SharedTactical has nobody.
/// The page's shift-type name resolver of the kit returns the type's key.</para>
/// </summary>
public sealed class ShiftsTypeColorBuilderTests : IDisposable
{
    private const string Colour = "#3d5a80";        // stored the way a person types it
    private const string ColourUpper = "#3D5A80";   // what the grid carries (upper case, strict)
    private const string InkOnColour = "#FFFFFF";

    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>Gives a shift type of the world the key and stored colour of a test (null = leave it).</summary>
    private void Paint(int shiftTypeId, string? rowColor, string? key = "CUSTOM_PAINTED")
    {
        var type = _world.Db.ShiftTypes.Single(st => st.Id == shiftTypeId);
        if (key is not null)
            type.Key = key + "_" + shiftTypeId;
        type.RowColor = rowColor;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private void Hide(int desk, params int[] shiftTypeIds)
    {
        foreach (var id in shiftTypeIds)
        {
            _world.Db.DeskHiddenShiftTypes.Add(new DeskHiddenShiftType
            {
                CompanyId = desk,
                ShiftTypeId = id,
                HiddenByUserId = W.Owner,
                HiddenAt = DateTime.UtcNow
            });
        }
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private static async Task<ShiftsModel> ByShiftAsync(ShiftsPageKit page, int moleculeId = W.Molecule1, int? jobTypeId = W.Alhut, bool draft = false)
    {
        var model = page.Model(moleculeId, jobTypeId, draftMode: draft);
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        model.CurrentUserId = W.Owner;
        await model.BuildShiftBasedCalendarAsync(moleculeId, jobTypeId);
        return model;
    }

    private static async Task<ShiftsModel> ByPersonAsync(ShiftsPageKit page, bool draft = false)
    {
        var model = page.Model(W.Molecule1, W.Alhut, mode: "user", draftMode: draft);
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        model.CurrentUserId = W.Owner;
        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);
        return model;
    }

    private static ExcelCalendarRow Row(ShiftsModel model, int shiftTypeId) =>
        model.CalendarData.Rows.Single(r => r.Id == $"shift-{shiftTypeId}");

    private static List<ExcelCalendarAssignment> Chips(IEnumerable<ExcelCalendarRow> rows) =>
        rows.SelectMany(r => r.Cells.Values).SelectMany(c => c.Assignments).ToList();

    /// <summary>A staged draft cell of the Owner (the week of <see cref="W.D"/>): <paramref name="staged"/> users replace <paramref name="baseline"/>.</summary>
    private void StageCell(int shiftTypeId, int[] baseline, int[] staged)
    {
        var session = new DraftSession
        {
            OwnerUserId = W.Owner,
            Surface = DraftSurface.Shifts,
            MoleculeId = W.Molecule1,
            JobTypeId = W.Alhut,
            WeekStart = W.D,
            WeekEnd = W.D.AddDays(6),
            Status = DraftSessionStatus.Active
        };
        _world.Db.DraftSessions.Add(session);
        _world.Db.SaveChanges();
        _world.Db.DraftCells.Add(new DraftCell
        {
            DraftSessionId = session.Id,
            ShiftTypeId = shiftTypeId,
            WorkDate = W.D,
            BaselineUserIds = DraftCell.Encode(baseline),
            StagedUserIds = DraftCell.Encode(staged),
            BaselineTrainees = string.Empty,
            StagedTrainees = string.Empty
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    // ---- the By Shift row ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ByShift_AColouredCustomType_GivesItsRowTheColourAndItsText()
    {
        Paint(W.AlhutMorning, Colour);

        using var page = new ShiftsPageKit(_world, W.Owner);
        var model = await ByShiftAsync(page);

        var row = Row(model, W.AlhutMorning);
        row.TypeColor.Should().Be(ColourUpper);
        row.TypeText.Should().Be(InkOnColour);
        model.CalendarData.Rows.Where(r => r.Id != row.Id).Should().OnlyContain(r => r.TypeColor == null && r.TypeText == null,
            "only the coloured custom type's row carries the pair");
    }

    [Theory]
    [InlineData(W.Molecule6Tech, null, W.TechA, null)]                    // a Tech type (the seed gives them a colour)
    [InlineData(W.Molecule1, W.Alhut, W.HomeShared, null)]                // HOME (the seed gives it a colour)
    [InlineData(W.Molecule1, W.Alhut, W.AlhutEvening, "MORNING")]         // a built-in key
    [InlineData(W.Molecule1, W.Alhut, W.OfflineAlhut, null)]              // OFFLINE
    public async Task ByShift_ATypeThatIsNotCustom_IsNeverColoured_WhateverItsRowColorHolds(int moleculeId, int? jobTypeId, int shiftTypeId, string? builtInKey)
    {
        var type = _world.Db.ShiftTypes.Single(st => st.Id == shiftTypeId);
        type.RowColor = Colour;
        if (builtInKey is not null)
            type.Key = builtInKey;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        using var page = new ShiftsPageKit(_world, W.Owner);
        var model = await ByShiftAsync(page, moleculeId, jobTypeId);

        var row = Row(model, shiftTypeId);
        row.Color.Should().Be(Colour, "the stored colour still reaches --row-color the way it did before");
        row.TypeColor.Should().BeNull();
        row.TypeText.Should().BeNull();
        Chips(new[] { row }).Should().OnlyContain(c => c.TypeFill == null && c.TypeText == null);
        model.CalendarData.TypeColorLegend.Should().BeEmpty();
    }

    // ---- the chips ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ByShift_EveryChipOfAColouredType_GetsTheFillAndItsText()
    {
        Paint(W.AlhutMorning, Colour);
        Paint(W.AlhutEvening, null, key: null);

        using var page = new ShiftsPageKit(_world, W.Owner);
        var model = await ByShiftAsync(page);

        var coloured = Chips(new[] { Row(model, W.AlhutMorning) });
        coloured.Should().NotBeEmpty("Bob works AlhutMorning on D");
        coloured.Should().OnlyContain(c => c.TypeFill == ColourUpper && c.TypeText == InkOnColour);
        Chips(model.CalendarData.Rows.Where(r => r.Id != $"shift-{W.AlhutMorning}")).Should().OnlyContain(c => c.TypeFill == null && c.TypeText == null);
    }

    [Fact]
    public async Task ByPerson_AChipOfAColouredType_GetsTheFill_AndItsRoleStaysTheStoredColour()
    {
        Paint(W.AlhutMorning, Colour);

        using var page = new ShiftsPageKit(_world, W.Owner);
        var model = await ByPersonAsync(page);

        var chip = Chips(model.CalendarData.Rows).Where(c => c.ShiftTypeId == W.AlhutMorning).Should().NotBeEmpty("Bob works AlhutMorning on D").And.Subject.First();
        chip.TypeFill.Should().Be(ColourUpper);
        chip.TypeText.Should().Be(InkOnColour);
        chip.Role.Should().Be(Colour, "By Person keeps drawing its 3px edge from the stored colour, untouched");
        Chips(model.CalendarData.Rows).Where(c => c.ShiftTypeId != W.AlhutMorning).Should().OnlyContain(c => c.TypeFill == null && c.TypeText == null);
        model.CalendarData.TypeColorLegend.Select(e => e.Color).Should().Equal(ColourUpper);
    }

    [Fact]
    public async Task ADraftStagedChipOfAColouredType_GetsTheFill_InBothModes()
    {
        Paint(W.AlhutMorning, Colour);
        StageCell(W.AlhutMorning, baseline: new[] { W.Bob }, staged: new[] { W.Bob, W.Alice });

        using (var page = new ShiftsPageKit(_world, W.Owner))
        {
            var byShift = await ByShiftAsync(page, draft: true);
            var staged = Chips(new[] { Row(byShift, W.AlhutMorning) }).Where(c => c.UserId == W.Alice).ToList();
            staged.Should().ContainSingle("the draft overlay puts Alice on the cell");
            staged[0].TypeFill.Should().Be(ColourUpper);
            staged[0].TypeText.Should().Be(InkOnColour);
        }

        using (var page = new ShiftsPageKit(_world, W.Owner))
        {
            var byPerson = await ByPersonAsync(page, draft: true);
            var staged = Chips(byPerson.CalendarData.Rows).Where(c => c.UserId == W.Alice && c.ShiftTypeId == W.AlhutMorning).ToList();
            staged.Should().NotBeEmpty("Alice's staged chip is drawn on her row");
            staged.Should().OnlyContain(c => c.TypeFill == ColourUpper && c.TypeText == InkOnColour);
        }
    }

    // ---- the colour key -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheLegend_ListsOnlyTheDrawnColouredCustomTypes_AndNotTheOnesTheDeskHides()
    {
        Paint(W.AlhutMorning, Colour);                    // coloured, drawn
        Paint(W.SharedTactical, "#F8E7B1");               // coloured, hidden by the desk below (and without a chip)
        Paint(W.AlhutEvening, null);                      // custom, no colour
        Hide(W.Desk1, W.SharedTactical);

        using var page = new ShiftsPageKit(_world, W.Owner, deskHide: true);
        var model = await ByShiftAsync(page);

        model.CalendarData.Rows.Select(r => r.Id).Should().NotContain($"shift-{W.SharedTactical}", "the hidden row is not drawn");
        model.CalendarData.TypeColorLegend.Should().Equal(new[] { new ShiftTypeLegendEntry(model.LocalizedShiftTypeNames[W.AlhutMorning], ColourUpper) });
    }

    [Fact]
    public async Task TheLegend_NamesAreTheNamesTheRowsUse_AndFollowTheRowOrder()
    {
        Paint(W.AlhutMorning, Colour);
        Paint(W.AlhutEvening, "#F8E7B1");

        using var page = new ShiftsPageKit(_world, W.Owner);
        var model = await ByShiftAsync(page);

        var rowOrder = model.CalendarData.Rows.Select(r => r.Id).ToList();
        var expectedOrder = new[] { W.AlhutMorning, W.AlhutEvening }.OrderBy(id => rowOrder.IndexOf($"shift-{id}")).ToList();
        model.CalendarData.TypeColorLegend.Select(e => e.Name).Should()
            .Equal(expectedOrder.Select(id => model.LocalizedShiftTypeNames[id]), "the key says the type's name exactly as its row (and a chip, in By Person) does, in the rows' order");
    }

    [Fact]
    public async Task WithNoColouredType_TheLegendIsEmpty_AndNothingOnTheGridIsColoured()
    {
        using var page = new ShiftsPageKit(_world, W.Owner);
        var byShift = await ByShiftAsync(page);
        using var page2 = new ShiftsPageKit(_world, W.Owner);
        var byPerson = await ByPersonAsync(page2);

        foreach (var model in new[] { byShift, byPerson })
        {
            model.CalendarData.TypeColorLegend.Should().BeEmpty("no coloured custom type: no key, the toolbar is unchanged");
            model.CalendarData.Rows.Should().OnlyContain(r => r.TypeColor == null && r.TypeText == null);
            Chips(model.CalendarData.Rows).Should().OnlyContain(c => c.TypeFill == null && c.TypeText == null);
        }
    }
}
