using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Services;
using ShiftManager.Services.Audit;

namespace ShiftManager.Tests.UnitTests.Services.Audit;

/// <summary>
/// PT-26 (B3 review fix 1): a summary row must never claim a count it does not have. The capture counts a save only when it is ON
/// (<see cref="IAuditCaptureSwitch"/>), so a commit made while the capture is off, or a commit that changed only what the capture does not track
/// (a draft session's annotations, a status), used to be written as "Committed draft 5 (Shifts): 0 changes" with <c>counts:{}</c>. Now:
/// <list type="bullet">
/// <item>the optional <c>countClause</c> (": {changes} change{s}") is appended only when changes were really counted;</item>
/// <item>the switch is read ONCE at <c>Begin</c>: off at Begin means no count wording and NO Details (nothing was counted, so there is nothing to show);</item>
/// <item>on, but nothing counted: no count wording, and the Details stay the empty bulk summary (the viewer says no single change was recorded).</item>
/// </list>
/// </summary>
public sealed class AuditBulkScopeUncountedTests
{
    private const string Clause = ": {changes} change{s}";

    private sealed class Recorder
    {
        public readonly List<AuditEntry> Entries = new();
        public Mock<IAuditLogService> Service { get; } = new();

        public Recorder()
            => Service.Setup(s => s.LogAsync(It.IsAny<AuditEntry>())).Callback<AuditEntry>(e => Entries.Add(e)).Returns(Task.CompletedTask);
    }

    private static CaptureResult Counts(string type, string op, int n)
    {
        var result = new CaptureResult();
        for (var i = 0; i < n; i++)
            result.Count(type, op);
        return result;
    }

    private static AuditBulkScope NewScope(Recorder recorder, IAuditCaptureSwitch? captureSwitch)
        => new(recorder.Service.Object, NullLogger<AuditBulkScope>.Instance, captureSwitch);

    [Theory]
    [InlineData(1, "Committed draft 5 (Shifts): 1 change")]
    [InlineData(2, "Committed draft 5 (Shifts): 2 changes")]
    [InlineData(40, "Committed draft 5 (Shifts): 40 changes")]
    public async Task WhenChangesWereCounted_TheClauseIsAppended_InTheRightNumber(int changes, string expected)
    {
        var recorder = new Recorder();
        await using (var bulk = NewScope(recorder, new AuditCaptureSwitch()).Begin("DraftCommitted", "DraftSession", 5, "Committed draft 5 (Shifts)", Clause))
        {
            AuditBulkScope.TryCount(Counts("ShiftAssignment", "Added", changes));
            bulk.Complete();
        }

        var entry = recorder.Entries.Should().ContainSingle().Subject;
        entry.Description.Should().Be(expected);
        entry.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{\"Added\":" + changes + "}}}");
    }

    [Fact]
    public async Task WhenTheCaptureIsOffAtBegin_TheSummaryHasNoCountWording_AndNoDetails()
    {
        var recorder = new Recorder();
        var captureSwitch = new AuditCaptureSwitch();
        captureSwitch.Update(flagOn: false, hardOff: false);

        await using (var bulk = NewScope(recorder, captureSwitch).Begin("DraftCommitted", "DraftSession", 5, "Committed draft 5 (Shifts)", Clause))
            bulk.Complete();

        var entry = recorder.Entries.Should().ContainSingle("the commit still happened and is still summarised").Subject;
        entry.Description.Should().Be("Committed draft 5 (Shifts)", "no count is claimed when nothing was counted");
        entry.Details.Should().BeNull("with the capture off there is no count to show: an empty one would read as 'nothing changed'");
    }

    [Fact]
    public async Task TheSwitchIsReadOnceAtBegin_ATurnOnInTheMiddleDoesNotMakeAPartialCountLookReal()
    {
        var recorder = new Recorder();
        var captureSwitch = new AuditCaptureSwitch();
        captureSwitch.Update(flagOn: false, hardOff: false);

        await using (var bulk = NewScope(recorder, captureSwitch).Begin("DraftCommitted", "DraftSession", 5, "Committed draft 5 (Shifts)", Clause))
        {
            captureSwitch.Update(flagOn: true, hardOff: false);
            AuditBulkScope.TryCount(Counts("ShiftAssignment", "Added", 2));   // only the later saves were counted: not the whole operation
            bulk.Complete();
        }

        var entry = recorder.Entries.Should().ContainSingle().Subject;
        entry.Description.Should().Be("Committed draft 5 (Shifts)");
        entry.Details.Should().BeNull();
    }

    [Fact]
    public async Task WhenTheCaptureIsOnButNothingWasCounted_TheSummaryHasNoCountWording_AndTheEmptyBulkDetails()
    {
        var recorder = new Recorder();

        await using (var bulk = NewScope(recorder, new AuditCaptureSwitch()).Begin("DraftCommitted", "DraftSession", 5, "Committed draft 5 (Shifts)", Clause))
            bulk.Complete();

        var entry = recorder.Entries.Should().ContainSingle().Subject;
        entry.Description.Should().Be("Committed draft 5 (Shifts)", "not '0 changes': only the changes of the tracked entities are counted");
        entry.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{}}");
    }

    [Fact]
    public async Task ANestedSuppressOnlyScopeThatSwallowedTheCounts_LeavesTheOuterWithoutACountClaim()
    {
        var recorder = new Recorder();
        var scope = NewScope(recorder, new AuditCaptureSwitch());

        await using (var outer = scope.Begin("DraftCommitted", "DraftSession", 5, "Committed draft 5 (Shifts)", Clause))
        {
            await using (var inner = scope.Begin(null, "X", null, "generator"))
            {
                AuditBulkScope.TryCount(Counts("ShiftInstance", "Added", 40));
                inner.Complete();
            }
            outer.Complete();
        }

        recorder.Entries.Should().ContainSingle().Which.Description.Should().Be("Committed draft 5 (Shifts)");
    }

    [Fact]
    public async Task WithoutASwitch_TheCaptureCountsAsOn_AndAScopeWithoutAClauseKeepsItsDescription()
    {
        var recorder = new Recorder();

        await using (var bulk = NewScope(recorder, captureSwitch: null).Begin("Generated", "ShiftProgram", 2, "Generated {changes} rows"))
        {
            AuditBulkScope.TryCount(Counts("ShiftInstance", "Added", 3));
            bulk.Complete();
        }

        var entry = recorder.Entries.Should().ContainSingle().Subject;
        entry.Description.Should().Be("Generated 3 rows", "the {changes} placeholder of the description itself works as it always did");
        entry.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftInstance\":{\"Added\":3}}}");
    }
}
