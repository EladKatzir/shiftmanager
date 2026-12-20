using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Api.Dto;
using ShiftManager.Services;
using ShiftManager.Services.Api;

namespace ShiftManager.Controllers.Api.V1;

/// <summary>
/// API controller for swap request management.
/// All endpoints require API key authentication via X-API-Key header.
/// </summary>
[Authorize]
[ApiController]
[Route("api/v1/swap-requests")]
[Produces("application/json")]
public partial class SwapRequestsController : ControllerBase
{
    private readonly SwapRequestApiService _swapRequestService;
    private readonly IFeatureFlagService _featureFlagService;
    private readonly ILogger<SwapRequestsController> _logger;
    private readonly IAuditLogService? _auditLogService;

    public SwapRequestsController(
        SwapRequestApiService swapRequestService,
        IFeatureFlagService featureFlagService,
        ILogger<SwapRequestsController> logger,
        IAuditLogService? auditLogService = null)
    {
        _auditLogService = auditLogService;
        _swapRequestService = swapRequestService;
        _featureFlagService = featureFlagService;
        _logger = logger;
    }

    /// <summary>PT-25b: a swap request in one phrase for an audit row, in the words the app's own rows use: "{giver} gives {shift} to
    /// {taker}", or "{giver} gives up {shift}" when nobody takes it. The reason and decline reason a caller typed stay out.</summary>
    private static string SwapText(SwapRequestDto swap)
    {
        var giver = AuditText.Person(swap.FromUserId, swap.FromUser?.DisplayName);
        var instance = swap.FromAssignment?.ShiftInstance;
        var shift = instance is null
            ? "a shift that no longer exists"
            : AuditText.Instance(instance.Id, instance.ShiftType?.Name, DateOnly.TryParse(instance.WorkDate, out var date) ? date : null);
        return swap.ToUserId is int taker
            ? $"{giver} gives {shift} to {AuditText.Person(taker, swap.ToUser?.DisplayName)}"
            : $"{giver} gives up {shift}";
    }

