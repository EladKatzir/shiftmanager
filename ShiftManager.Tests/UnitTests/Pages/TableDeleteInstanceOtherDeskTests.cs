using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-15 fix round 1 (M-4): the company-mode Table now lists an instance stamped with another desk (it holds this desk's rows),
/// but deleting it stays refused (a delete would take the other desk's assignments with it: no widening). The refusal used to
/// be the misleading "shift instance not found"; when the desk has rows on the instance it now says the shift belongs to
/// another desk. An instance the desk has no rows on still answers "not found" (no oracle for other desks' ids). The kit's
/// request localizer returns the resource key as the text.
/// </summary>
public sealed class TableDeleteInstanceOtherDeskTests : IDisposable
{
    private const string BelongsKey = "Calendar_Error_ShiftInstanceBelongsToAnotherDesk";
    private const string NotFoundKey = "Calendar_Error_ShiftInstanceNotFound";
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static string? ErrorOf(IActionResult result)
    {
        var value = result.Should().BeOfType<JsonResult>().Subject.Value!;
        return value.GetType().GetProperty("error")?.GetValue(value) as string;
    }

    private async Task<IActionResult> DeleteAsync(int instanceId)
    {
        using var req = _world.World.As(PersonShiftWorld.Colleague);
        return await req.Table().OnPostDeleteShiftInstanceAsync(new TableModel.DeleteShiftInstanceRequest { ShiftInstanceId = instanceId });
    }

    [Fact]
    public async Task AnInstanceStampedWithAnotherDesk_ThatHoldsThisDesksRows_SaysItBelongsToAnotherDesk_AndIsKept()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));

        var result = await DeleteAsync(hq.InstanceId);

        ErrorOf(result).Should().Be(BelongsKey);
        (await _world.Db.ShiftInstances.AnyAsync(i => i.Id == hq.InstanceId)).Should().BeTrue("a refused delete deletes nothing");
        (await _world.World.SlotsOfAsync(hq.InstanceId)).Should().ContainSingle("the assignments stay too");
    }

    [Fact]
    public async Task AnInstanceTheDeskHasNoRowsOn_StillSaysNotFound()
    {
        var foreign = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Foreign, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));

        var result = await DeleteAsync(foreign.InstanceId);

        ErrorOf(result).Should().Be(NotFoundKey);
        (await _world.Db.ShiftInstances.AnyAsync(i => i.Id == foreign.InstanceId)).Should().BeTrue();
    }

    [Fact]
    public async Task AnUnknownId_SaysNotFound()
    {
        ErrorOf(await DeleteAsync(987654)).Should().Be(NotFoundKey);
    }

    [Fact]
    public async Task TheDesksOwnInstance_IsStillDeleted()
    {
        var own = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));

        var result = await DeleteAsync(own.InstanceId);

        var value = result.Should().BeOfType<JsonResult>().Subject.Value!;
        ((bool)value.GetType().GetProperty("success")!.GetValue(value)!).Should().BeTrue();
        (await _world.Db.ShiftInstances.AnyAsync(i => i.Id == own.InstanceId)).Should().BeFalse();
    }
}
