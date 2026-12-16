using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// Justice redesign B4 (plan 3, 7.7): the real hard-delete handler of <c>/Admin/Users</c> (<c>OnPostDeleteUserAsync</c>) over a real
/// SQLite file with foreign keys enforced, next to <see cref="CalendarAnnotationUserDeleteTests"/>. A user who holds on-call pool
/// switches must stay deletable (the pool's owner reference is a cascade and its setter reference is set to null, plus an explicit step in
/// the handler), and the switches go with them.
/// </summary>
public sealed class UserOnDutyPoolUserDeleteTests : IAsyncLifetime
{
    private ApiKeyTestDb _db = null!;

    public async Task InitializeAsync() => _db = await ApiKeyTestDb.CreateAsync();

    public Task DisposeAsync()
    {
        _db.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task DeletingAUserThroughTheAdminPage_Succeeds_RemovesTheirPoolRows_AndClearsTheStampOnOthers()
    {
        const int subject = ApiKeyTestDb.OwnerId;
        const int other = ApiKeyTestDb.OtherUserId;
        var setAt = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        await using (var ctx = _db.CreateContext())
        {
            ctx.UserOnDutyPools.AddRange(
                new UserOnDutyPool { UserId = subject, TypeValue = 0, Mode = OnCallPoolMode.On, SetAt = setAt, SetByUserId = other },
                new UserOnDutyPool { UserId = subject, TypeValue = 1, Mode = OnCallPoolMode.Off, SetAt = setAt },
                new UserOnDutyPool { UserId = other, TypeValue = 0, Mode = OnCallPoolMode.On, SetAt = setAt, SetByUserId = subject });
            await ctx.SaveChangesAsync();
        }

        var result = await _db.DeleteUserViaAdminPageAsync(subject);

        result.Should().BeOfType<RedirectToPageResult>("the hard delete must succeed with pool rows in place");
        await using var read = _db.CreateContext();
        (await read.Users.AnyAsync(u => u.Id == subject)).Should().BeFalse();
        var left = await read.UserOnDutyPools.AsNoTracking().ToListAsync();
        left.Should().ContainSingle("only the row of the user who stays is left");
        left[0].UserId.Should().Be(other);
        left[0].SetByUserId.Should().BeNull("the deleted user no longer stands as the one who set it");
    }
}
