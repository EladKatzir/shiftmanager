using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Tests.UnitTests.Models;

/// <summary>
/// Provenance of generated HOME rows: <see cref="ShiftAssignment.GeneratedByHomeTypeId"/> marks a row the rotation
/// generator wrote (null = manual / not generated) and <see cref="AppUser.HomeGeneratedThrough"/> records how far a
/// user's rotation has been generated, so the daily top-up never resurrects a row someone deleted by hand.
/// Real SQLite, same fixture shape as HomeTypeServiceTests.
/// </summary>
public sealed class HomeRotationProvenanceTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;

    public HomeRotationProvenanceTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private AppDbContext Fresh() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);

    [Fact]
    public async Task ShiftAssignment_GeneratedByHomeTypeId_RoundTrips_AndDefaultsToNull()
    {
        var manual = new ShiftAssignment { CompanyId = 1, ShiftInstanceId = 1, UserId = 10 };
        var generated = new ShiftAssignment { CompanyId = 1, ShiftInstanceId = 2, UserId = 10, GeneratedByHomeTypeId = 7 };
        _db.ShiftAssignments.AddRange(manual, generated);
        await _db.SaveChangesAsync();

        using var reload = Fresh();
        var rows = await reload.ShiftAssignments.IgnoreQueryFilters().OrderBy(a => a.Id).ToListAsync();

        rows.Should().HaveCount(2);
        rows[0].GeneratedByHomeTypeId.Should().BeNull("a row nobody generated is manual");
        rows[1].GeneratedByHomeTypeId.Should().Be(7);
    }

    [Fact]
    public async Task AppUser_HomeGeneratedThrough_RoundTrips()
    {
        var user = new AppUser { CompanyId = 1, Email = "p@example.test", DisplayName = "P", HomeGeneratedThrough = new DateOnly(2027, 6, 30) };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        using var reload = Fresh();
        var loaded = await reload.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == user.Id);

        loaded.HomeGeneratedThrough.Should().Be(new DateOnly(2027, 6, 30));
    }

    [Fact]
    public void ShiftAssignments_HaveAnIndexOnGeneratedByHomeTypeIdAndUserId()
    {
        var entity = _db.Model.FindEntityType(typeof(ShiftAssignment))!;

        entity.GetIndexes().Should().Contain(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(ShiftAssignment.GeneratedByHomeTypeId), nameof(ShiftAssignment.UserId) }),
            "the sync deletes a user's stamped future rows by (GeneratedByHomeTypeId, UserId)");
    }
}
