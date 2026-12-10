using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Controllers.Api.V1;
using ShiftManager.Models;
using ShiftManager.Models.Api.Dto;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services.Api;

/// <summary>
/// P0-07 (DEF-ODX), inventory item 5: the REST on-duty writers (<c>/api/v1/on-duty</c> POST, PATCH, DELETE) had no
/// actor authorization at all. Each write method of <see cref="OnDutyApiService"/> now takes the acting user and
/// refuses a target outside that actor's scope with the same per-target rule as every other writer
/// (<c>IOnDutyService.CanManageDutyForUserAsync</c>); the controller answers 403. The actor is the API key's owner,
/// read from the <c>UserId</c> claim (P0-08, RD-10). PATCH previously read no actor claim at all: it now requires one
/// (401 without it). Real SQLite + real OnDutyService + GrantService (<see cref="OnDutyScopeWorld"/>).
/// </summary>
public sealed class OnDutyApiServiceScopeTests : IDisposable
{
    private readonly W _w = W.Create();
    private static readonly DateOnly D = new(2027, 1, 12);

    public void Dispose() => _w.Dispose();

    private OnDutyApiService Api() =>
        new(_w.Db, NullLogger<OnDutyApiService>.Instance, _w.NewOnDutyService());

    private static CreateOnDutyDto Create(int userId, int dayOffset = 0) => new()
    {
        UserId = userId,
        Date = D.AddDays(dayOffset).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        Type = "Hakam",
        Notes = "p007"
    };

    private Task<string?> NotesOfAsync(int onDutyId) =>
        _w.Db.OnDuties.AsNoTracking().Where(o => o.Id == onDutyId).Select(o => o.Notes).SingleAsync();

