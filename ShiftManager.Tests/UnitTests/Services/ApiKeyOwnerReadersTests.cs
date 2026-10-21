using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-08: the code that removes "a user's API keys" keys on <c>ApiKey.CreatedBy</c> — company transfer
/// (UserCompanyTransferService) and the hard delete on /Admin/Users. Before the fix CreatedBy held the APPROVER, so
/// moving or deleting an approving admin deleted the integrations of everyone they had ever approved, while the
/// requester's own keys survived both. CreatedBy is now the owner, so the same code acts on the user's OWN keys, and
/// the approver link (ApprovedByUserId, ON DELETE SET NULL) never blocks or cascades.
/// </summary>
public sealed class ApiKeyOwnerReadersTests : IDisposable
{
    private ApiKeyTestDb _db = null!;

    private async Task<ApiKeyTestDb> DbAsync() => _db = await ApiKeyTestDb.CreateAsync();

    public void Dispose() => _db?.Dispose();

    [Fact]
    public async Task CompanyTransfer_DeletesTheMoversOwnedKeys_NotTheKeysTheyApproved()
    {
        var db = await DbAsync();
        var ownersKey = await db.CreateApprovedKeyAsync(ApiKeyTestDb.OwnerId, ApiKeyTestDb.ApproverId);
        var approversOwnKey = await db.CreateApprovedKeyAsync(ApiKeyTestDb.ApproverId, ApiKeyTestDb.AdminId);

        var moveApprover = await db.MoveUserAsync(ApiKeyTestDb.ApproverId, ApiKeyTestDb.OtherCompanyId);

        moveApprover.Success.Should().BeTrue($"the move must succeed (error: {moveApprover.ErrorKey})");
        (await db.ReadKeyAsync(approversOwnKey)).Should().BeNull("the mover's own key is a credential for the old company");
        var survivor = await db.ReadKeyAsync(ownersKey);
        survivor.Should().NotBeNull("a key the mover only APPROVED belongs to its owner and stays");
        survivor!.CreatedBy.Should().Be(ApiKeyTestDb.OwnerId);

        var moveOwner = await db.MoveUserAsync(ApiKeyTestDb.OwnerId, ApiKeyTestDb.OtherCompanyId);

        moveOwner.Success.Should().BeTrue($"the move must succeed (error: {moveOwner.ErrorKey})");
        (await db.ReadKeyAsync(ownersKey)).Should().BeNull("moving the owner revokes their own key");
    }

    [Fact]
    public async Task UserHardDelete_RemovesTheUsersOwnKeys()
    {
        var db = await DbAsync();
        var ownersKey = await db.CreateApprovedKeyAsync(ApiKeyTestDb.OwnerId, ApiKeyTestDb.ApproverId);
        var colleaguesKey = await db.CreateApprovedKeyAsync(ApiKeyTestDb.OtherUserId, ApiKeyTestDb.ApproverId);

        var result = await db.DeleteUserViaAdminPageAsync(ApiKeyTestDb.OwnerId);

        result.Should().BeOfType<RedirectToPageResult>();
        (await db.ReadKeyAsync(ownersKey)).Should().BeNull();
        (await db.ReadKeyAsync(colleaguesKey)).Should().NotBeNull("only the deleted user's own keys go");
        await using var ctx = db.CreateContext();
        (await ctx.ApiKeyRequests.AnyAsync(r => r.RequestedBy == ApiKeyTestDb.OwnerId)).Should().BeFalse();
    }

    [Fact]
    public async Task DeletingTheApprover_Succeeds_AndTheOwnersKeySurvivesWithItsApproverLinkNulled()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync(ApiKeyTestDb.OwnerId, ApiKeyTestDb.ApproverId);
        var (apiKey, revealError) = await db.RevealAsync(keyId, ApiKeyTestDb.OwnerId);
        revealError.Should().BeNull();

        var result = await db.DeleteUserViaAdminPageAsync(ApiKeyTestDb.ApproverId);

        result.Should().BeOfType<RedirectToPageResult>("deleting an approving admin must not be blocked by the keys they approved");
        await using (var ctx = db.CreateContext())
        {
            (await ctx.Users.AnyAsync(u => u.Id == ApiKeyTestDb.ApproverId)).Should().BeFalse("the approver is deleted");
        }
        var stored = await db.ReadKeyAsync(keyId);
        stored.Should().NotBeNull("the owner's key survives its approver");
        stored!.ApprovedByUserId.Should().BeNull("ON DELETE SET NULL");
        stored.CreatedBy.Should().Be(ApiKeyTestDb.OwnerId);
        (await db.AuthenticateAsync(apiKey)).Authenticated.Should().BeTrue("the integration keeps working");
    }
}
