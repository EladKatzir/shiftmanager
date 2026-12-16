using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.UnitTests.Services.Justice.FairnessTestData;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The <see cref="IJusticeService.GetFairnessViewAsync"/> façade (plan §4.2): no comparison = one build; a
/// comparison = a second build of the same builder with the compare dates, strictly after the first (an
/// <see cref="AppDbContext"/> is not thread-safe), under the same <see cref="FairnessAccess"/> instance, merged by
/// <see cref="FairnessCompareMerge"/>. A fake builder stands in for the three tab builders.
/// </summary>
public class FairnessFacadeTests : IDisposable
{
    private static readonly FairnessCompare Cmp =
        new(FairnessCompareKind.Previous, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);

    private readonly AppDbContext _db;
    private readonly RecordingBuilder _builder = new();

    public FairnessFacadeTests()
    {
        // The fake builders never touch the context; it only has to exist.
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("DataSource=:memory:").Options);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private JusticeService Service() => Service(_builder, _builder, _builder);

    private JusticeService Service(IFairnessBuilder shifts, IFairnessBuilder chores, IFairnessBuilder onCall)
        => new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>(),
            Clock(), names: null, tenantResolver: null, shifts, chores, onCall);

    private static FixedClock Clock()
        => new FixedClock(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero), TimeSpan.Zero);

    /// <summary>Overlap detector: marks itself busy for 25 ms; a second concurrent call raises <see cref="MaxActive"/>.</summary>
    private sealed class RecordingBuilder : IFairnessBuilder
    {
        private int _active;
        public int MaxActive { get; private set; }
        public List<FairnessQuery> Queries { get; } = [];
        public List<FairnessAccess> Accesses { get; } = [];
        public List<(FairnessQuery Query, int? HostMoleculeId)> FocusCalls { get; } = [];

        public async Task<FairnessView> BuildAsync(FairnessQuery q, FairnessAccess access, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _active);
            MaxActive = Math.Max(MaxActive, now);
            Queries.Add(q);
            Accesses.Add(access);
            await Task.Delay(25, ct);
            Interlocked.Decrement(ref _active);

            // December is the "now" figure (10), anything else the "then" figure (4); same person both times.
            var total = q.Period.From.Month == 12 ? 10m : 4m;
            return View(q, PersonTable("shifts", FairnessUnit.Shifts, (1, "Dana", total), (2, "Avi", 2m), (3, "Noa", 2m), (4, "Lee", 2m)));
        }

        public Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery q, int? hostMoleculeId, CancellationToken ct)
        {
            FocusCalls.Add((q, hostMoleculeId));
            return Task.FromResult<IReadOnlyList<FocusItem>>([]);
        }
    }

    [Fact]
    public async Task NoCompare_BuildsOnce_AndReturnsTheBuildersView()
    {
        var q = Query();

        var view = await Service().GetFairnessViewAsync(q, FairnessAccess.None);

        _builder.Queries.Should().HaveCount(1);
        _builder.Queries[0].Should().Be(q);
        view.Tables.Single().Then.Should().BeNull();
        view.Tables.Single().Rows.Should().OnlyContain(r => r.Then == null);

        // Three DISTINCT builders: each tab reaches only its own, for the view and for where-to-focus.
        var shifts = new RecordingBuilder();
        var chores = new RecordingBuilder();
        var onCall = new RecordingBuilder();
        var routed = Service(shifts, chores, onCall);
        var tabs = new[] { FairnessTab.Shifts, FairnessTab.Chores, FairnessTab.OnCall };
        var builders = new[] { shifts, chores, onCall };
        for (var i = 0; i < tabs.Length; i++)
        {
            await routed.GetFairnessViewAsync(Query(tab: tabs[i]), FairnessAccess.None);
            await routed.GetWhereToFocusAsync(Query(tab: tabs[i]), hostMoleculeId: 40 + i);
        }
        for (var i = 0; i < tabs.Length; i++)
        {
            builders[i].Queries.Select(x => x.Tab).Should().Equal(tabs[i]);
            builders[i].FocusCalls.Select(x => (x.Query.Tab, x.HostMoleculeId)).Should().Equal((tabs[i], (int?)(40 + i)));
        }
    }

    [Fact]
    public async Task Compare_BuildsTwice_OneAfterTheOther()
    {
        var q = Query(compare: Cmp);

        await Service().GetFairnessViewAsync(q, FairnessAccess.None);

        _builder.Queries.Should().HaveCount(2);
        _builder.MaxActive.Should().Be(1, "the two builds share one AppDbContext, which is not thread-safe");
    }

    [Fact]
    public async Task Compare_UsesTheSameAccessInstance_AndASecondQueryOfTheCompareDatesWithoutCompare()
    {
        var q = Query(compare: Cmp);
        var access = new FairnessAccess(new HashSet<int> { 1 }, new HashSet<int> { 2 }, false);

        await Service().GetFairnessViewAsync(q, access);

        _builder.Accesses[0].Should().BeSameAs(access);
        _builder.Accesses[1].Should().BeSameAs(access);
        _builder.Queries[0].Should().Be(q with { Compare = null });                   // the "now" build
        _builder.Queries[1].Should().Be(q with
        {
            Period = new FairnessPeriod(FairnessPeriodKind.Custom, Cmp.From, Cmp.To, false),
            Compare = null,
        });
    }

    [Fact]
    public async Task Compare_TheResultCarriesThen_ForTheTableAndEveryRow()
    {
        var view = await Service().GetFairnessViewAsync(Query(compare: Cmp), FairnessAccess.None);

        var table = view.Tables.Single();
        table.Then.Should().NotBeNull();
        table.Then!.Period.Should().Be(Cmp);
        var dana = table.Rows.Single(r => r.DomId == "p1");
        (dana.Total, dana.Then!.Total, dana.Then.Change).Should().Be((10m, 4m, 6m));
        table.Rows.Should().OnlyContain(r => r.Then != null);
    }
}
