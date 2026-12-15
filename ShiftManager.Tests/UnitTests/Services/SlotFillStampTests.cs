using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-18 (O4c, PD-1): a slot filled through the Table's "assign user to slot" handler or by a Draft commit kept the desk
/// stamp the empty slot was created with (the creator's), so the person's own desk never saw the row in its desk-stamp
/// readers. The live assign service has always stamped the row with the ASSIGNEE's home desk (<c>AppUser.CompanyId</c>);
/// these two paths now do the same. Clearing a slot leaves the stamp alone. Real SQLite, tenant filters ON.
/// </summary>
public sealed class SlotFillStampTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static bool Succeeded(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        var value = json.Value!;
        return (bool)value.GetType().GetProperty("success")!.GetValue(value)!;
    }

    // ---- Table: assign user to slot -----------------------------------------------------------------------------

    [Fact]
    public async Task Table_FillingAnEmptySlot_StampsTheAssigneesHomeDesk()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (null, null));
        using var req = _world.World.As(PersonShiftWorld.Colleague);

        var result = await req.Table().OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest
        {
            AssignmentId = hq.SlotIds[0], UserId = PersonShiftWorld.Viewer
        });

        Succeeded(result).Should().BeTrue();
        var slot = (await _world.World.SlotAsync(hq.SlotIds[0]))!;
        slot.UserId.Should().Be(PersonShiftWorld.Viewer);
        slot.CompanyId.Should().Be(PersonShiftWorld.Own, "the slot now belongs to the desk of the person who fills it, not the desk that created it");
    }

    [Fact]
    public async Task Table_FillingASlotWithAPersonOfAnotherDesk_StampsThatPersonsDesk()
    {
        var own = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (null, null));
        using var req = _world.World.As(PersonShiftWorld.Colleague);

        var result = await req.Table().OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest
        {
            AssignmentId = own.SlotIds[0], UserId = PersonShiftWorld.Other
        });

        Succeeded(result).Should().BeTrue();
        (await _world.World.SlotAsync(own.SlotIds[0]))!.CompanyId.Should().Be(PersonShiftWorld.Foreign);
    }

    [Fact]
    public async Task Table_AFilledSlotIsReadByTheAssigneesDesk()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (null, null));
        using (var req = _world.World.As(PersonShiftWorld.Colleague))
            await req.Table().OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest { AssignmentId = hq.SlotIds[0], UserId = PersonShiftWorld.Viewer });

        using var db = _world.ForDesk(PersonShiftWorld.Own);

        db.ShiftAssignments.Where(a => a.Id == hq.SlotIds[0]).Should().ContainSingle("the filled slot is a row of the viewer's own desk");
    }

    // ---- Draft commit ------------------------------------------------------------------------------------------

    private static DraftCellState Cell(int shiftTypeId, DateOnly date, int[] baseline, int[] staged)
        => new(new CellKey(shiftTypeId, date), string.Concat(DraftCell.Encode(baseline), "|"), string.Concat(DraftCell.Encode(staged), "|"));

    private static DraftScope Scope()
        => new(DraftSurface.Shifts, ShiftAssignScopeWorld.Molecule1, null, null, PersonShiftWorld.Sunday, PersonShiftWorld.Sunday.AddDays(6));

    private async Task ReconcileAsync(ShiftAssignScopeWorld.RequestScope req, DraftCellState cell)
    {
        var reconciler = req.Services.GetRequiredService<IDraftReconciler>();
        var issues = await reconciler.ReconcileCellAsync(PersonShiftWorld.Colleague, Scope(), cell);
        issues.Should().BeEmpty();
        await req.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task Draft_FillingAnEmptySlot_StampsTheAssigneesHomeDesk()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (null, null));
        using var req = _world.World.As(PersonShiftWorld.Colleague);

        await ReconcileAsync(req, Cell(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), Array.Empty<int>(), new[] { PersonShiftWorld.Viewer }));

        var slot = (await _world.World.SlotsOfAsync(hq.InstanceId)).Should().ContainSingle().Subject;
        slot.UserId.Should().Be(PersonShiftWorld.Viewer);
        slot.CompanyId.Should().Be(PersonShiftWorld.Own);
    }

    [Fact]
    public async Task Draft_AddingAnExtraSlot_StampsTheAssigneesHomeDesk()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var req = _world.World.As(PersonShiftWorld.Colleague);

        await ReconcileAsync(req, Cell(PersonShiftWorld.Normal, PersonShiftWorld.Day(2),
            new[] { PersonShiftWorld.Other }, new[] { PersonShiftWorld.Other, PersonShiftWorld.Viewer }));

        var slots = await _world.World.SlotsOfAsync(hq.InstanceId);
        slots.Should().HaveCount(2);
        slots.Single(s => s.UserId == PersonShiftWorld.Other).CompanyId.Should().Be(PersonShiftWorld.Foreign, "an untouched row keeps its stamp");
        slots.Single(s => s.UserId == PersonShiftWorld.Viewer).CompanyId.Should().Be(PersonShiftWorld.Own);
    }

    [Fact]
    public async Task Draft_ClearingASlot_KeepsItsStamp()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var req = _world.World.As(PersonShiftWorld.Colleague);

        await ReconcileAsync(req, Cell(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), new[] { PersonShiftWorld.Viewer }, Array.Empty<int>()));

        var slot = (await _world.World.SlotsOfAsync(hq.InstanceId)).Should().ContainSingle().Subject;
        slot.UserId.Should().BeNull();
        slot.CompanyId.Should().Be(PersonShiftWorld.Own, "clearing a slot does not restamp it");
    }
}
