using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// <see cref="RoleRankGuard.GetUserRanksAsync"/> resolves many users' ranks in two queries (the HomeTypes dropdown filters
/// hundreds of users) and must agree with <see cref="RoleRankGuard.GetUserRankAsync"/> for every user.
/// </summary>
public class RoleRankGuardBulkTests
{
    private static async Task<SqliteDbContextFixture> SeededAsync()
    {
        var f = await SqliteDbContextFixture.CreateAsync();
        var db = f.Db;
        db.RoleTemplates.AddRange(
            new RoleTemplate { Id = 11, Key = "Owner", SortOrder = 1, DerivedUserRole = UserRole.Owner },
            new RoleTemplate { Id = 7, Key = "MoleculeAdmin", SortOrder = 3, DerivedUserRole = UserRole.Manager },
            new RoleTemplate { Id = 3, Key = "Lead", SortOrder = 20, DerivedUserRole = UserRole.Manager },
            new RoleTemplate { Id = 1, Key = "Employee", SortOrder = 100, DerivedUserRole = UserRole.Employee });
        db.Users.AddRange(
            new AppUser { Id = 100, Email = "mol@t", DisplayName = "Mol", CompanyId = 1, RoleTemplateId = 7, Role = UserRole.Manager },
            new AppUser { Id = 200, Email = "lead@t", DisplayName = "Lead", CompanyId = 1, RoleTemplateId = 3, Role = UserRole.Manager },
            new AppUser { Id = 300, Email = "emp@t", DisplayName = "Emp", CompanyId = 1, RoleTemplateId = 1, Role = UserRole.Employee },
            new AppUser { Id = 500, Email = "none@t", DisplayName = "NoTemplate", CompanyId = 1, RoleTemplateId = null, Role = UserRole.Employee });
        await db.SaveChangesAsync();
        return f;
    }

    [Fact]
    public async Task GetUserRanksAsync_MatchesGetUserRankAsync_ForEveryUser()
    {
        await using var f = await SeededAsync();
        var ids = new[] { 100, 200, 300, 500 };

        var bulk = await RoleRankGuard.GetUserRanksAsync(f.Db, ids);

        foreach (var id in ids)
            bulk[id].Should().Be(await RoleRankGuard.GetUserRankAsync(f.Db, id), $"user {id}: the bulk rank must equal the single rank");
        bulk[100].Should().Be(3);
        bulk[500].Should().Be(100, "a user with no template ranks by the template their role maps to");
    }

    [Fact]
    public async Task GetUserRanksAsync_UnknownUser_IsLeastSenior()
    {
        await using var f = await SeededAsync();

        var bulk = await RoleRankGuard.GetUserRanksAsync(f.Db, new[] { 100, 9999 });

        bulk[9999].Should().Be(RoleRankGuard.LeastSeniorRank, "an unknown user fails closed, as in the single-user method");
    }

    [Fact]
    public async Task GetUserRanksAsync_EmptyInput_ReturnsEmpty_AndDuplicatesAreFine()
    {
        await using var f = await SeededAsync();

        (await RoleRankGuard.GetUserRanksAsync(f.Db, Array.Empty<int>())).Should().BeEmpty();
        (await RoleRankGuard.GetUserRanksAsync(f.Db, new[] { 200, 200, 200 })).Should().ContainSingle().Which.Value.Should().Be(20);
    }
}
