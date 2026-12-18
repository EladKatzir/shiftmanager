using System.Diagnostics;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AuditCaptureWorld;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-26 / B2: the cost of the capture on the write path, counted as database commands and SaveChanges calls (not as milliseconds, which depend on the
/// machine). One captured save costs exactly one extra SaveChanges and at most one actor lookup per request; a save that captures nothing costs nothing;
/// no save ever queries the feature flag (the switch is a cached value); a very large save stays inside a time budget with or without a bulk scope.
/// </summary>
public sealed class AuditCaptureWritePathBudgetTests
{
    private static ShiftInstance NewInstance(int i) => new()
    {
        CompanyId = 1, ShiftTypeId = ShiftTypeId, WorkDate = new DateOnly(2027, 1, 1).AddDays(i), Name = "Gen " + i, StaffingRequired = 1,
    };

    private static int ActorSelects(AuditCaptureWorld w)
        => w.Events.Commands.Count(c => c.Contains("FROM \"Users\"", StringComparison.OrdinalIgnoreCase)
                                        && c.Contains("DisplayName", StringComparison.OrdinalIgnoreCase)
                                        && c.Contains("Email", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task OneAssignment_CostsExactlyOneExtraSaveChanges_AndOneActorLookup()
    {
        await using var w = await CreateAsync();
        w.Ctx.ShiftAssignments.Add(new ShiftAssignment { ShiftInstanceId = InstanceId, UserId = Third, CompanyId = 1 });

        await w.Ctx.SaveChangesAsync();

        w.Events.SaveChangesCalls.Should().Be(2, "the business save and ONE audit save");
        ActorSelects(w).Should().Be(1);
        w.Events.CommandsContaining("INSERT INTO \"AuditLogs\"").Should().Be(1, "one row, one INSERT");
    }

    [Fact]
    public async Task ManySavesInOneRequest_LookTheActorUpOnce()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        for (var i = 0; i < 5; i++)
        {
            a.Note = "n" + i;
            await w.Ctx.SaveChangesAsync();
        }

        ActorSelects(w).Should().Be(1, "the actor is cached on the request");
        w.Events.SaveChangesCalls.Should().Be(10);
    }

    [Fact]
    public async Task ASaveThatCapturesNothing_CostsNoExtraCommand_ComparedWithTheSwitchOff()
    {
        await using var on = await CreateAsync();
        await using var off = await CreateAsync();
        off.Switch.Update(flagOn: false, hardOff: false);

        on.Ctx.Projects.Add(new Project { Name = "Second", DisplayName = "Second" });
        off.Ctx.Projects.Add(new Project { Name = "Second", DisplayName = "Second" });
        await on.Ctx.SaveChangesAsync();
        await off.Ctx.SaveChangesAsync();

        on.Events.Commands.Should().Equal(off.Events.Commands, "a save of an entity that is not on the list runs the very same commands as with the capture off");
        on.Events.Commands.Should().NotContain(c => c.Contains("AuditLogs") || c.Contains("\"Users\""));
        on.Events.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task NoSave_EverQueriesTheFeatureFlag()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "one";
        await w.Ctx.SaveChangesAsync();
        w.Ctx.ShiftInstances.Add(NewInstance(0));
        await w.Ctx.SaveChangesAsync();

        w.Events.Commands.Should().NotContain(c => c.Contains("FeatureFlags", StringComparison.OrdinalIgnoreCase),
            "the switch is a cached value refreshed by a background service, never a query inside a save");
    }

    [Fact]
    public async Task OneThousandEntitiesUnderABulkScope_SaveInsideTheBudget_WithoutAnyAutoRow()
    {
        await using var w = await CreateAsync();
        var audit = new Mock<IAuditLogService>();
        var summaries = 0;
        audit.Setup(s => s.LogAsync(It.IsAny<AuditEntry>())).Callback<AuditEntry>(_ => summaries++).Returns(Task.CompletedTask);
        var scope = new AuditBulkScope(audit.Object, NullLogger<AuditBulkScope>.Instance);
        for (var i = 0; i < 1000; i++)
            w.Ctx.ShiftInstances.Add(NewInstance(i));

        var watch = Stopwatch.StartNew();
        await using (var bulk = scope.Begin("Test", "Test", 1, "{changes} changes"))
        {
            await w.Ctx.SaveChangesAsync();
            bulk.Complete();
        }
        watch.Stop();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        (await w.AutoRows()).Should().BeEmpty();
        summaries.Should().Be(1);
        w.Events.SaveChangesCalls.Should().Be(1, "inside a scope the changes are counted, never written");
    }

    [Fact]
    public async Task OneThousandEntitiesWithoutAScope_WriteOneBulkRow_InsideTheBudget()
    {
        await using var w = await CreateAsync();
        for (var i = 0; i < 1000; i++)
            w.Ctx.ShiftInstances.Add(NewInstance(i));

        var watch = Stopwatch.StartNew();
        await w.Ctx.SaveChangesAsync();
        watch.Stop();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        var rows = await w.AuditRows();
        rows.Should().ContainSingle().Which.Action.Should().Be("Auto:Bulk");
        rows[0].Details.Should().Contain("\"Added\":1000");
        w.Events.SaveChangesCalls.Should().Be(2);
    }
}