    // =========================================================================================================
    // Service: create / update / delete
    // =========================================================================================================

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, true)]
    [InlineData(W.AreaEditor, W.UserB, true)]
    [InlineData(W.AreaEditor, W.UserC, false)]
    [InlineData(W.Assigner, W.UserB, false)]
    [InlineData(W.Project2Manager, W.UserA, false)] // BV-13d over REST
    [InlineData(W.Trainee, W.UserA, false)]
    [InlineData(W.AreaEditor, W.Deskless, false)]
    [InlineData(W.Admin, W.UserP2, true)]
    public async Task Create_IsScopedToTheTarget(int actor, int target, bool allowed)
    {
        var (dto, error) = await Api().CreateOnDutyAsync(actor, Create(target));

        if (allowed)
        {
            error.Should().BeNull();
            dto!.UserId.Should().Be(target);
            dto.CreatedBy.Should().Be(actor);
        }
        else
        {
            error.Should().Be(OnDutyApiService.ScopeForbiddenError);
            dto.Should().BeNull();
        }
        (await _w.HasActiveDutyAsync(target, D)).Should().Be(allowed);
    }

    [Fact]
    public async Task Create_UnknownUser_StillReportsUserNotFound()
    {
        var (_, error) = await Api().CreateOnDutyAsync(W.AreaEditor, Create(W.DeletedUser));
        error.Should().Be("User not found", "an unknown target is a validation error, not a scope refusal");
    }

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, true)]
    [InlineData(W.AreaEditor, W.UserC, false)]
    [InlineData(W.AreaEditor, W.UserP2, false)]
    [InlineData(W.Assigner, W.UserB, false)]
    [InlineData(W.Admin, W.UserP2, true)]
    public async Task Update_IsScopedToTheDutysPerson(int actor, int dutyOwner, bool allowed)
    {
        var id = await _w.AddLiveDutyAsync(dutyOwner, D);

        var (_, error) = await Api().UpdateOnDutyAsync(actor, id, new UpdateOnDutyDto { Notes = "changed" });

        if (allowed) error.Should().BeNull();
        else error.Should().Be(OnDutyApiService.ScopeForbiddenError);
        (await NotesOfAsync(id)).Should().Be(allowed ? "changed" : null);
    }

    [Fact]
    public async Task Update_UnknownId_IsNotFound_BeforeTheScopeCheck()
    {
        var (_, error) = await Api().UpdateOnDutyAsync(W.Trainee, 424242, new UpdateOnDutyDto { Notes = "x" });
        error.Should().Be("On-duty assignment not found");
    }

    [Theory]
    [InlineData(W.AreaEditor, W.UserA, OnDutyDeleteResult.Deleted)]
    [InlineData(W.AreaEditor, W.UserP2, OnDutyDeleteResult.Forbidden)] // BV-13e over REST
    [InlineData(W.MoleculeManager, W.UserC, OnDutyDeleteResult.Forbidden)]
    [InlineData(W.Trainee, W.UserA, OnDutyDeleteResult.Forbidden)]
    [InlineData(W.Admin, W.UserP2, OnDutyDeleteResult.Deleted)]
    public async Task Delete_IsScopedToTheDutysPerson(int actor, int dutyOwner, OnDutyDeleteResult expected)
    {
        var id = await _w.AddLiveDutyAsync(dutyOwner, D);

        (await Api().DeleteOnDutyAsync(id, actor)).Should().Be(expected);
        (await _w.IsActiveDutyAsync(id)).Should().Be(expected != OnDutyDeleteResult.Deleted);
    }

    [Fact]
    public async Task Delete_OfADeletedUsersDuty_IsAdminAccessOnly()
    {
        var id = await _w.AddLiveDutyAsync(W.DeletedUser, D);

        (await Api().DeleteOnDutyAsync(id, W.ProjectEditor)).Should().Be(OnDutyDeleteResult.Forbidden);
        (await Api().DeleteOnDutyAsync(id, W.Admin)).Should().Be(OnDutyDeleteResult.Deleted);
    }

    [Fact]
    public async Task Delete_UnknownId_IsNotFound()
        => (await Api().DeleteOnDutyAsync(424242, W.Admin)).Should().Be(OnDutyDeleteResult.NotFound);

    // =========================================================================================================
    // Controller: 403 for an out-of-scope target; PATCH reads the actor from the UserId claim
    // =========================================================================================================

    private OnDutyController Controller(int? actorClaim)
    {
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);

        var claims = new List<Claim> { new("CompanyId", W.DeskA.ToString(System.Globalization.CultureInfo.InvariantCulture)) };
        if (actorClaim.HasValue)
            claims.Add(new Claim("UserId", actorClaim.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        return new OnDutyController(Api(), flags.Object, NullLogger<OnDutyController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiKey")) }
            }
        };
    }

    private static int StatusOf(IActionResult r) => r switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => throw new InvalidOperationException(r.GetType().Name)
    };

    [Fact]
    public async Task Post_OutOfScopeTarget_Is403_AndWritesNothing()
    {
        StatusOf(await Controller(W.AreaEditor).CreateOnDuty(Create(W.UserC))).Should().Be(403);
        (await _w.HasActiveDutyAsync(W.UserC, D)).Should().BeFalse();

        StatusOf(await Controller(W.AreaEditor).CreateOnDuty(Create(W.UserA, 1))).Should().Be(201);
    }

    [Fact]
    public async Task Patch_UsesTheActorFromTheUserIdClaim()
    {
        var mine = await _w.AddLiveDutyAsync(W.UserA, D);
        var theirs = await _w.AddLiveDutyAsync(W.UserC, D.AddDays(1));

        StatusOf(await Controller(W.AreaEditor).UpdateOnDuty(mine, new UpdateOnDutyDto { Notes = "ok" })).Should().Be(200);
        StatusOf(await Controller(W.AreaEditor).UpdateOnDuty(theirs, new UpdateOnDutyDto { Notes = "no" })).Should().Be(403);
        (await NotesOfAsync(theirs)).Should().BeNull();

        // Same request, different actor: the outcome follows the claim, not the request.
        StatusOf(await Controller(W.OtherAreaDirector).UpdateOnDuty(theirs, new UpdateOnDutyDto { Notes = "area2" })).Should().Be(200);
    }

    [Fact]
    public async Task Patch_WithoutAUserIdClaim_Is401_AndWritesNothing()
    {
        var id = await _w.AddLiveDutyAsync(W.UserA, D);

        StatusOf(await Controller(null).UpdateOnDuty(id, new UpdateOnDutyDto { Notes = "anon" })).Should().Be(401);
        (await NotesOfAsync(id)).Should().BeNull();
    }

    [Fact]
    public async Task Delete_OutOfScopeTarget_Is403_UnknownIs404_InScopeIs204()
    {
        var p2 = await _w.AddLiveDutyAsync(W.UserP2, D);
        var mine = await _w.AddLiveDutyAsync(W.UserA, D.AddDays(1));

        StatusOf(await Controller(W.AreaEditor).DeleteOnDuty(p2)).Should().Be(403);
        (await _w.IsActiveDutyAsync(p2)).Should().BeTrue();
        StatusOf(await Controller(W.AreaEditor).DeleteOnDuty(424242)).Should().Be(404);
        StatusOf(await Controller(W.AreaEditor).DeleteOnDuty(mine)).Should().Be(204);
    }
}
