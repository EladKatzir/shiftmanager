using FluentAssertions;
using ShiftManager.Middleware;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-08 (DEF-APIKEY): an API key exists only as a hash, and only the user who requested it ever sees it — once.
///
/// Before the fix, approval returned the plaintext to the APPROVER's page and also stored it in ApiKeys.PlainTextKey
/// "for owner access", where every holder of AdminAccess could read every key of the company. Now approval stores
/// the hash of a random secret that is never shown, and the owner's reveal swaps it for a new secret in one
/// conditional update (<c>WHERE Id AND CreatedBy = owner AND RevealedAt IS NULL AND IsActive</c>).
/// </summary>
public sealed class ApiKeyRevealTests : IDisposable
{
    private ApiKeyTestDb _db = null!;

    private async Task<ApiKeyTestDb> DbAsync() => _db = await ApiKeyTestDb.CreateAsync();

    public void Dispose() => _db?.Dispose();

    [Fact]
    public async Task Approval_StoresNoPlaintext_ReturnsNoKey_AndCreatesAnUnrevealedKeyOwnedByTheRequester()
    {
        var db = await DbAsync();

        var keyId = await db.CreateApprovedKeyAsync();

        var stored = await db.ReadKeyAsync(keyId);
        stored!.PlainTextKey.Should().BeNull("a key must never be stored in plaintext");
        stored.KeyHash.Should().NotBeNullOrEmpty("KeyHash is NOT NULL + UNIQUE: approval stores the hash of a never-shown secret");
        stored.CreatedBy.Should().Be(ApiKeyTestDb.OwnerId, "CreatedBy is the key's owner — the requester, not the approver");
        stored.ApprovedByUserId.Should().Be(ApiKeyTestDb.ApproverId);
        stored.RevealedAt.Should().BeNull("nobody has seen this key yet");
    }

    [Fact]
    public async Task TwoPendingApprovals_Coexist_BecauseEachPlaceholderHashIsUnique()
    {
        var db = await DbAsync();

        var first = await db.CreateApprovedKeyAsync();
        var second = await db.CreateApprovedKeyAsync();

        var a = await db.ReadKeyAsync(first);
        var b = await db.ReadKeyAsync(second);
        a!.KeyHash.Should().NotBe(b!.KeyHash, "a constant placeholder would violate the UNIQUE index on KeyHash");
        a.RevealedAt.Should().BeNull();
        b.RevealedAt.Should().BeNull();
    }

    [Fact]
    public async Task TheOwnersFirstReveal_ReturnsAKeyThatAuthenticates_AndASecondRevealIsRefused()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync();

        var (apiKey, error) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        error.Should().BeNull();
        apiKey.Should().StartWith("sk_");
        var stored = await db.ReadKeyAsync(keyId);
        stored!.KeyHash.Should().Be(ApiAuthenticationMiddleware.HashApiKey(apiKey!), "only the hash of the shown key is stored");
        stored.RevealedAt.Should().NotBeNull();
        stored.PlainTextKey.Should().BeNull();
        (await db.AuthenticateAsync(apiKey)).Authenticated.Should().BeTrue();

