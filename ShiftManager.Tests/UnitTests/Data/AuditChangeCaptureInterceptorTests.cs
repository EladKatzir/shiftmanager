using System.Diagnostics;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AuditCaptureWorld;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-26 / B2: the capture interceptor on a real SQLite database with the production schema, wired like Program.cs wires it. What a save writes, what it
/// never writes, what happens when the audit write itself fails (the business save must never fail), and the life cycle of the snapshot (a failed,
/// conflicting, cancelled or repeated save never leaves something to replay). These tests replace the throw-away spike of the design note.
/// </summary>
public sealed class AuditChangeCaptureInterceptorTests
{
    private static ShiftAssignment NewAssignment(int? userId = null) => new() { ShiftInstanceId = InstanceId, UserId = userId, CompanyId = 1 };

    // ----- what a save writes ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AddedShiftAssignment_WritesOneAutoRow_WithTheNewKey_TheActor_AndTheRequest()
    {
        await using var w = await CreateAsync();
        var added = NewAssignment(Third);
        w.Ctx.ShiftAssignments.Add(added);

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Should().ContainSingle().Subject;
        row.Action.Should().Be("Auto:ShiftAssignment:Added");
        row.EntityType.Should().Be("ShiftAssignment");
        row.EntityId.Should().Be(added.Id).And.BeGreaterThan(AssignmentId);
        row.CompanyId.Should().Be(1);
        row.SubjectUserId.Should().Be(Third);
        row.UserId.Should().Be(Actor);
        row.UserEmail.Should().Be("actor@test");
        row.UserDisplayName.Should().Be("Actor Seven");
        row.IpAddress.Should().Be("10.0.0.7");
        row.UserAgent.Should().Be("UnitTest/1.0");
        row.Description.Should().Be($"ShiftAssignment #{added.Id} added");
        AuditChangeDetails.TryParse(row.Details)!.After["Id"].GetInt32().Should().Be(added.Id, "the store-generated key is read after the save");
        row.Timestamp.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task ModifiedShiftAssignment_WritesOneRow_WithOnlyTheChangedProperty()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "swap ok";

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Should().ContainSingle().Subject;
        row.Action.Should().Be("Auto:ShiftAssignment:Modified");
        row.EntityId.Should().Be(AssignmentId);
        row.Details.Should().Be("{\"v\":1,\"op\":\"Modified\",\"changed\":[\"Note\"],\"before\":{\"Note\":null},\"after\":{\"Note\":\"swap ok\"}}");
    }

