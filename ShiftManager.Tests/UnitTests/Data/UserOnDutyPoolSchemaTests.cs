using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// Justice redesign B4 (plan 3): the shape of <see cref="UserOnDutyPool"/> as the model builds it, on real SQLite WITH foreign keys
/// enforced (the schema the application runs on): one row per (user, duty type); deleting the person who set a switch keeps the row and
/// clears the stamp; deleting the user takes their rows.
/// </summary>
public sealed class UserOnDutyPoolSchemaTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly int _owner;
    private readonly int _setter;
    private readonly int _bystander;

    public UserOnDutyPoolSchemaTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        var desk = new Company { Name = "Desk", DisplayName = "Desk" };
        _db.Companies.Add(desk);
        _db.SaveChanges();
        var owner = new AppUser { CompanyId = desk.Id, Email = "owner@test.local", DisplayName = "Owner" };
        var setter = new AppUser { CompanyId = desk.Id, Email = "setter@test.local", DisplayName = "Setter" };
        var bystander = new AppUser { CompanyId = desk.Id, Email = "bystander@test.local", DisplayName = "Bystander" };
        _db.Users.AddRange(owner, setter, bystander);
        _db.SaveChanges();
        (_owner, _setter, _bystander) = (owner.Id, setter.Id, bystander.Id);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private static UserOnDutyPool Row(int userId, int typeValue, OnCallPoolMode mode, int? setBy = null) => new()
    {
        UserId = userId, TypeValue = typeValue, Mode = mode, SetAt = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc), SetByUserId = setBy,
    };

    [Fact]
    public async Task AUserHasAtMostOneRowPerDutyType_ButMayHaveOneForEachType()
    {
        _db.UserOnDutyPools.AddRange(Row(_owner, 0, OnCallPoolMode.On), Row(_owner, 1, OnCallPoolMode.Off), Row(_bystander, 0, OnCallPoolMode.On));
        await _db.SaveChangesAsync();

        _db.UserOnDutyPools.Add(Row(_owner, 0, OnCallPoolMode.Off));
        var act = () => _db.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>("(UserId, TypeValue) is unique");
        _db.ChangeTracker.Clear();
        (await _db.UserOnDutyPools.CountAsync()).Should().Be(3, "the refused row was not stored");
    }

    [Fact]
    public async Task DeletingThePersonWhoSetTheSwitch_KeepsTheRow_AndClearsTheStamp()
    {
        _db.UserOnDutyPools.Add(Row(_owner, 0, OnCallPoolMode.On, setBy: _setter));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await _db.Users.Where(u => u.Id == _setter).ExecuteDeleteAsync();

        var row = await _db.UserOnDutyPools.AsNoTracking().SingleAsync();
        row.UserId.Should().Be(_owner);
        row.Mode.Should().Be(OnCallPoolMode.On, "the switch itself is not lost when its setter leaves");
        row.SetByUserId.Should().BeNull("the stamp is audit only");
    }

    [Fact]
    public async Task DeletingTheUser_RemovesTheirRows_AndOnlyTheirs()
    {
        _db.UserOnDutyPools.AddRange(
            Row(_owner, 0, OnCallPoolMode.On, setBy: _setter),
            Row(_owner, 1, OnCallPoolMode.Off, setBy: _setter),
            Row(_bystander, 0, OnCallPoolMode.On));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await _db.Users.Where(u => u.Id == _owner).ExecuteDeleteAsync();

        var left = await _db.UserOnDutyPools.AsNoTracking().ToListAsync();
        left.Should().ContainSingle().Which.UserId.Should().Be(_bystander);
    }
}
