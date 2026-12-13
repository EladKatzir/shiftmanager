using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models.Annotations;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using K = ShiftManager.Tests.Helpers.DraftAnnotationTestKit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// UI-06 fix round 2 (N-1): two tabs of the same drafter first-stage the same anchor at once. Tab 1 was opened on the
/// older version and has read it as live; then the live value moves and tab 2 (opened on the newer version) inserts its
/// staged row first, with the newer base. Tab 1's insert hits the unique index and falls back to the winner's row: its
/// text must NOT land on that row (the commit would compare the newer base with the live version, see no clash, and
/// replace the live value unseen) — it is answered the live-shape conflict and nothing is written.
/// <para>Seam: the staging service under test gets its own context on the world's connection with a
/// <see cref="SaveChangesInterceptor"/> (the FND-03 race tests' seam) that runs the competing requests just before its
/// first SaveChanges — after its reads, before its insert. Real SQLite, real unique indexes.</para>
/// </summary>
public sealed class DraftStagingRaceTests : IAsyncLifetime
{
    private K _k = null!;

    public async Task InitializeAsync() => _k = await K.CreateAsync();

    public Task DisposeAsync()
    {
        _k.Dispose();
        return Task.CompletedTask;
    }

    private static CellAnchor Header() => H.Header(K.ShiftsM1);

    /// <summary>One staging request of <paramref name="userId"/> whose first SaveChanges is preceded by <paramref name="competitor"/>.</summary>
    private async Task<(StageResult Result, bool Fired)> RacedAsync(int userId, Func<Task> competitor,
        Func<DraftAnnotationStaging, Task<StageResult>> call)
    {
        using var caller = _k.World.As(userId);
        var interceptor = new BeforeFirstSave(competitor);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_k.World.Connection)
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new AppDbContext(options, caller.Tenant);
        var accessor = new HttpContextAccessor { HttpContext = caller.Http };
        var staging = new DraftAnnotationStaging(db, W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(db, new W.FixedTime(W.D)), _k.H.Notifications.Object,
            new AuditLogService(db, caller.Tenant, accessor, NullLogger<AuditLogService>.Instance),
            new TeamProjectionRoster(db, W.JobTypes(db)), new W.FixedTime(W.D), NullLogger<DraftAnnotationStaging>.Instance);
        var result = await call(staging);
        _k.World.Db.ChangeTracker.Clear();
        return (result, interceptor.Fired);
    }

    [Fact]
    public async Task FreeText_LosingTheInsertRaceToATabWithANewerBase_IsTheConflict_AndTheWinnersRowIsUntouched()
    {
        const int a = W.PMoleculeAdmin, b = W.PEmployee;
        var session = await _k.AddSessionAsync(a);
        var v1 = await _k.H.SaveFreeTextAsync(Header(), "one", 0, b);
        var v2 = 0;

        var (result, fired) = await RacedAsync(a,
            async () =>
            {
                v2 = await _k.H.SaveFreeTextAsync(Header(), "B wrote two", v1, b);
                K.ChangeIdOf(await _k.AsAsync(a, s => s.StageFreeTextAsync(session, Header(), "tab 2, seen two", a, v2)));
            },
            s => s.StageFreeTextAsync(session, Header(), "tab 1, never saw two", a, v1));

        fired.Should().BeTrue("the premise: the competitors ran between the read and the insert");
        var conflict = result.Should().BeOfType<StageResult.FreeTextConflict>().Subject;
        conflict.Server.Text.Should().Be("B wrote two");
        conflict.Server.Version.Should().Be(v2);
        var row = (await _k.ChangesAsync(session)).Single();
        row.Text.Should().Be("tab 2, seen two");
        row.BaseVersion.Should().Be(v2);
    }

    [Fact]
    public async Task FreeText_LosingTheInsertRaceToATabWithTheSameBase_StillTakesTheWinnersRow()
    {
        const int a = W.PMoleculeAdmin, b = W.PEmployee;
        var session = await _k.AddSessionAsync(a);
        var v1 = await _k.H.SaveFreeTextAsync(Header(), "one", 0, b);

        var (result, fired) = await RacedAsync(a,
            async () => K.ChangeIdOf(await _k.AsAsync(a, s => s.StageFreeTextAsync(session, Header(), "first click", a, v1))),
            s => s.StageFreeTextAsync(session, Header(), "second click", a, v1));

        fired.Should().BeTrue();
        var row = (await _k.ChangesAsync(session)).Single();
        result.Should().Be(new StageResult.Staged(row.Id));
        row.Text.Should().Be("second click");
        row.BaseVersion.Should().Be(v1);
    }

    [Fact]
    public async Task NoteEdit_LosingTheInsertRaceToATabWithANewerBase_IsTheConflict_AndTheWinnersRowIsUntouched()
    {
        const int author = W.PEmployee;
        var session = await _k.AddSessionAsync(author);
        var note = await _k.H.CreateNoteAsync(Header(), "one", author);

        var (result, fired) = await RacedAsync(author,
            async () =>
            {
                await _k.H.EditNoteAsync(note, "edited live: two", 1, author);
                K.ChangeIdOf(await _k.AsAsync(author, s => s.StageNoteEditAsync(session, note, "tab 2, seen two", author, 2)));
            },
            s => s.StageNoteEditAsync(session, note, "tab 1, never saw two", author, 1));

        fired.Should().BeTrue("the premise: the competitors ran between the read and the insert");
        var conflict = result.Should().BeOfType<StageResult.NoteConflict>().Subject;
        conflict.Server.Text.Should().Be("edited live: two");
        conflict.Server.Version.Should().Be(2);
        var row = (await _k.ChangesAsync(session)).Single();
        row.Op.Should().Be(DraftAnnotationOp.NoteEdit);
        row.Text.Should().Be("tab 2, seen two");
        row.BaseVersion.Should().Be(2);
    }

    [Fact]
    public async Task NoteEdit_LosingTheInsertRaceToATabWithTheSameBase_StillTakesTheWinnersRow()
    {
        const int author = W.PEmployee;
        var session = await _k.AddSessionAsync(author);
        var note = await _k.H.CreateNoteAsync(Header(), "one", author);

        var (result, fired) = await RacedAsync(author,
            async () => K.ChangeIdOf(await _k.AsAsync(author, s => s.StageNoteEditAsync(session, note, "first click", author, 1))),
            s => s.StageNoteEditAsync(session, note, "second click", author, 1));

        fired.Should().BeTrue();
        var row = (await _k.ChangesAsync(session)).Single();
        result.Should().Be(new StageResult.Staged(row.Id));
        row.Text.Should().Be("second click");
        row.BaseVersion.Should().Be(1);
    }

    private sealed class BeforeFirstSave : SaveChangesInterceptor
    {
        private Func<Task>? _competitor;

        public BeforeFirstSave(Func<Task> competitor) => _competitor = competitor;

        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var competitor = Interlocked.Exchange(ref _competitor, null);
            if (competitor != null)
            {
                Fired = true;
                await competitor();
            }
            return result;
        }
    }
}
