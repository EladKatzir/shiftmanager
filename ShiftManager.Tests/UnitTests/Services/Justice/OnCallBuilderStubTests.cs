using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// B1 stub, deleted by B4 when it fills the OnCall builder: through <see cref="IJusticeService"/> the OnCall tab
/// answers <see cref="FairnessView.Empty"/> and an empty where-to-focus list. The file is self-contained on purpose:
/// no stub file is shared by parallel batches (plan section 7.3).
/// </summary>
public class OnCallBuilderStubTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public OnCallBuilderStubTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task OnCallTab_ReturnsAnEmptyView_AndAnEmptyFocusList()
    {
        var service = new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(),
            Mock.Of<IOnDutyService>(), FixedClock.OnLocalDate(new DateOnly(2026, 12, 16)));
        var period = new FairnessPeriod(FairnessPeriodKind.Month, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), false);
        var q = new FairnessQuery(FairnessTab.OnCall, period, MoleculeId: 1, JobTypeId: null, AreaId: 1, Chores: null);

        var view = await service.GetFairnessViewAsync(q, FairnessAccess.None);
        var focus = await service.GetWhereToFocusAsync(q, hostMoleculeId: 1);

        var empty = FairnessView.Empty(q);
        view.Query.Should().Be(q);
        view.Tables.Should().BeEmpty();
        view.Breadcrumb.Should().BeEmpty();
        view.JobTypeOptions.Should().BeEmpty();
        view.ScopeName.Should().Be(empty.ScopeName);
        view.IsTech.Should().BeFalse();
        focus.Should().BeEmpty();
    }
}
