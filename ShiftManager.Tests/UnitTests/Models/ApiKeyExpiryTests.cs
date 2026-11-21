using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models.Api;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Models;

/// <summary>
/// The one API-key expiry rule (<see cref="ApiKey.IsExpiredAt"/>), which the API middleware, the reveal refusal and
/// /My/ApiKeys all decide through: a key is expired once its expiry is earlier than now; no expiry never expires.
///
/// The boundary is pinned with explicit instants (the rule takes <c>now</c> as a parameter). The reveal's conditional
/// UPDATE spells the same comparison as SQL and reads the real clock, so its agreement with the rule is pinned at a
/// clear margin (a day either side) against a real SQLite database.
/// </summary>
public sealed class ApiKeyExpiryTests
{
    private static readonly DateTime Now = new(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null, false)]   // no expiry: never expires
    [InlineData(-1L, true)]     // one tick before now: expired
    [InlineData(0L, false)]     // exactly now: still valid (expired means EARLIER than now)
    [InlineData(1L, false)]     // one tick after now: valid
    public void AKeyIsExpiredOnlyWhenItsExpiryIsEarlierThanNow(long? expiryOffsetTicks, bool expected)
    {
        DateTime? expiresAt = expiryOffsetTicks.HasValue ? Now.AddTicks(expiryOffsetTicks.Value) : null;

        ApiKey.IsExpiredAt(expiresAt, Now).Should().Be(expected);
        new ApiKey { ExpiresAt = expiresAt }.IsExpired(Now).Should().Be(expected, "the instance method is the same rule");
    }

    [Theory]
    [InlineData(true, null, true)]      // active, never expires
    [InlineData(true, 1, true)]         // active, expires tomorrow
    [InlineData(true, -1, false)]       // active but expired yesterday
    [InlineData(false, null, false)]    // revoked
    [InlineData(false, 1, false)]       // revoked, not yet expired
    public void IsValid_IsActiveAndNotExpired(bool isActive, int? expiresInDays, bool expected)
    {
        var key = new ApiKey
        {
            IsActive = isActive,
            ExpiresAt = expiresInDays.HasValue ? DateTime.UtcNow.AddDays(expiresInDays.Value) : null,
        };

        key.IsValid().Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]  // never expires
    [InlineData(-1)]    // expired yesterday
    [InlineData(1)]     // expires tomorrow
    public async Task TheRevealRefusalAgreesWithTheRule_ForAStoredKey(int? expiresInDays)
    {
        using var db = await ApiKeyTestDb.CreateAsync();
        var keyId = await db.CreateApprovedKeyAsync(
            expiresAt: expiresInDays.HasValue ? DateTime.UtcNow.AddDays(expiresInDays.Value) : null);

        ApiKey stored;
        await using (var ctx = db.CreateContext())
            stored = await ctx.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == keyId);
        var ruleSaysExpired = stored.IsExpired(DateTime.UtcNow);

        var (apiKey, error) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        (error == ApiKeyRevealErrors.Expired).Should().Be(ruleSaysExpired,
            "the SQL condition in the reveal and ApiKey.IsExpired are one rule");
        (apiKey == null).Should().Be(ruleSaysExpired, "an expired key is refused, any other unrevealed key is revealed");
    }
}
