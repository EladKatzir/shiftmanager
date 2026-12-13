using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// SEC-1: the Draft overlay's note-id writes (stage an edit / a delete of an existing note) resolve the note's cell first, as the
/// live NoteEdit / NoteDelete do. A note on a person the Team page does not list is, for a Team-only viewer, exactly an unknown
/// note id: <see cref="StageResult.NotFound"/>, never <see cref="StageResult.Forbidden"/> (which would say "this note exists").
/// The viewer owns an active draft of their own (any draft will do: the note is looked up before the draft's coverage is checked).
/// </summary>
public sealed class TeamProjectionDraftStagingGateTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;
    private const int Nobody = 987654;

    private DraftAnnotationTestKit _kit = null!;
    private int _session;
    private readonly Dictionary<int, int> _noteOf = new();

    public async Task InitializeAsync()
    {
        _kit = await DraftAnnotationTestKit.CreateAsync();
        _session = await _kit.AddSessionAsync(TeamViewer);
        foreach (var person in new[] { W.Alice, W.Carol, W.Ina, W.Rina, W.Mila, W.Bob })
            _noteOf[person] = await _kit.H.CreateNoteAsync(H.Person(H.OverviewDesk1, person), "NOTE-SECRET-" + person, W.PEmployee);
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        return Task.CompletedTask;
    }

    private Task<StageResult> EditAsync(int noteId) =>
        _kit.AsAsync(TeamViewer, s => s.StageNoteEditAsync(_session, noteId, "changed", TeamViewer));

    private Task<StageResult> DeleteAsync(int noteId) =>
        _kit.AsAsync(TeamViewer, s => s.StageNoteDeleteAsync(_session, noteId, TeamViewer));

    private Task<int> StagedAsync() => _kit.World.Db.DraftAnnotationChanges.CountAsync();

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    [InlineData(W.Mila)]
    [InlineData(W.Bob)]
    public async Task StagingAnEditOrADeleteOfAHiddenPersonsNote_IsExactlyAnUnknownNoteId(int hidden)
    {
        (await EditAsync(Nobody)).Should().BeOfType<StageResult.NotFound>("the premise");
        (await DeleteAsync(Nobody)).Should().BeOfType<StageResult.NotFound>("the premise");

        (await EditAsync(_noteOf[hidden])).Should().Be(new StageResult.NotFound());
        (await DeleteAsync(_noteOf[hidden])).Should().Be(new StageResult.NotFound());
        (await StagedAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Carol)]
    public async Task StagingAnEditOrADeleteOfAListedPersonsNote_IsStillRefusedAsReadOnly(int listed)
    {
        (await EditAsync(_noteOf[listed])).Should().BeOfType<StageResult.Forbidden>();
        (await DeleteAsync(_noteOf[listed])).Should().BeOfType<StageResult.Forbidden>();
        (await StagedAsync()).Should().Be(0);
    }
}
