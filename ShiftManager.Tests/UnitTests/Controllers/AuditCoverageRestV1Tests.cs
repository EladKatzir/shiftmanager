using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Controllers.Api.V1;
using ShiftManager.Models;
using ShiftManager.Models.Api.Dto;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Controllers;

/// <summary>
/// PT-25b (O9, sweep 8.B "REST v1 writes"): every successful write through /api/v1 (chores, on-duty, swap requests, time off, users,
/// feedback) leaves ONE audit row. The actor is the API key's OWNER (the UserId claim), the row sits under the key's desk, and Details
/// is {"apiKeyId":N} - the key's id, never the key itself. The response of each endpoint is unchanged (same status, same body); a
/// refused or failed call writes no row; no password, e-mail address or free text a caller typed reaches a row.
/// </summary>
public sealed class AuditCoverageRestV1Tests : IDisposable
{
    private const int KeyOwner = 1;
    private const int ApiKeyId = 77;
    private const string ApiKeyDetails = "{\"apiKeyId\":77}";
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);
    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private readonly PageAuditKit _kit = new();

    public AuditCoverageRestV1Tests()
    {
        _kit.AddUser(KeyOwner, "Key Owner", role: UserRole.Manager);
        _kit.AddUser(10, "Dana Levi");
        _kit.AddUser(11, "Eli Katz");
        _kit.Double<IFeatureFlagService>()
            .Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        // the swap tests below pin the swap endpoints' audit rows, so shift swaps are switched ON here (the global hide flag is seeded ON).
        _kit.Double<IFeatureFlagService>()
            .Setup(f => f.IsEnabledAsync(ShiftManager.Data.SeedData.FeatureFlagSeed.Flags.HideShiftSwapRequests, It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
    }

    public void Dispose() => _kit.Dispose();

    private RecordedAudit TheRow(string action, string entityType)
    {
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be(action);
        row.EntityType.Should().Be(entityType);
        row.ActorId.Should().Be(KeyOwner, "the actor of a REST write is the API key's owner");
        row.CompanyId.Should().Be(1, "the row sits under the key's desk");
        row.Details.Should().Be(ApiKeyDetails, "Details names the key by id and carries nothing else");
        return row;
    }

    // ---------------------------------------------------------------- chores

    private ChoresController Chores()
    {
        var busy = new Mock<IBusyService>();
        busy.Setup(b => b.ValidateAsync(It.IsAny<BusyTarget>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>()))
            .ReturnsAsync(new BusyValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        _kit.Use(new ChoreApiService(_kit.Db, NullLogger<ChoreApiService>.Instance, busy.Object));
        return _kit.Controller<ChoresController>(KeyOwner, ApiKeyId);
    }

    private async Task<int> ChoreAsync()
    {
        var chore = new Chore
        {
            CompanyId = 1, MoleculeId = 5, UserId = 10, Date = Day, Title = "Guard", WeightMinutes = 480, CreatedBy = KeyOwner, CreatedAt = DateTime.UtcNow
        };
        _kit.Db.Chores.Add(chore);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return chore.Id;
    }

    [Fact]
    public async Task Chores_Create_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var result = await Chores().CreateChore(new CreateChoreDto { UserId = 10, Date = D(Day), Title = "Secret title", Notes = "secret notes" });

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        created.StatusCode.Should().Be(201);
        created.Value.Should().BeOfType<ChoreDto>().Which.UserId.Should().Be(10);
        var row = TheRow("ChoreCreated", "Chore");
        row.EntityId.Should().Be(((ChoreDto)created.Value!).Id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Created a chore for Dana Levi (10) on {D(Day)} through the API");
        (row.Description + row.Details).Should().NotContain("Secret").And.NotContain("secret");
    }

    [Fact]
    public async Task Chores_Create_ThatIsRefused_WritesNoRow()
    {
        var result = await Chores().CreateChore(new CreateChoreDto { UserId = 999, Date = D(Day), Title = "x" });

        result.Should().BeOfType<BadRequestObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Chores_Update_WritesOneRow()
    {
        var id = await ChoreAsync();

        var result = await Chores().UpdateChore(id, new UpdateChoreDto { Title = "New secret title" });

        result.Should().BeOfType<OkObjectResult>();
        var row = TheRow("ChoreUpdated", "Chore");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Updated the chore of Dana Levi (10) on {D(Day)} through the API");
        row.Description.Should().NotContain("secret");
    }

    [Fact]
    public async Task Chores_Update_OfAMissingChore_WritesNoRow()
    {
        var result = await Chores().UpdateChore(999, new UpdateChoreDto { Title = "x" });

        result.Should().BeOfType<NotFoundObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Chores_Delete_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var id = await ChoreAsync();

        var result = await Chores().DeleteChore(id);

        result.Should().BeOfType<NoContentResult>();
        var row = TheRow("ChoreCanceled", "Chore");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Canceled the chore of Dana Levi (10) on {D(Day)} through the API");
    }

    [Fact]
    public async Task Chores_Delete_OfAMissingChore_WritesNoRow()
    {
        var result = await Chores().DeleteChore(999);

        result.Should().BeOfType<NotFoundObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- on duty

    private OnDutyController OnDuty(bool canManage = true)
    {
        _kit.Double<IOnDutyService>().Setup(s => s.CanManageDutyForUserAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(canManage);
        _kit.Use(new OnDutyApiService(_kit.Db, NullLogger<OnDutyApiService>.Instance, _kit.Double<IOnDutyService>().Object));
        return _kit.Controller<OnDutyController>(KeyOwner, ApiKeyId);
    }

    private async Task<int> DutyAsync()
    {
        var duty = new OnDuty { UserId = 10, Date = Day, Type = OnDutyType.Hakam, CreatedBy = KeyOwner, CreatedAt = DateTime.UtcNow };
        _kit.Db.OnDuties.Add(duty);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return duty.Id;
    }

    [Fact]
    public async Task OnDuty_Create_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var result = await OnDuty().CreateOnDuty(new CreateOnDutyDto { UserId = 10, Date = D(Day), Type = "Hakam", Notes = "private note" });

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        created.StatusCode.Should().Be(201);
        var row = TheRow("OnDutyCreated", "OnDuty");
        row.EntityId.Should().Be(((OnDutyDto)created.Value!).Id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Created on-duty Hakam for Dana Levi (10) on {D(Day)} through the API");
        row.Description.Should().NotContain("private");
    }

    [Fact]
    public async Task OnDuty_Create_OutsideTheKeyOwnersScope_WritesNoRow()
    {
        var result = await OnDuty(canManage: false).CreateOnDuty(new CreateOnDutyDto { UserId = 10, Date = D(Day), Type = "Hakam" });

        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task OnDuty_Update_WritesOneRow()
    {
        var id = await DutyAsync();

        var result = await OnDuty().UpdateOnDuty(id, new UpdateOnDutyDto { Notes = "private note" });

        result.Should().BeOfType<OkObjectResult>();
        var row = TheRow("OnDutyUpdated", "OnDuty");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Updated on-duty Hakam of Dana Levi (10) on {D(Day)} through the API");
    }

    [Fact]
    public async Task OnDuty_Delete_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var id = await DutyAsync();

        var result = await OnDuty().DeleteOnDuty(id);

        result.Should().BeOfType<NoContentResult>();
        var row = TheRow("OnDutyCanceled", "OnDuty");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Canceled on-duty Hakam of Dana Levi (10) on {D(Day)} through the API");
    }

    [Fact]
    public async Task OnDuty_Delete_OutsideTheKeyOwnersScope_WritesNoRow()
    {
        var id = await DutyAsync();

        var result = await OnDuty(canManage: false).DeleteOnDuty(id);

        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);
        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- swap requests

    private SwapRequestsController Swaps(int actor = KeyOwner)
    {
        _kit.Use(new SwapRequestApiService(_kit.Db, NullLogger<SwapRequestApiService>.Instance, _kit.Double<ICompanyLocalizationService>().Object));
        return _kit.Controller<SwapRequestsController>(actor, ApiKeyId);
    }

    private async Task<int> SwapAsync(int fromAssignment, int? toUser = 11, RequestStatus status = RequestStatus.Pending)
    {
        var swap = new SwapRequest { CompanyId = 1, FromAssignmentId = fromAssignment, FromUserId = 10, ToUserId = toUser, Status = status, CreatedAt = DateTime.UtcNow };
        _kit.Db.SwapRequests.Add(swap);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return swap.Id;
    }

    [Fact]
    public async Task Swaps_WhileTheHideFlagIsOn_EveryEndpointAnswers404_AndWritesNothing()
    {
        var (_, slot) = _kit.AddShift(Day, 10);
        var swapId = await SwapAsync(slot);
        _kit.Double<IFeatureFlagService>()
            .Setup(f => f.IsEnabledAsync(ShiftManager.Data.SeedData.FeatureFlagSeed.Flags.HideShiftSwapRequests, It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        var api = Swaps(actor: KeyOwner);

        var results = new IActionResult[]
        {
            await api.ListSwapRequests(),
            await api.GetSwapRequest(swapId),
            await api.CreateSwapRequest(new CreateSwapRequestDto { FromAssignmentId = slot, ToUserId = 11, Reason = "x" }),
            await api.ApproveSwapRequest(swapId),
            await api.DeclineSwapRequest(swapId, new DeclineSwapRequestDto { DeclineReason = "x" }),
            await api.DeleteSwapRequest(swapId)
        };

        results.Should().AllBeOfType<NotFoundObjectResult>("the REST API is behind the same switch as the screens");
        _kit.Audit.Entries.Should().BeEmpty();
        (await _kit.Db.SwapRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == swapId)).Status.Should().Be(RequestStatus.Pending);
    }

    [Fact]
    public async Task Swaps_Create_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var (_, slot) = _kit.AddShift(Day, 10);

        var result = await Swaps(actor: 10).CreateSwapRequest(new CreateSwapRequestDto { FromAssignmentId = slot, ToUserId = 11, Reason = "private reason" });

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        created.StatusCode.Should().Be(201);
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SwapRequestCreated");
        row.EntityType.Should().Be("SwapRequest");
        row.EntityId.Should().Be(((SwapRequestDto)created.Value!).Id);
        row.ActorId.Should().Be(10);
        row.SubjectUserId.Should().Be(10);
        row.Details.Should().Be(ApiKeyDetails);
        row.Description.Should().StartWith("Created swap request: Dana Levi (10) gives ").And.EndWith(" to Eli Katz (11)");
        row.Description.Should().NotContain("private");
    }

    [Fact]
    public async Task Swaps_Create_ThatIsRefused_WritesNoRow()
    {
        var (_, slot) = _kit.AddShift(Day, 11);   // not the caller's shift

        var result = await Swaps(actor: 10).CreateSwapRequest(new CreateSwapRequestDto { FromAssignmentId = slot });

        result.Should().BeOfType<BadRequestObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Swaps_Approve_WritesOneRow_AndOneForEveryAutoDeclinedRequest()
    {
        var (_, slot) = _kit.AddShift(Day, 10);
        var id = await SwapAsync(slot, toUser: null);
        var other = await SwapAsync(slot, toUser: null);   // conflicting pending swap on the same slot: declined by the approval

        var result = await Swaps().ApproveSwapRequest(id);

        result.Should().BeOfType<OkObjectResult>();
        _kit.Audit.Entries.Should().HaveCount(2);
        var approved = _kit.Audit.Entries.Single(e => e.Action == "SwapRequestApproved");
        approved.EntityId.Should().Be(id);
        approved.ActorId.Should().Be(KeyOwner);
        approved.SubjectUserId.Should().Be(10);
        approved.Details.Should().Be(ApiKeyDetails);
        approved.Description.Should().StartWith("Approved swap request: Dana Levi (10) gives up ");
        var declined = _kit.Audit.Entries.Single(e => e.Action == "SwapRequestDeclined");
        declined.EntityId.Should().Be(other);
        declined.Description.Should().Contain("automatically declined");
    }

    [Fact]
    public async Task Swaps_Approve_OfAnAlreadyProcessedRequest_WritesNoRow()
    {
        var (_, slot) = _kit.AddShift(Day, 10);
        var id = await SwapAsync(slot, status: RequestStatus.Declined);

        var result = await Swaps().ApproveSwapRequest(id);

        result.Should().BeOfType<BadRequestObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Swaps_Decline_WritesOneRow_WithoutTheReason()
    {
        var (_, slot) = _kit.AddShift(Day, 10);
        var id = await SwapAsync(slot);

        var result = await Swaps().DeclineSwapRequest(id, new DeclineSwapRequestDto { DeclineReason = "private reason" });

        result.Should().BeOfType<OkObjectResult>();
        var row = TheRow("SwapRequestDeclined", "SwapRequest");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().StartWith("Declined swap request: Dana Levi (10) gives ").And.EndWith(" to Eli Katz (11)");
        row.Description.Should().NotContain("private");
    }

    [Fact]
    public async Task Swaps_Delete_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var (_, slot) = _kit.AddShift(Day, 10);
        var id = await SwapAsync(slot);

        var result = await Swaps(actor: 10).DeleteSwapRequest(id);

        result.Should().BeOfType<NoContentResult>();
        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SwapRequestDeleted");
        row.EntityType.Should().Be("SwapRequest");
        row.EntityId.Should().Be(id);
        row.ActorId.Should().Be(10);
        row.SubjectUserId.Should().Be(10);
        row.Details.Should().Be(ApiKeyDetails);
        row.Description.Should().StartWith("Deleted swap request: Dana Levi (10) gives ").And.EndWith(" to Eli Katz (11)");
    }

    [Fact]
    public async Task Swaps_Delete_OfSomeoneElsesRequest_WritesNoRow()
    {
        var (_, slot) = _kit.AddShift(Day, 10);
        var id = await SwapAsync(slot);

        var result = await Swaps(actor: 11).DeleteSwapRequest(id);

        result.Should().BeOfType<NotFoundObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- time off

    private TimeOffController TimeOff()
    {
        _kit.Use(new TimeOffApiService(_kit.Db, NullLogger<TimeOffApiService>.Instance, _kit.Double<IVacationApprovalService>().Object));
        return _kit.Controller<TimeOffController>(KeyOwner, ApiKeyId);
    }

    private async Task<int> LeaveAsync(RequestStatus status = RequestStatus.Pending)
    {
        var leave = new TimeOffRequest { CompanyId = 1, UserId = 10, StartDate = Day, EndDate = Day.AddDays(2), Type = TimeOffType.Vacation, Status = status, CreatedAt = DateTime.UtcNow };
        _kit.Db.TimeOffRequests.Add(leave);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return leave.Id;
    }

    [Fact]
    public async Task TimeOff_Create_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var result = await TimeOff().CreateTimeOffRequest(new CreateTimeOffRequest { UserId = 10, StartDate = D(Day), EndDate = D(Day.AddDays(2)), Reason = "private reason" });

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        created.StatusCode.Should().Be(201);
        var row = TheRow("TimeOffRequestCreated", "TimeOffRequest");
        row.EntityId.Should().Be(((TimeOffDto)created.Value!).Id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Created Vacation {D(Day)}..{D(Day.AddDays(2))} of Dana Levi (10) through the API");
        row.Description.Should().NotContain("private");
    }

    [Fact]
    public async Task TimeOff_Create_ThatOverlapsAnExistingRequest_WritesNoRow()
    {
        await LeaveAsync();

        var result = await TimeOff().CreateTimeOffRequest(new CreateTimeOffRequest { UserId = 10, StartDate = D(Day), EndDate = D(Day.AddDays(1)) });

        result.Should().BeOfType<ConflictObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task TimeOff_Approve_WritesOneRow()
    {
        var id = await LeaveAsync();

        var result = await TimeOff().ApproveTimeOffRequest(id);

        result.Should().BeOfType<OkObjectResult>();
        var row = TheRow("TimeOffRequestApproved", "TimeOffRequest");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be($"Approved time off {D(Day)}..{D(Day.AddDays(2))} of Dana Levi (10) through the API");
    }

    [Fact]
    public async Task TimeOff_Decline_WritesOneRow_AndAnAlreadyDeclinedOneWritesNone()
    {
        var id = await LeaveAsync();

        var first = await TimeOff().DeclineTimeOffRequest(id);
        var second = await TimeOff().DeclineTimeOffRequest(id);

        first.Should().BeOfType<OkObjectResult>();
        second.Should().BeOfType<BadRequestObjectResult>();
        var row = TheRow("TimeOffRequestDeclined", "TimeOffRequest");
        row.EntityId.Should().Be(id);
        row.Description.Should().Be($"Declined time off {D(Day)}..{D(Day.AddDays(2))} of Dana Levi (10) through the API");
    }

    // ---------------------------------------------------------------- users

    private UsersController Users()
    {
        _kit.Use(new UserApiService(_kit.Db, NullLogger<UserApiService>.Instance, _kit.Double<IGrantService>().Object));
        return _kit.Controller<UsersController>(KeyOwner, ApiKeyId);
    }

    [Fact]
    public async Task Users_Create_WritesOneRow_WithNoPasswordAndNoEmail()
    {
        var result = await Users().CreateUser(new CreateUserRequest
        {
            Email = "new.person@pt25b.test", DisplayName = "Noa Bar", Role = "Employee", Password = "Sentinel-Pwd-9z!"
        });

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        created.StatusCode.Should().Be(201);
        var dto = created.Value.Should().BeOfType<UserDto>().Subject;
        var row = TheRow("UserCreated", "User");
        row.EntityId.Should().Be(dto.Id);
        row.SubjectUserId.Should().Be(dto.Id);
        row.Description.Should().Be($"Created user Noa Bar ({dto.Id}) with role Employee through the API");
        (row.Description + row.Details).ToUpperInvariant().Should().NotContain("SENTINEL-PWD").And.NotContain("NEW.PERSON@");
    }

    [Fact]
    public async Task Users_Create_WithADuplicateEmail_WritesNoRow()
    {
        var result = await Users().CreateUser(new CreateUserRequest { Email = "u10@pt25b.test", DisplayName = "Dup", Role = "Employee" });

        result.Should().BeOfType<ConflictObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Users_Update_WritesOneRow_NamingTheFieldsChanged_NotTheirValues()
    {
        var result = await Users().UpdateUser(10, new UpdateUserRequest { DisplayName = "Dana L.", Role = "Manager", IsActive = false, Phone = "050-1234567" });

        result.Should().BeOfType<OkObjectResult>();
        var row = TheRow("UserUpdated", "User");
        row.EntityId.Should().Be(10);
        row.SubjectUserId.Should().Be(10);
        row.Description.Should().Be("Updated user Dana L. (10) through the API: changed the display name, the role (now Manager), the active state (now inactive), the phone");
        row.Description.Should().NotContain("050-1234567");
    }

    [Fact]
    public async Task Users_Update_OfAMissingUser_WritesNoRow()
    {
        var result = await Users().UpdateUser(999, new UpdateUserRequest { DisplayName = "x" });

        result.Should().BeOfType<NotFoundObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- feedback

    private FeedbackController Feedback()
    {
        _kit.Use(new FeedbackApiService(_kit.Db, NullLogger<FeedbackApiService>.Instance));
        return _kit.Controller<FeedbackController>(KeyOwner, ApiKeyId);
    }

    private async Task<int> FeedbackRowAsync()
    {
        var feedback = new Feedback { CompanyId = 1, SubmittedBy = 10, Type = FeedbackType.Error, Content = "secret content", Status = FeedbackStatus.New, CreatedAt = DateTime.UtcNow };
        _kit.Db.Feedbacks.Add(feedback);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return feedback.Id;
    }

    [Fact]
    public async Task Feedback_Create_WritesOneRow_WithoutTheText()
    {
        var result = await Feedback().CreateFeedback(new CreateFeedbackDto { Type = "Suggestion", Content = "secret content" });

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        created.StatusCode.Should().Be(201);
        var row = TheRow("FeedbackCreated", "Feedback");
        row.EntityId.Should().Be(((FeedbackDto)created.Value!).Id);
        row.SubjectUserId.Should().Be(KeyOwner);
        row.Description.Should().Be("Submitted Suggestion feedback through the API");
        (row.Description + row.Details).Should().NotContain("secret");
    }

    [Fact]
    public async Task Feedback_Create_WithAnInvalidType_WritesNoRow()
    {
        var result = await Feedback().CreateFeedback(new CreateFeedbackDto { Type = "Nonsense", Content = "x" });

        result.Should().BeOfType<BadRequestObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Feedback_UpdateStatus_WritesOneRow()
    {
        var id = await FeedbackRowAsync();

        var result = await Feedback().UpdateFeedbackStatus(id, new UpdateFeedbackStatusDto { Status = "ToWorkOn" });

        result.Should().BeOfType<OkObjectResult>();
        var row = TheRow("FeedbackStatusUpdated", "Feedback");
        row.EntityId.Should().Be(id);
        row.Description.Should().Be($"Marked feedback #{id} as ToWorkOn through the API");
    }

    [Fact]
    public async Task Feedback_Delete_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var id = await FeedbackRowAsync();

        var result = await Feedback().DeleteFeedback(id);

        result.Should().BeOfType<NoContentResult>();
        var row = TheRow("FeedbackDeleted", "Feedback");
        row.EntityId.Should().Be(id);
        row.Description.Should().Be($"Deleted Error feedback #{id} through the API");
        (await _kit.Db.Feedbacks.AnyAsync(f => f.Id == id)).Should().BeFalse();
    }

    [Fact]
    public async Task Feedback_Delete_OfAMissingOne_WritesNoRow()
    {
        var result = await Feedback().DeleteFeedback(999);

        result.Should().BeOfType<NotFoundObjectResult>();
        _kit.Audit.Entries.Should().BeEmpty();
    }
}