    [Fact]
    public async Task DeletedShiftAssignment_WritesOneRow_WithTheLastValuesAndTheKey()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        w.Ctx.ShiftAssignments.Remove(a);

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Should().ContainSingle().Subject;
        row.Action.Should().Be("Auto:ShiftAssignment:Deleted");
        row.EntityId.Should().Be(AssignmentId);
        AuditChangeDetails.TryParse(row.Details)!.Before["UserId"].GetInt32().Should().Be(Subject);
    }

    [Fact]
    public async Task AnEntityThatIsNotOnTheList_WritesNoRow_AndCostsNoExtraSave()
    {
        await using var w = await CreateAsync();
        w.Ctx.Projects.Add(new Project { Name = "Second", DisplayName = "Second" });

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().BeEmpty();
        w.Events.SaveChangesCalls.Should().Be(1, "no extra SaveChanges when nothing was captured");
    }

    [Fact]
    public async Task ADescriptionNeverHoldsAValue()
    {
        await using var w = await CreateAsync();
        var type = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == ShiftTypeId);
        type.RowColor = "#445566";

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Single();
        row.Description.Should().Be("ShiftType Night North (5) changed: RowColor");
        row.Description.Should().NotContain("#445566").And.NotContain("#112233");
    }

    [Fact]
    public async Task SubjectUserId_IsTheAssignee_AndForAnAppUserItsOwnId()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "x";
        var user = await w.Ctx.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == Subject);
        user.DisplayName = "Renamed Person";

        await w.Ctx.SaveChangesAsync();

        var rows = await w.AutoRows();
        rows.Single(r => r.EntityType == "ShiftAssignment").SubjectUserId.Should().Be(Subject);
        rows.Single(r => r.EntityType == "AppUser").SubjectUserId.Should().Be(Subject);
        rows.Single(r => r.EntityType == "AppUser").EntityId.Should().Be(Subject);
    }

    [Fact]
    public async Task TheDesk_IsTheEntitysOwn_NotTheTenant()
    {
        await using var w = await CreateAsync();
        w.TenantId = 2;
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "x";

        await w.Ctx.SaveChangesAsync();

        (await w.AutoRows()).Single().CompanyId.Should().Be(1, "the assignment names desk 1; the tenant (desk 2) only fills in for entities that name none");
    }

    [Fact]
    public async Task AnEntityWithoutADesk_UsesTheTenant()
    {
        await using var w = await CreateAsync();
        w.TenantId = 2;
        var area = await w.Ctx.Areas.SingleAsync(x => x.Id == 1);
        area.DisplayName = "Renamed area";

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Single();
        row.CompanyId.Should().Be(2);
        row.EntityType.Should().Be("area");
    }

    [Fact]
    public async Task NoDeskAtAll_DropsTheRow_LogsAnError_AndTheBusinessSaveStillSucceeds()
    {
        await using var w = await CreateAsync();
        w.TenantId = 0;
        var area = await w.Ctx.Areas.SingleAsync(x => x.Id == 1);
        area.DisplayName = "Renamed area";

        var saved = await w.Ctx.SaveChangesAsync();

        saved.Should().Be(1);
        (await w.AutoRows()).Should().BeEmpty();
        w.Log.Messages(LogLevel.Error).Should().ContainSingle(m => m.Contains("no desk") && m.Contains("area"));
        await using var plain = w.PlainContext();
        (await plain.Areas.AsNoTracking().SingleAsync(x => x.Id == 1)).DisplayName.Should().Be("Renamed area");
    }

    [Fact]
    public async Task FiveEntitiesInOneSave_CostOneExtraSaveChanges_InTheSameTransaction()
    {
        await using var w = await CreateAsync();
        await using var tx = await w.Ctx.Database.BeginTransactionAsync();
        for (var i = 0; i < 5; i++)
            w.Ctx.ShiftAssignments.Add(NewAssignment());
        var before = w.Events.SaveChangesCalls;

        await w.Ctx.SaveChangesAsync();
        await tx.CommitAsync();

        (w.Events.SaveChangesCalls - before).Should().Be(2, "the business save plus ONE audit save");
        w.Events.Count("begin").Should().Be(1);
        w.Events.Count("commit").Should().Be(1);
        (await w.AutoRows()).Should().HaveCount(5);
    }

    // ----- transactions --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ExplicitTransaction_Commit_WritesTheRowsInsideIt_AndFinishesQuickly()
    {
        await using var w = await CreateAsync();
        var watch = Stopwatch.StartNew();
        await using (var tx = await w.Ctx.Database.BeginTransactionAsync())
        {
            var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
            a.Note = "in tx";
            await w.Ctx.SaveChangesAsync();
            await tx.CommitAsync();
        }
        watch.Stop();

        (await w.AutoRows()).Should().ContainSingle();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        var timeline = w.Events.Timeline;
        var auditInsert = timeline.FindIndex(e => e.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase) && e.Contains("AuditLogs", StringComparison.OrdinalIgnoreCase));
        var commit = timeline.IndexOf("tx:commit");
        auditInsert.Should().BeGreaterThan(-1);
        auditInsert.Should().BeLessThan(commit, "the audit row is written before the caller's commit, in the same transaction");
    }

    [Fact]
    public async Task ExplicitTransaction_Rollback_LeavesNoAuditRows()
    {
        await using var w = await CreateAsync();
        await using (var tx = await w.Ctx.Database.BeginTransactionAsync())
        {
            var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
            a.Note = "rolled back";
            await w.Ctx.SaveChangesAsync();
            await tx.RollbackAsync();
        }

        (await w.AuditRows()).Should().BeEmpty("the audit rows were written in the caller's transaction and rolled back with it");
        await using var plain = w.PlainContext();
        (await plain.ShiftAssignments.AsNoTracking().SingleAsync(x => x.Id == AssignmentId)).Note.Should().BeNull();
    }

    [Fact]
    public async Task AnImplicitSave_IsTwoShortTransactions_TheBusinessOneFirst()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "x";
        w.Ctx.ShiftAssignments.Add(NewAssignment(Third));   // two commands: EF wraps a save of several commands in a transaction of its own

        await w.Ctx.SaveChangesAsync();

        w.Events.Count("begin").Should().Be(2, "the business transaction, then the audit rows' own short transaction");
        w.Events.Count("commit").Should().Be(2);
        var timeline = w.Events.Timeline;
        timeline.IndexOf("tx:commit").Should().BeLessThan(timeline.FindIndex(e => e.Contains("AuditLogs", StringComparison.OrdinalIgnoreCase)),
            "the business change is committed before the audit row is written");
    }

    // ----- coexistence with the hand-written rows ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAuditLogRow_IsNeverCaptured_AndAnAuditOnlySaveCostsNoExtraSave()
    {
        await using var w = await CreateAsync();
        w.Ctx.AuditLogs.Add(new AuditLog
        {
            CompanyId = 1, UserId = Actor, UserEmail = "actor@test", UserDisplayName = "Actor", Action = "Hand", EntityType = "X",
            Description = "hand written", Timestamp = DateTime.UtcNow, IpAddress = "i", UserAgent = "u",
        });

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().ContainSingle().Which.Action.Should().Be("Hand");
        w.Events.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task AHandWrittenRowAndAnAutoRow_BothLand_InOneSave()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "x";
        w.Ctx.AuditLogs.Add(new AuditLog
        {
            CompanyId = 1, UserId = Actor, UserEmail = "actor@test", UserDisplayName = "Actor", Action = "NoteSet", EntityType = "ShiftAssignment",
            EntityId = AssignmentId, Description = "hand written", Timestamp = DateTime.UtcNow, IpAddress = "i", UserAgent = "u",
        });

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Select(r => r.Action).Should().BeEquivalentTo("NoteSet", "Auto:ShiftAssignment:Modified");
    }

    // ----- when capture does not run ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithNoHttpContext_NothingIsWritten_ThisIsASeederAHostedJobOrAMigration()
    {
        await using var w = await CreateAsync();
        w.NoRequest();
        w.Ctx.ShiftAssignments.Add(NewAssignment());

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().BeEmpty();
        w.Events.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task AnUnauthenticatedRequest_WritesNothing()
    {
        await using var w = await CreateAsync();
        w.Anonymous();
        w.Ctx.ShiftAssignments.Add(NewAssignment());

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().BeEmpty();
    }

    [Fact]
    public async Task AnAuthenticatedRequestWithoutANumericUserId_WritesNothing()
    {
        await using var w = await CreateAsync();
        var http = w.NewRequest(Actor);
        http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, "not-a-number") }, "Test"));
        w.Ctx.ShiftAssignments.Add(NewAssignment());

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchOff_WritesNothing_TheBusinessDataIsTheSame_AndRowsResumeWhenItIsOn()
    {
        await using var w = await CreateAsync();
        w.Switch.Update(flagOn: false, hardOff: false);
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "off";
        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().BeEmpty();
        await using (var plain = w.PlainContext())
            (await plain.ShiftAssignments.AsNoTracking().SingleAsync(x => x.Id == AssignmentId)).Note.Should().Be("off");

        w.Switch.Update(flagOn: true, hardOff: false);
        a.Note = "on";
        await w.Ctx.SaveChangesAsync();

        (await w.AutoRows()).Should().ContainSingle().Which.Details.Should().Contain("\"after\":{\"Note\":\"on\"}");
    }

    [Fact]
    public async Task AModifiedEntityWhoseOnlyChangesAreNotCaptured_WritesNoRow()
    {
        await using var w = await CreateAsync();
        var user = await w.Ctx.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == Subject);
        user.FailedLoginAttempts = 4;
        user.LastLoginAttempt = DateTime.UtcNow;
        user.PasswordHash = new byte[] { 1, 2, 3 };

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().BeEmpty();
        w.Events.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task OnlyABookkeepingStampOrAConcurrencyTokenChanged_WritesNoRow()
    {
        await using var w = await CreateAsync();
        var instance = await w.Ctx.ShiftInstances.SingleAsync(i => i.Id == InstanceId);
        instance.UpdatedAt = instance.UpdatedAt.AddMinutes(3);
        instance.Concurrency = instance.Concurrency + 1;

        await w.Ctx.SaveChangesAsync();

        (await w.AuditRows()).Should().BeEmpty();
    }

    [Fact]
    public async Task AnApiKeyRequest_IsAuditedAsTheKeysOwner()
    {
        await using var w = await CreateAsync();
        w.NewApiKeyRequest(Subject);
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "via api";

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Single();
        row.UserId.Should().Be(Subject);
        row.UserEmail.Should().Be("subject@test");
    }

    [Fact]
    public async Task ADeletedActor_StillGetsARow_WithoutAUserLink()
    {
        await using var w = await CreateAsync();
        w.NewRequest(4242);
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "ghost";

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Single();
        row.UserId.Should().BeNull();
        row.UserDisplayName.Should().Be("User #4242 (deleted)");
        row.UserEmail.Should().Be("deleted-user-4242");
    }

    [Fact]
    public async Task ACachedActorOfAnotherPerson_IsNotUsed_WhenARequestObjectIsReusedForADifferentUser()
    {
        // A pooled HttpContext is reused by the next request, and a save that outlives its request sees whatever object it holds: the cached actor
        // carries the id it was looked up for and is only trusted for that id.
        await using var w = await CreateAsync();
        var http = w.NewRequest(Actor);
        http.Items[AuditChangeCaptureInterceptor.ActorItemKey] = new AuditChangeCaptureInterceptor.CachedActor(
            Subject, new AuditActor(Subject, "subject@test", "Subject Eight", "10.9.9.9", "stale-agent"));
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "whose row is this";

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AutoRows()).Single();
        row.UserId.Should().Be(Actor);
        row.UserEmail.Should().Be("actor@test");
        row.UserAgent.Should().Be("UnitTest/1.0");
    }

    [Fact]
    public async Task ACachedActorOfTheSamePerson_IsReused_WithoutAnotherLookup()
    {
        await using var w = await CreateAsync();
        var http = w.NewRequest(Actor);
        http.Items[AuditChangeCaptureInterceptor.ActorItemKey] = new AuditChangeCaptureInterceptor.CachedActor(
            Actor, new AuditActor(Actor, "cached@test", "Cached Name", "10.0.0.7", "UnitTest/1.0"));
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "cached";

        await w.Ctx.SaveChangesAsync();

        (await w.AutoRows()).Single().UserEmail.Should().Be("cached@test");
        w.Events.Commands.Should().NotContain(c => c.Contains("FROM \"Users\"") && c.Contains("DisplayName"), "the cached actor needs no lookup");
    }

    [Fact]
    public async Task TheActorIsLookedUpOncePerRequest_NotOncePerSave()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "one";
        await w.Ctx.SaveChangesAsync();
        a.Note = "two";
        await w.Ctx.SaveChangesAsync();
        a.Note = "three";
        await w.Ctx.SaveChangesAsync();

        w.Events.Commands.Count(c => c.Contains("FROM \"Users\"", StringComparison.OrdinalIgnoreCase) && c.Contains("Email", StringComparison.OrdinalIgnoreCase)
                                     && c.Contains("DisplayName", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        (await w.AutoRows()).Should().HaveCount(3);
    }

    [Fact]
    public async Task ExecuteDeleteAsync_IsNotCaptured_ThisPinsTheDocumentedLimit()
    {
        await using var w = await CreateAsync();

        await w.Ctx.ShiftAssignments.Where(a => a.Id == AssignmentId).ExecuteDeleteAsync();

        (await w.AuditRows()).Should().BeEmpty();
    }

    // ----- the life cycle of the snapshot ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASaveThatFailsOnAConstraint_LeavesNoSnapshot_TheNextSaveWritesOnlyItsOwnRows()
    {
        await using var w = await CreateAsync();
        w.Ctx.ShiftAssignments.Add(new ShiftAssignment { ShiftInstanceId = 99999, UserId = Subject, CompanyId = 1 });

        var act = async () => await w.Ctx.SaveChangesAsync();
        await act.Should().ThrowAsync<DbUpdateException>();

        w.Capture.HasPending(w.Ctx).Should().BeFalse("the SaveChangesFailed hook dropped the snapshot");
        w.Ctx.ChangeTracker.Clear();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "after the failure";
        await w.Ctx.SaveChangesAsync();

        var rows = await w.AutoRows();
        rows.Should().ContainSingle().Which.Action.Should().Be("Auto:ShiftAssignment:Modified");
    }

    [Fact]
    public async Task AConcurrencyConflict_FiresTheConcurrencyHook_NotSaveChangesFailed_AndTheRetryWritesOneSetOfRows()
    {
        await using var w = await CreateAsync();
        var concurrency = new ConcurrencyService(NullLogger<ConcurrencyService>.Instance);
        var instance = await w.Ctx.ShiftInstances.SingleAsync(i => i.Id == InstanceId);
        await using (var other = w.PlainContext())
        {
            var theirs = await other.ShiftInstances.SingleAsync(i => i.Id == InstanceId);
            theirs.Concurrency = 5;
            await other.SaveChangesAsync();
        }
        instance.StaffingRequired = 3;
        instance.Concurrency = 1;

        var first = await concurrency.SaveWithConcurrencyHandlingAsync(() => w.Ctx.SaveChangesAsync(), "ShiftInstance", InstanceId);

        first.Success.Should().BeFalse();
        (await w.AuditRows()).Should().BeEmpty("a failed save writes no audit row");
        w.Capture.HasPending(w.Ctx).Should().BeFalse("the ThrowingConcurrencyException hook dropped the snapshot (EF does not raise SaveChangesFailed for a conflict)");

        instance.StaffingRequired = 3;
        instance.Concurrency = 6;
        var second = await concurrency.SaveWithConcurrencyHandlingAsync(() => w.Ctx.SaveChangesAsync(), "ShiftInstance", InstanceId);

        second.Success.Should().BeTrue();
        var rows = await w.AutoRows();
        rows.Should().ContainSingle("the retry writes ONE set of rows");
        rows[0].Details.Should().Contain("StaffingRequired").And.NotContain("Concurrency");
    }

    [Fact]
    public void TheInterceptor_OverridesTheConcurrencyHook_BecauseSaveChangesFailedIsNotRaisedForAConflict()
    {
        typeof(AuditChangeCaptureInterceptor).GetMethod("ThrowingConcurrencyExceptionAsync")!.DeclaringType.Should().Be(typeof(AuditChangeCaptureInterceptor));
        typeof(AuditChangeCaptureInterceptor).GetMethod("ThrowingConcurrencyException")!.DeclaringType.Should().Be(typeof(AuditChangeCaptureInterceptor));
        typeof(AuditChangeCaptureInterceptor).GetMethod("SaveChangesCanceledAsync")!.DeclaringType.Should().Be(typeof(AuditChangeCaptureInterceptor));
    }

    [Fact]
    public async Task ASecondSaveWithNothingNew_ReplaysNothing()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "once";
        await w.Ctx.SaveChangesAsync();

        await w.Ctx.SaveChangesAsync();
        await w.Ctx.SaveChangesAsync();

        (await w.AutoRows()).Should().ContainSingle();
    }

    [Fact]
    public async Task ACancelledSave_LeavesNothingBehind_TheNextSaveWritesOnlyItsOwnRow()
    {
        await using var w = await CreateAsync();
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "cancelled";
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await w.Ctx.SaveChangesAsync(cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        w.Capture.HasPending(w.Ctx).Should().BeFalse();
        (await w.AuditRows()).Should().BeEmpty();
        a.Note = "later";
        await w.Ctx.SaveChangesAsync();
        (await w.AutoRows()).Should().ContainSingle();
    }

    [Fact]
    public async Task SyncSaveChanges_IsCaptured()
    {
        await using var w = await CreateAsync();
        var a = w.Ctx.ShiftAssignments.Single(x => x.Id == AssignmentId);
        a.Note = "sync";

        w.Ctx.SaveChanges();

        (await w.AutoRows()).Should().ContainSingle().Which.Details.Should().Contain("sync");
    }

    [Fact]
    public async Task SyncSaveChanges_InAnExplicitTransaction_RollsTheAuditRowBackToo()
    {
        await using var w = await CreateAsync();
        using (var tx = w.Ctx.Database.BeginTransaction())
        {
            var a = w.Ctx.ShiftAssignments.Single(x => x.Id == AssignmentId);
            a.Note = "sync rollback";
            w.Ctx.SaveChanges();
            tx.Rollback();
        }

        (await w.AuditRows()).Should().BeEmpty();
    }

    [Fact]
    public async Task AcceptAllChangesOnSuccessFalse_IsDetected_TheBusinessEntriesAreNotSavedTwice_AndAWarningIsLogged()
    {
        await using var w = await CreateAsync();
        var added = new ShiftAssignment { ShiftInstanceId = InstanceId, UserId = null, CompanyId = 1 };
        w.Ctx.ShiftAssignments.Add(added);

        await w.Ctx.SaveChangesAsync(acceptAllChangesOnSuccess: false);

        w.Ctx.Entry(added).State.Should().Be(EntityState.Added, "EF leaves the entry pending when acceptAllChangesOnSuccess is false");
        w.Events.SaveChangesCalls.Should().Be(1, "no nested save: it would insert the assignment a second time");
        w.Log.Count(LogLevel.Warning).Should().Be(1);
        await using var plain = w.PlainContext();
        (await plain.ShiftAssignments.AsNoTracking().CountAsync(x => x.Id != AssignmentId)).Should().Be(1, "inserted exactly once");
        (await w.AuditRows()).Should().BeEmpty();
    }

    // ----- documented limits (design note section 8): pinned so a change of behaviour is a decision, not an accident ------------------------------

    [Fact]
    public async Task ADetachedUpdate_ChangesTheRow_ButRecordsNothing_BecauseTheOriginalValuesEqualTheCurrentOnes()
    {
        // DbSet.Update(detachedEntity) marks every property modified with the CURRENT values as the originals: there is no "before" to compare with.
        // (Today's two Update call sites work on tracked entities, see DbSetUpdateOnATrackedEntity...)
        await using var w = await CreateAsync();
        var detached = new ShiftAssignment { Id = AssignmentId, ShiftInstanceId = InstanceId, UserId = Subject, CompanyId = 1, Note = "set by a detached update" };

        w.Ctx.ShiftAssignments.Update(detached);
        await w.Ctx.SaveChangesAsync();

        await using var plain = w.PlainContext();
        (await plain.ShiftAssignments.AsNoTracking().SingleAsync(x => x.Id == AssignmentId)).Note.Should().Be("set by a detached update");
        (await w.AuditRows()).Should().BeEmpty();
        w.Events.SaveChangesCalls.Should().Be(1);
    }

    [Fact]
    public async Task DeletingTheDeskThePersonWorksIn_LosesTheAuditRow_LogsAnError_AndTheDeleteStaysCommitted()
    {
        // The row of a deleted desk falls back to the tenant, which IS the deleted desk: its id is no longer a valid foreign key for the audit row.
        await using var w = await CreateAsync();
        w.TenantId = 2;
        var desk = await w.Ctx.Companies.SingleAsync(c => c.Id == 2);
        w.Ctx.Companies.Remove(desk);

        var saved = await w.Ctx.SaveChangesAsync();

        saved.Should().Be(1);
        await using var plain = w.PlainContext();
        (await plain.Companies.AsNoTracking().AnyAsync(c => c.Id == 2)).Should().BeFalse("the delete is committed");
        (await w.AuditRows()).Should().BeEmpty();
        w.Log.Messages(LogLevel.Error).Should().ContainSingle().Which.Should().Contain("LOST").And.Contain("company Deleted x1");
    }

    [Fact]
    public async Task AnApiKeyRow_CarriesNoApiKeyId_UnlikeTheHandWrittenApiRows()
    {
        await using var w = await CreateAsync();
        w.NewApiKeyRequest(Subject);
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "via api";

        await w.Ctx.SaveChangesAsync();

        (await w.AutoRows()).Single().Details.Should().NotContain("apiKeyId", "the hand-written API rows (AuditLogServiceExtensions) carry {\"apiKeyId\":N}; the automatic rows name the owner only");
    }

    // ----- the 200-row cap ------------------------------------------------------------------------------------------------------------

    private static async Task AddInstances(AuditCaptureWorld w, int count)
    {
        for (var i = 0; i < count; i++)
            w.Ctx.ShiftInstances.Add(new ShiftInstance
            {
                CompanyId = 1, ShiftTypeId = ShiftTypeId, WorkDate = new DateOnly(2027, 1, 1).AddDays(i), Name = "Gen " + i, StaffingRequired = 1,
            });
        await Task.CompletedTask;
    }

    [Fact]
    public async Task TwoHundredAndOneEntitiesInOneUnscopedSave_WriteExactlyOneBulkRow_WithTheSummedCounts()
    {
        await using var w = await CreateAsync();
        await AddInstances(w, 201);

        await w.Ctx.SaveChangesAsync();

        var row = (await w.AuditRows()).Should().ContainSingle().Subject;
        row.Action.Should().Be("Auto:Bulk");
        row.EntityType.Should().Be("Multiple");
        row.EntityId.Should().BeNull();
        row.CompanyId.Should().Be(1, "a bulk row has no entity of its own: the tenant");
        row.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftInstance\":{\"Added\":201}}}");
        row.Description.Should().Be("Saved 201 changes at once: 201 ShiftInstance added");
    }

    [Fact]
    public async Task TwoHundredEntities_AreStillOneRowEach()
    {
        await using var w = await CreateAsync();
        await AddInstances(w, 200);

        await w.Ctx.SaveChangesAsync();

        (await w.AutoRows()).Should().HaveCount(200).And.OnlyContain(r => r.Action == "Auto:ShiftInstance:Added");
    }

    // ----- inside a bulk scope ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task InsideABulkScope_NoRowsAreWritten_NoExtraSaveRuns_AndTheCountsGoToTheScope()
    {
        await using var w = await CreateAsync();
        var audit = new Mock<IAuditLogService>();
        AuditEntry? summary = null;
        audit.Setup(s => s.LogAsync(It.IsAny<AuditEntry>())).Callback<AuditEntry>(e => summary = e).Returns(Task.CompletedTask);
        var scope = new AuditBulkScope(audit.Object, NullLogger<AuditBulkScope>.Instance);

        await using (var bulk = scope.Begin("DraftCommitted", "DraftSession", 9, "Committed: {changes} changes"))
        {
            await AddInstances(w, 3);
            await w.Ctx.SaveChangesAsync();
            var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
            w.Ctx.ShiftAssignments.Remove(a);
            await w.Ctx.SaveChangesAsync();
            bulk.Complete();
        }

        (await w.AuditRows()).Should().BeEmpty();
        w.Events.SaveChangesCalls.Should().Be(2);
        summary.Should().NotBeNull();
        summary!.Description.Should().Be("Committed: 4 changes");
        summary.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{\"Deleted\":1},\"ShiftInstance\":{\"Added\":3}}}");

        var after = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == ShiftTypeId);
        after.RowColor = "#999999";
        await w.Ctx.SaveChangesAsync();
        (await w.AutoRows()).Should().ContainSingle("capture resumes after the scope");
    }

    // ----- the audit write fails: the business save never does -------------------------------------------------------------------------------

    [Fact]
    public async Task WhenTheAuditSaveFails_TheBusinessChangeStaysCommitted_NothingIsThrown_AnErrorIsLogged_AndTheNextSaveIsNotPoisoned()
    {
        await using var w = await CreateAsync();
        w.TenantId = 999;   // desk 999 does not exist: the audit row's foreign key fails
        var area = await w.Ctx.Areas.SingleAsync(x => x.Id == 1);
        area.DisplayName = "Business change";

        var saved = await w.Ctx.SaveChangesAsync();

        saved.Should().Be(1);
        await using (var plain = w.PlainContext())
            (await plain.Areas.AsNoTracking().SingleAsync(x => x.Id == 1)).DisplayName.Should().Be("Business change");
        (await w.AuditRows()).Should().BeEmpty();
        w.Ctx.ChangeTracker.Entries<AuditLog>().Should().BeEmpty("the failed rows were detached");
        w.Ctx.ChangeTracker.AutoDetectChangesEnabled.Should().BeTrue("the nested save restores the setting");
        var error = w.Log.Messages(LogLevel.Error).Should().ContainSingle().Subject;
        error.Should().Contain("LOST").And.Contain("area Modified x1").And.NotContain("Business change");

        w.TenantId = 1;
        area.DisplayName = "Second change";
        await w.Ctx.SaveChangesAsync();
        (await w.AutoRows()).Should().ContainSingle("the next save writes only its own row");
    }

    [Fact]
    public async Task WhenTheAuditSaveFailsInsideAnExplicitTransaction_TheTransactionStaysUsable_AndTheBusinessChangeCommits()
    {
        await using var w = await CreateAsync();
        await using (var tx = await w.Ctx.Database.BeginTransactionAsync())
        {
            w.TenantId = 999;
            var area = await w.Ctx.Areas.SingleAsync(x => x.Id == 1);
            area.DisplayName = "First";
            await w.Ctx.SaveChangesAsync();   // the audit save fails to its savepoint

            w.TenantId = 1;
            var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
            a.Note = "second, same transaction";
            await w.Ctx.SaveChangesAsync();
            await tx.CommitAsync();
        }

        await using var plain = w.PlainContext();
        (await plain.Areas.AsNoTracking().SingleAsync(x => x.Id == 1)).DisplayName.Should().Be("First");
        (await plain.ShiftAssignments.AsNoTracking().SingleAsync(x => x.Id == AssignmentId)).Note.Should().Be("second, same transaction");
        var rows = await w.AutoRows();
        rows.Should().ContainSingle().Which.EntityType.Should().Be("ShiftAssignment");
        w.Log.Count(LogLevel.Error).Should().Be(1);
    }

    private sealed class ThrowingSwitch : IAuditCaptureSwitch
    {
        public bool IsOn => throw new InvalidOperationException("switch exploded");
    }

    [Fact]
    public async Task AnExceptionInsideTheSnapshotCode_NeverFailsTheBusinessSave_AndIsLogged()
    {
        await using var w = await CreateAsync(new ThrowingSwitch());
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "still saved";

        var saved = await w.Ctx.SaveChangesAsync();

        saved.Should().Be(1);
        await using var plain = w.PlainContext();
        (await plain.ShiftAssignments.AsNoTracking().SingleAsync(x => x.Id == AssignmentId)).Note.Should().Be("still saved");
        (await w.AuditRows()).Should().BeEmpty();
        var error = w.Log.Messages(LogLevel.Error).Should().ContainSingle().Subject;
        error.Should().Contain("NOT audited").And.Contain("InvalidOperationException").And.NotContain("exploded").And.NotContain("still saved");
        w.Capture.HasPending(w.Ctx).Should().BeFalse();
    }

    [Fact]
    public async Task AnExceptionBeforeTheNestedSave_LosesOnlyTheAuditRow_NeverTheBusinessChange()
    {
        await using var w = await CreateAsync();
        // A request whose per-request item bag throws (the actor cache is the first thing touched after the business save).
        var poisoned = new Mock<HttpContext>();
        poisoned.SetupGet(h => h.User).Returns(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, "7") }, "Test")));
        poisoned.SetupGet(h => h.Items).Throws(new InvalidOperationException("request items exploded"));
        w.Http.HttpContext = poisoned.Object;
        var a = await w.Ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
        a.Note = "kept";

        var saved = await w.Ctx.SaveChangesAsync();

        saved.Should().Be(1);
        await using var plain = w.PlainContext();
        (await plain.ShiftAssignments.AsNoTracking().SingleAsync(x => x.Id == AssignmentId)).Note.Should().Be("kept");
        w.Log.Messages(LogLevel.Error).Should().ContainSingle().Which.Should().Contain("LOST").And.Contain("ShiftAssignment Modified x1");
    }

    // ----- two flows at once ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TwoRequestsAtOnce_ShareOneInterceptor_AndEachRowNamesItsOwnActor()
    {
        // The interceptor is a singleton in the app: two requests (two async flows, two contexts, two databases here) must neither see each other's
        // actor nor suppress each other's capture through the nested-save guard.
        await using var fxA = await SqliteDbContextFixture.CreateAsync();
        await using var fxB = await SqliteDbContextFixture.CreateAsync();
        AuditCaptureWorld.Seed(fxA.Db);
        AuditCaptureWorld.Seed(fxB.Db);
        var accessor = new FlowHttpContextAccessor();
        var capture = new AuditChangeCaptureInterceptor(accessor, new AuditCaptureSwitch(), new RecordingLogger<AuditChangeCaptureInterceptor>());
        await using var ctxA = AuditCaptureWorld.BuildContext((Microsoft.Data.Sqlite.SqliteConnection)fxA.Db.Database.GetDbConnection(), capture);
        await using var ctxB = AuditCaptureWorld.BuildContext((Microsoft.Data.Sqlite.SqliteConnection)fxB.Db.Database.GetDbConnection(), capture);

        async Task Flow(AppDbContext ctx, int actorId)
        {
            accessor.HttpContext = AuditCaptureKit.SignedIn(actorId);
            var a = await ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
            for (var i = 0; i < 15; i++)
            {
                a.Note = $"flow {actorId} save {i}";
                await ctx.SaveChangesAsync();
                await Task.Yield();
            }
        }

        await Task.WhenAll(Task.Run(() => Flow(ctxA, Actor)), Task.Run(() => Flow(ctxB, Subject)));

        var rowsA = await fxA.CreateContext().AuditLogs.AsNoTracking().ToListAsync();
        var rowsB = await fxB.CreateContext().AuditLogs.AsNoTracking().ToListAsync();
        rowsA.Should().HaveCount(15).And.OnlyContain(r => r.UserId == Actor && r.Action == "Auto:ShiftAssignment:Modified");
        rowsB.Should().HaveCount(15).And.OnlyContain(r => r.UserId == Subject && r.Action == "Auto:ShiftAssignment:Modified");
    }

    // ----- DbSet.Update on a tracked entity (HomeTypeService.UpdateHomeTypeAsync) ----------------------------------------------------------

    [Fact]
    public async Task DbSetUpdateOnATrackedEntity_RecordsOnlyThePropertyThatReallyChanged()
    {
        await using var w = await CreateAsync();
        var home = new HomeType { CompanyId = 1, MoleculeId = 1, Name = "Rotation A", CreatedBy = Actor };
        w.Ctx.HomeTypes.Add(home);
        await w.Ctx.SaveChangesAsync();
        var firstRows = (await w.AutoRows()).Count;

        home.Name = "Rotation B";
        w.Ctx.HomeTypes.Update(home);   // what HomeTypeService.UpdateHomeTypeAsync does: it flags EVERY property as modified
        await w.Ctx.SaveChangesAsync();

        var rows = await w.AutoRows();
        rows.Should().HaveCount(firstRows + 1);
        var last = rows.Last();
        last.Action.Should().Be("Auto:HomeType:Modified");
        AuditChangeDetails.TryParse(last.Details)!.Changed.Should().Equal("Name");
        last.Description.Should().Be($"HomeType Rotation B ({home.Id}) changed: Name");
    }

    [Fact]
    public async Task HebrewTextInAValue_StaysLiteralInTheStoredDetails()
    {
        await using var w = await CreateAsync();
        var type = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == ShiftTypeId);
        type.NameHe = "משמרת לילה";

        await w.Ctx.SaveChangesAsync();

        (await w.AutoRows()).Single().Details.Should().Contain("משמרת לילה");
    }
}
