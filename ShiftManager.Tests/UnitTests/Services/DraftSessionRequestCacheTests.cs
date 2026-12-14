using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-5 (R143): the request's one <c>DraftSessions</c> read. <see cref="DraftSessionRequestCache"/> keeps what a request has read of
/// a draft session; the page's lookup of its draft seeds it; the mode configuration, the grid builder (through the staging
/// service) and the Draft-commit hook read it. The page-level counts are pinned per render in
/// <c>ShiftsPageAnnotationQueryCountTests</c> (SH-01 kit); this class pins the cache itself, that each of the three page lookups
/// seeds it, that the mode configuration decides the same from a cached session as from a row, and that the application registers it.
/// Real SQLite (the annotation world), every command counted.
/// </summary>
public sealed class DraftSessionRequestCacheTests : IAsyncLifetime
{
    private const string Sessions = "DraftSessions";

    private DraftAnnotationTestKit _kit = null!;
    private W World => _kit.World;

    public async Task InitializeAsync() => _kit = await DraftAnnotationTestKit.CreateAsync();

    public Task DisposeAsync()
    {
        _kit.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>One request's context (counted), as the application scopes it.</summary>
    private sealed class Request : IDisposable
    {
        private readonly W.Caller _caller;

        public Request(W world, int userId)
        {
            _caller = world.As(userId);
            Counter = new AnnotationQueryCounter();
            var options = new DbContextOptionsBuilder<AppDbContext>(world.Options).AddInterceptors(Counter);
            Db = new AppDbContext(options.Options, _caller.Tenant);
            Cache = new DraftSessionRequestCache(Db);
        }

        public AnnotationQueryCounter Counter { get; }
        public AppDbContext Db { get; }
        public DraftSessionRequestCache Cache { get; }

        public void Dispose()
        {
            Db.Dispose();
            _caller.Dispose();
        }
    }

    // ---- the cache -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GetAsync_ReadsTheRowOnce_AndAnswersTheSameSessionAfterwards()
    {
        var id = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        using var request = new Request(World, W.PMoleculeAdmin);

        var first = await request.Cache.GetAsync(id);
        var second = await request.Cache.GetAsync(id);
        var third = await request.Cache.GetAsync(id);

        first.Should().NotBeNull();
        first!.OwnerUserId.Should().Be(W.PMoleculeAdmin);
        second.Should().BeSameAs(first);
        third.Should().BeSameAs(first);
        request.Counter.CountFor(Sessions).Should().Be(1, "one read per request, however many consumers ask");
    }

    [Fact]
    public async Task GetAsync_OfAnIdNobodyHasRead_IsOneReadPerId()
    {
        var a = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        var b = await _kit.AddSessionAsync(W.PMoleculeAdmin, jobTypeId: W.Text);
        using var request = new Request(World, W.PMoleculeAdmin);

        (await request.Cache.GetAsync(a))!.Id.Should().Be(a);
        (await request.Cache.GetAsync(b))!.Id.Should().Be(b);
        await request.Cache.GetAsync(a);
        await request.Cache.GetAsync(b);

        request.Counter.CountFor(Sessions).Should().Be(2);
    }

    [Fact]
    public async Task GetAsync_OfAnUnknownId_IsNull_AndTheAnswerIsKeptToo()
    {
        using var request = new Request(World, W.PMoleculeAdmin);

        (await request.Cache.GetAsync(987654)).Should().BeNull();
        (await request.Cache.GetAsync(987654)).Should().BeNull();

        request.Counter.CountFor(Sessions).Should().Be(1, "an unknown id is not asked twice in a request");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task GetAsync_OfANonPositiveId_IsNull_WithoutARead(int id)
    {
        using var request = new Request(World, W.PMoleculeAdmin);

        (await request.Cache.GetAsync(id)).Should().BeNull();

        request.Counter.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task Remember_AnswersWithoutAnyRead()
    {
        var id = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        using var request = new Request(World, W.PMoleculeAdmin);
        var session = await request.Db.DraftSessions.SingleAsync(d => d.Id == id);   // the page's own (tracked) lookup
        request.Counter.Reset();

        request.Cache.Remember(session);
        var answered = await request.Cache.GetAsync(id);

        answered.Should().BeSameAs(session, "the consumers see the very session the page found");
        request.Counter.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task Remember_OfNothing_RecordsNothing()
    {
        var id = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        using var request = new Request(World, W.PMoleculeAdmin);

        request.Cache.Remember(null);
        (await request.Cache.GetAsync(id)).Should().NotBeNull("a lookup that found no draft says nothing about any session");

        request.Counter.CountFor(Sessions).Should().Be(1);
    }

    [Fact]
    public async Task ASeparateRequest_ReadsAgain_TheCacheIsPerRequest()
    {
        var id = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        using (var first = new Request(World, W.PMoleculeAdmin))
        {
            await first.Cache.GetAsync(id);
        }

        await World.Db.DraftSessions.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DraftSessionStatus.Committed));
        using var second = new Request(World, W.PMoleculeAdmin);

        (await second.Cache.GetAsync(id))!.Status.Should().Be(DraftSessionStatus.Committed, "nothing outlives the request");
        second.Counter.CountFor(Sessions).Should().Be(1);
    }

    // ---- the three page lookups seed it ------------------------------------------------------------------------------------

    [Fact]
    public async Task TheShiftsPageLookup_SeedsTheCache()
    {
        var id = await _kit.AddSessionAsync(W.PMoleculeAdmin);   // Shifts, M1, Alhut, the week of W.D
        using var request = new Request(World, W.PMoleculeAdmin);
        var service = new DraftModeService(request.Db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IShiftAssignScope>(), sessionCache: request.Cache);

        var found = await service.GetActiveDraftAsync(W.PMoleculeAdmin, W.Molecule1, W.Alhut, W.D);
        request.Counter.Reset();

        found!.Id.Should().Be(id);
        (await request.Cache.GetAsync(id)).Should().BeSameAs(found);
        request.Counter.Commands.Should().BeEmpty("the consumers need no read after the page's lookup");
    }

    [Fact]
    public async Task TheChoresPageLookup_SeedsTheCache()
    {
        var id = await _kit.AddSessionAsync(W.PMoleculeAdmin, DraftSurface.Chores);
        using var request = new Request(World, W.PMoleculeAdmin);
        var service = new DraftChoreService(request.Db, Mock.Of<IBusyService>(), Mock.Of<IGrantService>(), Mock.Of<INotificationService>(),
            sessionCache: request.Cache);

        var found = await service.GetActiveChoreDraftAsync(W.PMoleculeAdmin, W.Molecule1, W.D);
        request.Counter.Reset();

        found!.Id.Should().Be(id);
        (await request.Cache.GetAsync(id)).Should().BeSameAs(found);
        request.Counter.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task TheOnCallPageLookup_SeedsTheCache()
    {
        var id = await _kit.AddSessionAsync(W.PMoleculeAdmin, DraftSurface.OnCall, areaId: W.Area1);
        using var request = new Request(World, W.PMoleculeAdmin);
        var service = new DraftDutyService(request.Db, Mock.Of<IOnDutyService>(), sessionCache: request.Cache);

        var found = await service.GetActiveDraftAsync(W.PMoleculeAdmin, W.Area1, W.D);
        request.Counter.Reset();

        found!.Id.Should().Be(id);
        (await request.Cache.GetAsync(id)).Should().BeSameAs(found);
        request.Counter.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task APageLookupThatFindsNoDraft_SeedsNothing()
    {
        using var request = new Request(World, W.PMoleculeAdmin);
        var service = new DraftModeService(request.Db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IShiftAssignScope>(), sessionCache: request.Cache);

        (await service.GetActiveDraftAsync(W.PMoleculeAdmin, W.Molecule1, W.Alhut, W.D)).Should().BeNull();

        request.Counter.CountFor(Sessions).Should().Be(1);
    }

    // ---- the mode configuration decides the same from a cached session as from a row ------------------------------------------

    public static TheoryData<string, bool> Sessions_ForTheModeConfiguration => new()
    {
        { "own active draft of this calendar", true },
        { "another user's draft", false },
        { "own draft, committed", false },
        { "own active draft of another job type", false },
        { "own active chores draft", false },
        { "own active on-call draft", false },
    };

    [Theory]
    [MemberData(nameof(Sessions_ForTheModeConfiguration))]
    public async Task TheModeConfiguration_OffersTheDraft_OnlyForTheCallersOwnActiveDraftOfThisCalendar(string which, bool offered)
    {
        var caller = W.PMoleculeAdmin;
        var id = which switch
        {
            "another user's draft" => await _kit.AddSessionAsync(W.PBRDirector),
            "own draft, committed" => await _kit.AddSessionAsync(caller, status: DraftSessionStatus.Committed),
            "own active draft of another job type" => await _kit.AddSessionAsync(caller, jobTypeId: W.Text),
            "own active chores draft" => await _kit.AddSessionAsync(caller, DraftSurface.Chores),
            "own active on-call draft" => await _kit.AddSessionAsync(caller, DraftSurface.OnCall, areaId: W.Area1),
            _ => await _kit.AddSessionAsync(caller)
        };

        // Unseeded (the cache reads the row once) and seeded (the page's lookup has already put the session there).
        foreach (var seeded in new[] { false, true })
        {
            var counter = new AnnotationQueryCounter();
            using var page = new ShiftsPageKit(World, caller, interceptor: counter);
            var model = page.Model(W.Molecule1, W.Alhut);
            model.ActiveDraftId = id;
            if (seeded)
                page.Sessions.Remember(await page.Db.DraftSessions.SingleAsync(d => d.Id == id));
            counter.Reset();

            var config = await page.ModeConfigAsync(model);

            config.Should().NotBeNull();
            config!.DraftSessionId.Should().Be(offered ? id : null, $"{which} (seeded: {seeded})");
            counter.CountFor(Sessions).Should().Be(seeded ? 0 : 1, $"{which} (seeded: {seeded})");
        }
    }

    // ---- the registration -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCache_IsRegisteredScoped_AheadOfTheThreeDraftServices()
    {
        var program = CssTestHelpers.ReadRepoFile("Program.cs");

        var cache = program.IndexOf("AddScoped<IDraftSessionRequestCache, DraftSessionRequestCache>()", StringComparison.Ordinal);
        cache.Should().BeGreaterThan(-1, "scoped, like the DbContext it reads through: one cache per request");
        program.Should().Contain("AddScoped<DraftModeService>()").And.Contain("AddScoped<DraftChoreService>()").And.Contain("AddScoped<DraftDutyService>()");
        program.IndexOf("AddScoped<DraftModeService>()", StringComparison.Ordinal).Should().BeGreaterThan(cache);
    }
}