        var (again, againError) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        again.Should().BeNull("the key is shown once");
        againError.Should().Be(ApiKeyRevealErrors.AlreadyRevealed);
        (await db.ReadKeyAsync(keyId))!.KeyHash.Should().Be(stored.KeyHash, "a refused reveal must not rotate the working key");
        (await db.AuthenticateAsync(apiKey)).Authenticated.Should().BeTrue();
    }

    [Fact]
    public async Task TwoParallelReveals_ExactlyOneSucceeds_AndTheStoredHashIsTheWinnersKey()
    {
        var db = await DbAsync();

        // Repeated so that both orders of arrival — and genuinely overlapping statements — are exercised.
        for (var round = 0; round < 15; round++)
        {
            var keyId = await db.CreateApprovedKeyAsync();
            using var start = new Barrier(2);

            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                await using var ctx = db.CreateContext();
                var service = ApiKeyTestDb.NewService(ctx);
                start.SignalAndWait();
                return await service.RevealApiKeyAsync(keyId, ApiKeyTestDb.OwnerId);
            })));

            results.Count(r => r.apiKey != null).Should().Be(1, $"round {round}: exactly one parallel reveal may show a key");
            results.Single(r => r.apiKey == null).error.Should().Be(ApiKeyRevealErrors.AlreadyRevealed);
            var winner = results.Single(r => r.apiKey != null).apiKey!;
            (await db.ReadKeyAsync(keyId))!.KeyHash.Should().Be(ApiAuthenticationMiddleware.HashApiKey(winner),
                $"round {round}: the stored hash must belong to the key that was shown");
        }
    }

    [Theory]
    [InlineData(ApiKeyTestDb.ApproverId)]
    [InlineData(ApiKeyTestDb.OtherUserId)]
    [InlineData(ApiKeyTestDb.AdminId)]
    public async Task NobodyButTheOwner_CanReveal_IncludingTheApprover(int callerId)
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync();
        var before = await db.ReadKeyAsync(keyId);

        var (apiKey, error) = await db.RevealAsync(keyId, callerId);

        apiKey.Should().BeNull("admins and approvers never see a key");
        error.Should().Be(ApiKeyRevealErrors.NotOwner);
        var after = await db.ReadKeyAsync(keyId);
        after!.KeyHash.Should().Be(before!.KeyHash);
        after.RevealedAt.Should().BeNull("the owner must still be able to reveal it");
    }

    [Fact]
    public async Task AKeyOfAnotherCompany_IsNotFound_ForTheReveal()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync();

        var (apiKey, error) = await db.WithServiceAsync(
            s => s.RevealApiKeyAsync(keyId, ApiKeyTestDb.OwnerId), tenantCompanyId: ApiKeyTestDb.OtherCompanyId);

        apiKey.Should().BeNull();
        error.Should().Be(ApiKeyRevealErrors.NotFound);
    }

    [Fact]
    public async Task RegenerateByTheOwner_ReturnsNoKey_KillsTheOldKey_AndTheOwnerCanRevealTheNewOneOnce()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync();
        var (oldKey, _) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        var (ok, error) = await db.RegenerateAsync(keyId, ApiKeyTestDb.OwnerId);

        ok.Should().BeTrue();
        error.Should().BeNull();
        var stored = await db.ReadKeyAsync(keyId);
        stored!.RevealedAt.Should().BeNull("a regenerated key is unrevealed until its owner reveals it");
        stored.PlainTextKey.Should().BeNull();
        (await db.AuthenticateAsync(oldKey)).StatusCode.Should().Be(401, "regeneration invalidates the old key at once");

        var (newKey, revealError) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);
        revealError.Should().BeNull();
        newKey.Should().NotBe(oldKey);
        (await db.AuthenticateAsync(newKey)).Authenticated.Should().BeTrue();
        (await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId)).error.Should().Be(ApiKeyRevealErrors.AlreadyRevealed);
    }

    [Fact]
    public async Task RegenerateByAnAdmin_ReturnsNoKey_AndOnlyTheOwnerCanRevealTheNewKey()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync();
        var (oldKey, _) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        var (ok, error) = await db.RegenerateAsync(keyId, ApiKeyTestDb.AdminId, callerIsAdmin: true);

        ok.Should().BeTrue("an admin may rotate any key of the company as a security action");
        error.Should().BeNull();
        (await db.AuthenticateAsync(oldKey)).StatusCode.Should().Be(401);
        (await db.RevealAsync(keyId, ApiKeyTestDb.AdminId)).error.Should().Be(ApiKeyRevealErrors.NotOwner,
            "the admin who rotated the key still never sees it");
        var (newKey, revealError) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);
        revealError.Should().BeNull();
        (await db.AuthenticateAsync(newKey)).Authenticated.Should().BeTrue();
    }

    [Fact]
    public async Task AnExpiredKey_CannotBeRevealed_AndTheRevealIsNotUsedUp()
    {
        // An expired key can never authenticate (ApiKey.IsValid), so revealing it would only use up the reveal and hand
        // out a dead credential. It is refused like a revoked key, and the stored state stays exactly as it was.
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync(expiresAt: DateTime.UtcNow.AddDays(-1));
        var before = await db.ReadKeyAsync(keyId);

        var (apiKey, error) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        apiKey.Should().BeNull();
        error.Should().Be(ApiKeyRevealErrors.Expired);
        var after = await db.ReadKeyAsync(keyId);
        after!.RevealedAt.Should().BeNull("the reveal is not used up");
        after.KeyHash.Should().Be(before!.KeyHash);
    }

    [Fact]
    public async Task AKeyThatExpiresLater_CanBeRevealed()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync(expiresAt: DateTime.UtcNow.AddDays(30));

        var (apiKey, error) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        error.Should().BeNull();
        (await db.AuthenticateAsync(apiKey)).Authenticated.Should().BeTrue("the key is valid until it expires");
    }

    [Fact]
    public async Task ARevokedKey_CannotBeRevealed()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync();
        var (_, revokeError) = await db.WithServiceAsync(s => s.RevokeApiKeyAsync(keyId, ApiKeyTestDb.OwnerId, "done"));
        revokeError.Should().BeNull("the owner may revoke their own key");

        var (apiKey, error) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);

        apiKey.Should().BeNull();
        error.Should().Be(ApiKeyRevealErrors.Inactive);
        (await db.ReadKeyAsync(keyId))!.RevealedAt.Should().BeNull();
    }
}
