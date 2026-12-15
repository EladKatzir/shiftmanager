using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-06 (sweep N2): the numbers a shift-type delete must look at are counted across EVERY desk. The page's context carries the
/// tenant query filter of the viewer's desk, so a plain count sees one desk only (and the cascade of a delete does not stop at it).
/// Real SQLite, a filtered context for desk A.
/// </summary>
public sealed class ShiftTypeUsageServiceTests : IDisposable
{
    private readonly K _kit = K.Create();

    public void Dispose() => _kit.Dispose();

    private Task<ShiftTypeUsage> UsageAsync(int shiftTypeId, int viewerDesk = K.DeskA)
        => new ShiftTypeUsageService(_kit.RequestDb(viewerDesk)).GetUsageAsync(shiftTypeId);

    [Fact]
    public async Task AnInstanceOfDeskA_WithAnAssignmentOfDeskB_IsCounted_WhileTheViewerIsOnDeskA()
    {
        _kit.AddInstance(K.StMorningAlhut, K.DeskA, (K.Assignee, K.DeskB));

        // precondition (not vacuous): the viewer's tenant filter hides the desk B assignment
        (await _kit.RequestDb(K.DeskA).ShiftAssignments.CountAsync()).Should().Be(0);

        var usage = await UsageAsync(K.StMorningAlhut);

        usage.Instances.Should().Be(1);
        usage.Assignments.Should().Be(1);
        usage.Desks.Should().Be(2, "the instance is stamped on desk A and the assignment on desk B");
        usage.Programs.Should().Be(0);
        usage.CapacityOverrides.Should().Be(0);
        usage.IsSystem.Should().BeFalse();
    }

    [Fact]
    public async Task InstancesAndAssignmentsOfEveryDesk_AreAdded()
    {
        _kit.AddInstance(K.StMorningAlhut, K.DeskA, (K.AssigneeA, K.DeskA));
        _kit.AddInstance(K.StMorningAlhut, K.DeskB, (K.Assignee, K.DeskB));
        _kit.AddInstance(K.StMorningAlhut, K.DeskM2, (null, K.DeskM2));

        var usage = await UsageAsync(K.StMorningAlhut);

        usage.Instances.Should().Be(3);
        usage.Assignments.Should().Be(2, "an empty slot holds nobody");
        usage.Desks.Should().Be(3);
    }

    [Fact]
    public async Task EmptySlotsAndEmptyInstances_AreNotAssignments()
    {
        _kit.AddInstance(K.StCustomAlhut, K.DeskA, (null, K.DeskA));
        _kit.AddInstance(K.StCustomAlhut, K.DeskB);

        var usage = await UsageAsync(K.StCustomAlhut);

        usage.Instances.Should().Be(2);
        usage.Assignments.Should().Be(0);
        usage.Desks.Should().Be(2);
    }

    [Fact]
    public async Task ATraineeOnlySlot_IsAnAssignment()
    {
        var instance = _kit.AddInstance(K.StCustomAlhut, K.DeskA);
        _kit.AddSlot(instance, K.DeskB, userId: null, traineeUserId: K.Assignee);

        var usage = await UsageAsync(K.StCustomAlhut);

        usage.Assignments.Should().Be(1);
        usage.Desks.Should().Be(2);
    }

    [Fact]
    public async Task AProgramOfAnotherDesk_IsCounted()
    {
        _kit.AddProgram(K.StCustomAlhut, K.DeskB);

        var usage = await UsageAsync(K.StCustomAlhut);

        usage.Programs.Should().Be(1);
        usage.Desks.Should().Be(1);
        usage.Instances.Should().Be(0);
    }

    [Fact]
    public async Task ACapacityOverride_IsCounted()
    {
        _kit.AddCapacityOverride(K.StCustomAlhut);

        (await UsageAsync(K.StCustomAlhut)).CapacityOverrides.Should().Be(1);
    }

    [Fact]
    public async Task OnlyTheAskedTypeIsCounted()
    {
        _kit.AddInstance(K.StMorningAlhut, K.DeskA, (K.AssigneeA, K.DeskA));
        _kit.AddProgram(K.StMorningText, K.DeskA);

        var usage = await UsageAsync(K.StCustomAlhut);

        usage.Should().Be(new ShiftTypeUsage(0, 0, 0, 0, 0, false));
    }

    [Fact]
    public async Task AStagedCellOfAnActiveDraft_IsCounted_ButACommittedOrDiscardedDraftIsNot()
    {
        // I-1: DraftCell.ShiftTypeId has no foreign key, so a delete would leave an active draft's staged cell dangling
        _kit.AddDraftCell(K.StCustomAlhut);
        _kit.AddDraftCell(K.StCustomAlhut);
        _kit.AddDraftCell(K.StCustomAlhut, DraftSessionStatus.Committed);
        _kit.AddDraftCell(K.StCustomAlhut, DraftSessionStatus.Discarded);
        _kit.AddDraftCell(K.StMorningAlhut);

        var usage = await UsageAsync(K.StCustomAlhut);

        usage.DraftCells.Should().Be(2, "two active sessions stage the type; the committed, the discarded and another type's cell do not count");
        usage.Instances.Should().Be(0, "the staged work is not a live instance, which is why it was invisible to the delete");
    }

    [Fact]
    public async Task LiveCellNotesAndNonEmptyFreeTexts_AreCounted_ClearedAndDeletedOnesAreNot()
    {
        // M-1: their foreign key is SET NULL, so a delete keeps the text but cuts its link to the shift
        _kit.AddCellNote(K.StCustomAlhut);
        _kit.AddCellNote(K.StCustomAlhut, deleted: true);
        _kit.AddFreeText(K.StCustomAlhut, "kept text");
        _kit.AddFreeText(K.StCustomAlhut, "", dayOffset: 1);
        _kit.AddCellNote(K.StMorningAlhut);
        _kit.AddFreeText(K.StMorningAlhut, "another type");

        var usage = await UsageAsync(K.StCustomAlhut);

        usage.Notes.Should().Be(2, "one live note and one non-empty free text; the deleted note, the cleared text and another type's do not count");
    }

    [Theory]
    [InlineData(K.StHome, true)]
    [InlineData(K.StOffline, true)]
    [InlineData(K.StHomeAm, true)]
    [InlineData(K.StHomePm, true)]
    [InlineData(K.StMorningAlhut, false)]
    [InlineData(K.StCustomAlhut, false)]
    public async Task TheBuiltInStatusTypes_AreSystem(int shiftTypeId, bool expected)
        => (await UsageAsync(shiftTypeId)).IsSystem.Should().Be(expected);

    [Fact]
    public async Task AnUnknownId_IsAllZero()
        => (await UsageAsync(9999)).Should().Be(new ShiftTypeUsage(0, 0, 0, 0, 0, false));
}
