using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Middleware;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Middleware;

/// <summary>
/// P0-08: REST calls made with an API key run as the key's OWNER (the requester), never as the admin who approved it.
///
/// <see cref="ApiAuthenticationMiddleware"/> puts <c>ApiKey.CreatedBy</c> into the <c>UserId</c> claim. Before the fix
/// CreatedBy held the approving reviewer, so every REST write was credited to the approver (BV-14, BV-25). CreatedBy
/// is now the owner, so the claim is right without an identity change. The middleware also refuses keys that were
/// never revealed, and keys whose owner is deactivated (RD-10: deactivation keeps grants, so without this a departed
/// employee's key would keep writing as them); reactivation restores the key.
/// </summary>
public sealed class ApiKeyOwnerIdentityTests : IDisposable
{
    private ApiKeyTestDb _db = null!;

    private async Task<ApiKeyTestDb> DbAsync() => _db = await ApiKeyTestDb.CreateAsync();

    public void Dispose() => _db?.Dispose();

    private static async Task<(int keyId, string apiKey)> RevealedKeyAsync(ApiKeyTestDb db)
    {
        var keyId = await db.CreateApprovedKeyAsync();
        var (apiKey, error) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);
        error.Should().BeNull();
        return (keyId, apiKey!);
    }

    [Fact]
    public async Task TheUserIdClaim_IsTheOwner_NotTheApprover()
    {
        var db = await DbAsync();
        var (_, apiKey) = await RevealedKeyAsync(db);

        var result = await db.AuthenticateAsync(apiKey, "/api/v1/chores", "POST");

        result.Authenticated.Should().BeTrue();
        result.UserIdClaim.Should().Be(ApiKeyTestDb.OwnerId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "REST writes are credited to the requester who owns the key");
    }

    [Fact]
    public async Task AnUnrevealedKey_IsRejectedWith401()
    {
        var db = await DbAsync();
        var (keyId, apiKey) = await RevealedKeyAsync(db);
        // A row whose hash matches a known secret but is marked unrevealed — the state regenerate produces, here
        // with a secret the test holds so the RevealedAt check itself is what decides.
        await db.ExecuteAsync($"UPDATE \"ApiKeys\" SET \"RevealedAt\" = NULL WHERE \"Id\" = {keyId};");

        var result = await db.AuthenticateAsync(apiKey);

        result.StatusCode.Should().Be(401);
        result.Authenticated.Should().BeFalse();
        result.Body.Should().Contain("not been revealed");
    }

    [Fact]
    public async Task ADeactivatedOwner_IsRejectedWith401_AndReactivationRestoresTheKey()
    {
        var db = await DbAsync();
        var (_, apiKey) = await RevealedKeyAsync(db);

        await db.ExecuteAsync($"UPDATE \"Users\" SET \"IsActive\" = 0 WHERE \"Id\" = {ApiKeyTestDb.OwnerId};");
        var whileDeactivated = await db.AuthenticateAsync(apiKey);

        whileDeactivated.StatusCode.Should().Be(401, "RD-10: a deactivated owner's key must not keep writing as them");
        whileDeactivated.Authenticated.Should().BeFalse();
        whileDeactivated.Body.Should().Contain("owner is inactive");

        await db.ExecuteAsync($"UPDATE \"Users\" SET \"IsActive\" = 1 WHERE \"Id\" = {ApiKeyTestDb.OwnerId};");
        var afterReactivation = await db.AuthenticateAsync(apiKey);

        afterReactivation.Authenticated.Should().BeTrue("reactivation restores the key — it was never revoked");
        afterReactivation.UserIdClaim.Should().Be(ApiKeyTestDb.OwnerId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task WhenTheOwnerIsDeleted_TheirKeysAreGone_AndTheKeyIsRejected()
    {
        var db = await DbAsync();
        var (keyId, apiKey) = await RevealedKeyAsync(db);

        var result = await db.DeleteUserViaAdminPageAsync(ApiKeyTestDb.OwnerId);

        result.Should().BeOfType<RedirectToPageResult>("the hard delete must succeed");
        (await db.ReadKeyAsync(keyId)).Should().BeNull("a deleted user's own keys are deleted with them");
        (await db.AuthenticateAsync(apiKey)).StatusCode.Should().Be(401);
    }

    [Fact]
    public async Task RevealAndAdminRegenerate_InEitherOrder_NeverLeaveTheKeyMarkedRevealedOverAnUnseenHash()
    {
        var db = await DbAsync();

        // Reveal, then regenerate: the shown key dies and the key is unrevealed again.
        var first = await db.CreateApprovedKeyAsync();
        var (shown, _) = await db.RevealAsync(first, ApiKeyTestDb.OwnerId);
        (await db.RegenerateAsync(first, ApiKeyTestDb.AdminId, callerIsAdmin: true)).ok.Should().BeTrue();
        (await db.ReadKeyAsync(first))!.RevealedAt.Should().BeNull();
        (await db.AuthenticateAsync(shown)).StatusCode.Should().Be(401);

        // Regenerate, then reveal: the reveal wins and the shown key works.
        var second = await db.CreateApprovedKeyAsync();
        (await db.RegenerateAsync(second, ApiKeyTestDb.AdminId, callerIsAdmin: true)).ok.Should().BeTrue();
        var (shownAfter, error) = await db.RevealAsync(second, ApiKeyTestDb.OwnerId);
        error.Should().BeNull();
        (await db.ReadKeyAsync(second))!.KeyHash.Should().Be(ApiAuthenticationMiddleware.HashApiKey(shownAfter!));
        (await db.AuthenticateAsync(shownAfter)).Authenticated.Should().BeTrue();
    }

    [Fact]
    public async Task ARevealRacingAnAdminRegenerate_LeavesAConsistentState()
    {
        var db = await DbAsync();

        for (var round = 0; round < 15; round++)
        {
            var keyId = await db.CreateApprovedKeyAsync();
            using var start = new Barrier(2);

            var reveal = Task.Run(async () =>
            {
                await using var ctx = db.CreateContext();
                var service = ApiKeyTestDb.NewService(ctx);
                start.SignalAndWait();
                return await service.RevealApiKeyAsync(keyId, ApiKeyTestDb.OwnerId);
            });
            var regenerate = Task.Run(async () =>
            {
                await using var ctx = db.CreateContext();
                var service = ApiKeyTestDb.NewService(ctx);
                start.SignalAndWait();
                return await service.RegenerateApiKeyAsync(keyId, ApiKeyTestDb.AdminId, callerIsAdmin: true);
            });
            var (shown, revealError) = await reveal;
            (await regenerate).ok.Should().BeTrue($"round {round}: the admin rotation always applies");

            var stored = await db.ReadKeyAsync(keyId);
            if (stored!.RevealedAt != null)
            {
                // The reveal ran last: it must have shown exactly the key whose hash is stored.
                revealError.Should().BeNull($"round {round}");
                stored.KeyHash.Should().Be(ApiAuthenticationMiddleware.HashApiKey(shown!),
                    $"round {round}: RevealedAt may only be set over the hash of the key that was shown");
                (await db.AuthenticateAsync(shown)).Authenticated.Should().BeTrue($"round {round}");
            }
            else
            {
                // The regenerate ran last: whatever was shown no longer works, and the owner can reveal again.
                if (shown != null)
                    (await db.AuthenticateAsync(shown)).StatusCode.Should().Be(401, $"round {round}");
                (await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId)).error.Should().BeNull($"round {round}");
            }
        }
    }
}