    /// <summary>
    /// Lists swap requests with pagination and filtering.
    /// Requires scope: swaps:read
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PaginatedResponse<SwapRequestDto>), 200)]
    [ProducesResponseType(typeof(ApiErrorResponse), 401)]
    [ProducesResponseType(typeof(ApiErrorResponse), 403)]
    [ProducesResponseType(typeof(ApiErrorResponse), 429)]
    public async Task<IActionResult> ListSwapRequests(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] int? userId = null,
        [FromQuery] string? status = null,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null,
        [FromQuery] bool includeRelated = false)
    {
        try
        {
            // Check feature flag
            if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService) || !await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.ApiSwapRequestsList))
            {
                LogApiEndpointNotEnabled(_logger, nameof(ListSwapRequests), HttpContext.Request.Path);
                return NotFound(ApiErrorResponse.Create("ENDPOINT_DISABLED", "This API endpoint is not enabled"));
            }

            // Get CompanyId from claims
            var companyIdClaim = User.FindFirst("CompanyId")?.Value;
            if (companyIdClaim == null || !int.TryParse(companyIdClaim, out var companyId))
            {
                LogApiUnauthorized(_logger, nameof(ListSwapRequests), HttpContext.Request.Path, companyIdClaim != null);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            // Parse date filters
            DateOnly? startDateParsed = null;
            DateOnly? endDateParsed = null;

            if (!string.IsNullOrEmpty(startDate))
            {
                if (!DateOnly.TryParse(startDate, out var parsed))
                {
                    LogInvalidStartDate(_logger, nameof(ListSwapRequests), companyId, startDate);
                    return BadRequest(ApiErrorResponse.BadRequest("Invalid startDate format. Use yyyy-MM-dd"));
                }
                startDateParsed = parsed;
            }

            if (!string.IsNullOrEmpty(endDate))
            {
                if (!DateOnly.TryParse(endDate, out var parsed))
                {
                    LogInvalidEndDate(_logger, nameof(ListSwapRequests), companyId, endDate);
                    return BadRequest(ApiErrorResponse.BadRequest("Invalid endDate format. Use yyyy-MM-dd"));
                }
                endDateParsed = parsed;
            }

            var (requests, totalCount) = await _swapRequestService.ListSwapRequestsAsync(
                companyId, page, pageSize, userId, status, startDateParsed, endDateParsed, includeRelated);

            var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
            var response = new PaginatedResponse<SwapRequestDto>
            {
                Data = requests,
                Pagination = new PaginationInfo
                {
                    Page = page,
                    PageSize = pageSize,
                    TotalCount = totalCount,
                    TotalPages = totalPages
                }
            };

            return Ok(response);
        }
        catch (DbUpdateException ex)
        {
            LogDbErrorNoRequestId(_logger, ex, nameof(ListSwapRequests), User.FindFirst("CompanyId")?.Value, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An error occurred while processing your request"));
        }
        catch (Exception ex)
        {
            LogUnexpectedErrorNoRequestId(_logger, ex, nameof(ListSwapRequests), User.FindFirst("CompanyId")?.Value, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An unexpected error occurred"));
        }
    }

    /// <summary>
    /// Gets a single swap request by ID.
    /// Requires scope: swaps:read
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(SwapRequestDto), 200)]
    [ProducesResponseType(typeof(ApiErrorResponse), 401)]
    [ProducesResponseType(typeof(ApiErrorResponse), 403)]
    [ProducesResponseType(typeof(ApiErrorResponse), 404)]
    [ProducesResponseType(typeof(ApiErrorResponse), 429)]
    public async Task<IActionResult> GetSwapRequest(int id, [FromQuery] bool includeRelated = true)
    {
        try
        {
            // Check feature flag
            if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService) || !await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.ApiSwapRequestsGet))
            {
                LogApiEndpointNotEnabled(_logger, nameof(GetSwapRequest), HttpContext.Request.Path);
                return NotFound(ApiErrorResponse.Create("ENDPOINT_DISABLED", "This API endpoint is not enabled"));
            }

            // Get CompanyId from claims
            var companyIdClaim = User.FindFirst("CompanyId")?.Value;
            if (companyIdClaim == null || !int.TryParse(companyIdClaim, out var companyId))
            {
                LogApiUnauthorized(_logger, nameof(GetSwapRequest), HttpContext.Request.Path, companyIdClaim != null);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            var request = await _swapRequestService.GetSwapRequestAsync(companyId, id, includeRelated);

            if (request == null)
            {
                LogSwapRequestNotFound(_logger, nameof(GetSwapRequest), companyId, id);
                return NotFound(ApiErrorResponse.NotFound("SwapRequest", id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            return Ok(request);
        }
        catch (DbUpdateException ex)
        {
            LogDbErrorWithRequestId(_logger, ex, nameof(GetSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An error occurred while processing your request"));
        }
        catch (Exception ex)
        {
            LogUnexpectedErrorWithRequestId(_logger, ex, nameof(GetSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An unexpected error occurred"));
        }
    }

    /// <summary>
    /// Creates a new swap request.
    /// Requires scope: swaps:write
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(SwapRequestDto), 201)]
    [ProducesResponseType(typeof(ApiErrorResponse), 400)]
    [ProducesResponseType(typeof(ApiErrorResponse), 401)]
    [ProducesResponseType(typeof(ApiErrorResponse), 403)]
    [ProducesResponseType(typeof(ApiErrorResponse), 429)]
    public async Task<IActionResult> CreateSwapRequest([FromBody] CreateSwapRequestDto request)
    {
        try
        {
            // Check feature flag
            if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService) || !await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.ApiSwapRequestsCreate))
            {
                LogApiEndpointNotEnabled(_logger, nameof(CreateSwapRequest), HttpContext.Request.Path);
                return NotFound(ApiErrorResponse.Create("ENDPOINT_DISABLED", "This API endpoint is not enabled"));
            }

            // Get CompanyId from claims
            var companyIdClaim = User.FindFirst("CompanyId")?.Value;
            if (companyIdClaim == null || !int.TryParse(companyIdClaim, out var companyId))
            {
                LogApiUnauthorized(_logger, nameof(CreateSwapRequest), HttpContext.Request.Path, companyIdClaim != null);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            // Get UserId from claims (the user making the request)
            var userIdClaim = User.FindFirst("UserId")?.Value;
            if (userIdClaim == null || !int.TryParse(userIdClaim, out var fromUserId))
            {
                LogApiUserIdClaimMissing(_logger, nameof(CreateSwapRequest), companyId);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            // Validate request
            if (request.FromAssignmentId <= 0)
            {
                LogValidationFromAssignmentRequired(_logger, nameof(CreateSwapRequest), companyId, fromUserId);
                return BadRequest(ApiErrorResponse.BadRequest("FromAssignmentId is required"));
            }

            var (swapRequest, error) = await _swapRequestService.CreateSwapRequestAsync(
                companyId, fromUserId, request);

            if (error != null)
            {
                LogValidationCreateError(_logger, nameof(CreateSwapRequest), companyId, fromUserId, error);
                return BadRequest(ApiErrorResponse.BadRequest(error));
            }

            LogSwapRequestCreated(_logger, nameof(CreateSwapRequest), companyId, fromUserId, swapRequest!.Id);

            // PT-25b: the key owner's row (the reason a caller typed stays out of it).
            await _auditLogService.TryLogApiKeyActionAsync(User, "SwapRequestCreated", "SwapRequest", swapRequest.Id,
                $"Created swap request: {SwapText(swapRequest)}", swapRequest.FromUserId);

            return CreatedAtAction(nameof(GetSwapRequest), new { id = swapRequest!.Id }, swapRequest);
        }
        catch (DbUpdateException ex)
        {
            LogDbErrorNoRequestId(_logger, ex, nameof(CreateSwapRequest), User.FindFirst("CompanyId")?.Value, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An error occurred while processing your request"));
        }
        catch (Exception ex)
        {
            LogUnexpectedErrorNoRequestId(_logger, ex, nameof(CreateSwapRequest), User.FindFirst("CompanyId")?.Value, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An unexpected error occurred"));
        }
    }

    /// <summary>
    /// Approves a swap request (admin operation).
    /// Requires scope: swaps:approve
    /// </summary>
    [HttpPost("{id}/approve")]
    [ProducesResponseType(typeof(SwapRequestDto), 200)]
    [ProducesResponseType(typeof(ApiErrorResponse), 400)]
    [ProducesResponseType(typeof(ApiErrorResponse), 401)]
    [ProducesResponseType(typeof(ApiErrorResponse), 403)]
    [ProducesResponseType(typeof(ApiErrorResponse), 404)]
    [ProducesResponseType(typeof(ApiErrorResponse), 429)]
    public async Task<IActionResult> ApproveSwapRequest(int id)
    {
        try
        {
            // Check feature flag
            if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService) || !await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.ApiSwapRequestsApprove))
            {
                LogApiEndpointNotEnabled(_logger, nameof(ApproveSwapRequest), HttpContext.Request.Path);
                return NotFound(ApiErrorResponse.Create("ENDPOINT_DISABLED", "This API endpoint is not enabled"));
            }

            // Get CompanyId from claims
            var companyIdClaim = User.FindFirst("CompanyId")?.Value;
            if (companyIdClaim == null || !int.TryParse(companyIdClaim, out var companyId))
            {
                LogApiUnauthorized(_logger, nameof(ApproveSwapRequest), HttpContext.Request.Path, companyIdClaim != null);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            // Get UserId from claims (the reviewer)
            var userIdClaim = User.FindFirst("UserId")?.Value;
            if (userIdClaim == null || !int.TryParse(userIdClaim, out var reviewerId))
            {
                LogApiUserIdClaimMissing(_logger, nameof(ApproveSwapRequest), companyId);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            var autoDeclined = new List<int>();
            var (swapRequest, error) = await _swapRequestService.ApproveSwapRequestAsync(companyId, id, reviewerId, autoDeclined);

            if (error != null)
            {
                if (error.Contains("not found"))
                {
                    LogSwapRequestNotFoundForApproval(_logger, nameof(ApproveSwapRequest), companyId, id);
                    return NotFound(ApiErrorResponse.Create("NOT_FOUND", error));
                }
                LogValidationApproveError(_logger, nameof(ApproveSwapRequest), companyId, id, error);
                return BadRequest(ApiErrorResponse.BadRequest(error));
            }

            LogSwapRequestApproved(_logger, nameof(ApproveSwapRequest), companyId, id, reviewerId);

            await _auditLogService.TryLogApiKeyActionAsync(User, "SwapRequestApproved", "SwapRequest", id,
                $"Approved swap request: {SwapText(swapRequest!)}", swapRequest!.FromUserId);

            // The approval declined every other pending request on the same shifts: each of them is a decision too.
            foreach (var otherId in autoDeclined)
            {
                var other = await _swapRequestService.GetSwapRequestAsync(companyId, otherId);
                if (other is not null)
                {
                    await _auditLogService.TryLogApiKeyActionAsync(User, "SwapRequestDeclined", "SwapRequest", otherId,
                        $"Declined swap request: {SwapText(other)} (automatically declined: a conflicting swap was approved)", other.FromUserId);
                }
            }

            return Ok(swapRequest);
        }
        catch (DbUpdateException ex)
        {
            LogDbErrorWithRequestId(_logger, ex, nameof(ApproveSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An error occurred while processing your request"));
        }
        catch (Exception ex)
        {
            LogUnexpectedErrorWithRequestId(_logger, ex, nameof(ApproveSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An unexpected error occurred"));
        }
    }

    /// <summary>
    /// Declines a swap request (admin operation).
    /// Requires scope: swaps:approve
    /// </summary>
    [HttpPost("{id}/decline")]
    [ProducesResponseType(typeof(SwapRequestDto), 200)]
    [ProducesResponseType(typeof(ApiErrorResponse), 400)]
    [ProducesResponseType(typeof(ApiErrorResponse), 401)]
    [ProducesResponseType(typeof(ApiErrorResponse), 403)]
    [ProducesResponseType(typeof(ApiErrorResponse), 404)]
    [ProducesResponseType(typeof(ApiErrorResponse), 429)]
    public async Task<IActionResult> DeclineSwapRequest(int id, [FromBody] DeclineSwapRequestDto request)
    {
        try
        {
            // Check feature flag
            if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService) || !await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.ApiSwapRequestsDecline))
            {
                LogApiEndpointNotEnabled(_logger, nameof(DeclineSwapRequest), HttpContext.Request.Path);
                return NotFound(ApiErrorResponse.Create("ENDPOINT_DISABLED", "This API endpoint is not enabled"));
            }

            // Get CompanyId from claims
            var companyIdClaim = User.FindFirst("CompanyId")?.Value;
            if (companyIdClaim == null || !int.TryParse(companyIdClaim, out var companyId))
            {
                LogApiUnauthorized(_logger, nameof(DeclineSwapRequest), HttpContext.Request.Path, companyIdClaim != null);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            // Get UserId from claims (the reviewer)
            var userIdClaim = User.FindFirst("UserId")?.Value;
            if (userIdClaim == null || !int.TryParse(userIdClaim, out var reviewerId))
            {
                LogApiUserIdClaimMissing(_logger, nameof(DeclineSwapRequest), companyId);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            var (swapRequest, error) = await _swapRequestService.DeclineSwapRequestAsync(
                companyId, id, reviewerId, request.DeclineReason);

            if (error != null)
            {
                if (error.Contains("not found"))
                {
                    LogSwapRequestNotFoundForDecline(_logger, nameof(DeclineSwapRequest), companyId, id);
                    return NotFound(ApiErrorResponse.Create("NOT_FOUND", error));
                }
                LogValidationDeclineError(_logger, nameof(DeclineSwapRequest), companyId, id, error);
                return BadRequest(ApiErrorResponse.BadRequest(error));
            }

            LogSwapRequestDeclined(_logger, nameof(DeclineSwapRequest), companyId, id, reviewerId);

            await _auditLogService.TryLogApiKeyActionAsync(User, "SwapRequestDeclined", "SwapRequest", id,
                $"Declined swap request: {SwapText(swapRequest!)}", swapRequest!.FromUserId);

            return Ok(swapRequest);
        }
        catch (DbUpdateException ex)
        {
            LogDbErrorWithRequestId(_logger, ex, nameof(DeclineSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An error occurred while processing your request"));
        }
        catch (Exception ex)
        {
            LogUnexpectedErrorWithRequestId(_logger, ex, nameof(DeclineSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An unexpected error occurred"));
        }
    }

    /// <summary>
    /// Deletes (cancels) a swap request. Only the requester can cancel their own pending request.
    /// Requires scope: swaps:write
    /// </summary>
    [HttpDelete("{id}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(typeof(ApiErrorResponse), 400)]
    [ProducesResponseType(typeof(ApiErrorResponse), 401)]
    [ProducesResponseType(typeof(ApiErrorResponse), 403)]
    [ProducesResponseType(typeof(ApiErrorResponse), 404)]
    [ProducesResponseType(typeof(ApiErrorResponse), 429)]
    public async Task<IActionResult> DeleteSwapRequest(int id)
    {
        try
        {
            // Check feature flag
            if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService) || !await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.ApiSwapRequestsDelete))
            {
                LogApiEndpointNotEnabled(_logger, nameof(DeleteSwapRequest), HttpContext.Request.Path);
                return NotFound(ApiErrorResponse.Create("ENDPOINT_DISABLED", "This API endpoint is not enabled"));
            }

            // Get CompanyId from claims
            var companyIdClaim = User.FindFirst("CompanyId")?.Value;
            if (companyIdClaim == null || !int.TryParse(companyIdClaim, out var companyId))
            {
                LogApiUnauthorized(_logger, nameof(DeleteSwapRequest), HttpContext.Request.Path, companyIdClaim != null);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            // Get UserId from claims
            var userIdClaim = User.FindFirst("UserId")?.Value;
            if (userIdClaim == null || !int.TryParse(userIdClaim, out var userId))
            {
                LogApiUserIdClaimMissing(_logger, nameof(DeleteSwapRequest), companyId);
                return Unauthorized(ApiErrorResponse.Unauthorized("Invalid authentication"));
            }

            // PT-25b: read the request first - the audit row names who gave which shift to whom.
            var before = await _swapRequestService.GetSwapRequestAsync(companyId, id);
            var success = await _swapRequestService.DeleteSwapRequestAsync(companyId, id, userId);

            if (!success)
            {
                LogSwapRequestDeletionFailed(_logger, nameof(DeleteSwapRequest), companyId, id, userId);
                return NotFound(ApiErrorResponse.Create("SWAP_REQUEST_NOT_FOUND", "Swap request not found or cannot be deleted (may not be yours or already processed)"));
            }

            LogSwapRequestDeleted(_logger, nameof(DeleteSwapRequest), companyId, id, userId);

            await _auditLogService.TryLogApiKeyActionAsync(User, "SwapRequestDeleted", "SwapRequest", id,
                before is null ? "Deleted a swap request" : $"Deleted swap request: {SwapText(before)}", before?.FromUserId);

            return NoContent();
        }
        catch (DbUpdateException ex)
        {
            LogDbErrorWithRequestId(_logger, ex, nameof(DeleteSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An error occurred while processing your request"));
        }
        catch (Exception ex)
        {
            LogUnexpectedErrorWithRequestId(_logger, ex, nameof(DeleteSwapRequest), User.FindFirst("CompanyId")?.Value, id, HttpContext.Request.Path);
            return StatusCode(500, ApiErrorResponse.ServerError("An unexpected error occurred"));
        }
    }
}
