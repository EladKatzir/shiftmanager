using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ShiftManager.Pages.Assignments;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-25a (O9): the Manage page's unassign and its two trainee handlers leave the audit row the assign handler next to them already
/// leaves - who removed whom from which shift - with the person as the structured subject, so the shift history finds it. A refused
/// or empty-handed attempt leaves none. Real page, real access check, real SQLite; the audit service is the recording double.
/// </summary>
public sealed class AuditCoverageAssignmentsTests
{
    private static readonly DateOnly Date = ShiftAssignScopeWorld.D;

    private static ManageModel Manage(ShiftAssignScopeWorld.RequestScope req, IAuditLogService audit, int shiftTypeId)
    {
        var model = ActivatorUtilities.CreateInstance<ManageModel>(req.Services, audit);
        model.PageContext = new PageContext { HttpContext = req.Http };
        model.TempData = new TempDataDictionary(req.Http, Mock.Of<ITempDataProvider>());
        model.ShiftTypeId = shiftTypeId;
        model.Date = Date;
        return model;
    }

    private static async Task<string> NameOfAsync(ShiftAssignScopeWorld w, int userId)
        => await w.Db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).SingleAsync();

    [Fact]
    public async Task Remove_OfAPerson_WritesOneRow_NamingThePersonAndTheShift()
    {
        using var w = Create();
        var (instance, slots) = w.AddInstance(StM2, Date, DeskB2, Slots((EmpB2, DeskB2)));
        var audit = new AuditRecorder();
        using var req = w.As(M2Admin);

        await Manage(req, audit.Object, StM2).OnPostRemoveAsync(slots[0]);

        (await w.SlotAsync(slots[0])).Should().BeNull();
        var row = audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftUnassigned");
        row.EntityType.Should().Be("ShiftAssignment");
        row.EntityId.Should().Be(slots[0]);
        row.SubjectUserId.Should().Be(EmpB2);
        row.ActorId.Should().Be(M2Admin);
        row.Description.Should().Be($"Unassigned {await NameOfAsync(w, EmpB2)} ({EmpB2}) from P009 {Date:yyyy-MM-dd} ({instance}) on the Manage page");
    }

    [Fact]
    public async Task Remove_Refused_Missing_OrOfAnEmptySlot_WritesNoPersonRow()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, Date, DeskB2, Slots((EmpB2, DeskB2), (null, DeskB2)));
        var audit = new AuditRecorder();

        using (var foreign = w.As(M1Admin))
            await Manage(foreign, audit.Object, StM2).OnPostRemoveAsync(slots[0]);   // a foreign molecule's shift: access denied
        using (var owner = w.As(M2Admin))
        {
            await Manage(owner, audit.Object, StM2).OnPostRemoveAsync(987654);      // no such slot
            await Manage(owner, audit.Object, StM2).OnPostRemoveAsync(slots[1]);    // an empty slot: nobody was unassigned
        }

        audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task AssignTrainee_WritesOneRow_WithTheTraineeAsSubject()
    {
        using var w = Create();
        var (instance, slots) = w.AddInstance(StM2, Date, DeskB2, Slots((EmpB2, DeskB2)));
        var audit = new AuditRecorder();
        using var req = w.As(M2Admin);

        await Manage(req, audit.Object, StM2).OnPostAssignTraineeAsync(slots[0], EmpB1);

        var row = audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TraineeAdded");
        row.EntityType.Should().Be("ShiftAssignment");
        row.EntityId.Should().Be(slots[0]);
        row.SubjectUserId.Should().Be(EmpB1);
        row.ActorId.Should().Be(M2Admin);
        row.Description.Should().Be(
            $"Added trainee {await NameOfAsync(w, EmpB1)} ({EmpB1}) to {await NameOfAsync(w, EmpB2)} ({EmpB2}) on P009 {Date:yyyy-MM-dd} ({instance}) on the Manage page");
    }

    [Fact]
    public async Task RemoveTrainee_WritesOneRow_WithTheTraineeAsSubject()
    {
        using var w = Create();
        var (instance, slots) = w.AddInstance(StM2, Date, DeskB2, Slots((EmpB2, DeskB2)));
        await w.Db.ShiftAssignments.Where(a => a.Id == slots[0]).ExecuteUpdateAsync(s => s.SetProperty(a => a.TraineeUserId, EmpB1));
        w.Db.ChangeTracker.Clear();
        var audit = new AuditRecorder();
        using var req = w.As(M2Admin);

        await Manage(req, audit.Object, StM2).OnPostRemoveTraineeAsync(slots[0]);

        var row = audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TraineeRemoved");
        row.EntityId.Should().Be(slots[0]);
        row.SubjectUserId.Should().Be(EmpB1);
        row.ActorId.Should().Be(M2Admin);
        row.Description.Should().Be(
            $"Removed trainee {await NameOfAsync(w, EmpB1)} ({EmpB1}) from {await NameOfAsync(w, EmpB2)} ({EmpB2}) on P009 {Date:yyyy-MM-dd} ({instance}) on the Manage page");
    }

    [Fact]
    public async Task TraineeHandlers_Refused_OrFailed_WriteNoRow()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, Date, DeskB2, Slots((EmpB2, DeskB2)));
        var audit = new AuditRecorder();

        using (var foreign = w.As(M1Admin))
        {
            await Manage(foreign, audit.Object, StM2).OnPostAssignTraineeAsync(slots[0], EmpB1);
            await Manage(foreign, audit.Object, StM2).OnPostRemoveTraineeAsync(slots[0]);
        }
        using (var owner = w.As(M2Admin))
        {
            await Manage(owner, audit.Object, StM2).OnPostAssignTraineeAsync(987654, EmpB1);
            await Manage(owner, audit.Object, StM2).OnPostRemoveTraineeAsync(987654);
        }
        using (var owner = w.As(M2Admin))
        {
            owner.Trainee.Setup(t => t.AssignTraineeToShiftAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(false);
            owner.Trainee.Setup(t => t.RemoveTraineeFromShiftAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(false);
            await Manage(owner, audit.Object, StM2).OnPostAssignTraineeAsync(slots[0], EmpB1);   // the service refused
            await Manage(owner, audit.Object, StM2).OnPostRemoveTraineeAsync(slots[0]);           // the service refused
        }

        audit.Entries.Should().BeEmpty();
    }
}
