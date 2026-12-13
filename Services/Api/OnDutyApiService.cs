using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Api.Dto;
using ShiftManager.Models.Support;

namespace ShiftManager.Services.Api;

/// <summary>Outcome of <see cref="OnDutyApiService.DeleteOnDutyAsync"/> (P0-07: a scope refusal is distinct from not-found).</summary>
public enum OnDutyDeleteResult
{
    Deleted,
    /// <summary>No such row, or it is already canceled.</summary>
    NotFound,
    /// <summary>The actor may not manage the duty's person (per-target rule) → 403.</summary>
    Forbidden
}

/// <summary>
/// API service for OnDuty operations.
/// Handles all on-duty CRUD operations for the API layer.
/// NOTE: OnDuty assignments are global (not company-scoped).
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — OnDuty is cross-company by design;
// queries scoped by explicit date/areaId/userId parameters; called only from authorized API endpoints
public class OnDutyApiService
{
    private readonly AppDbContext _context;
    private readonly ILogger<OnDutyApiService> _logger;
    private readonly IOnDutyService _onDutyService;
    private readonly IOnCallBroadcaster? _onCallBroadcaster;

    /// <summary>
    /// P0-07 (DEF-ODX): the error string a write method returns when the target is outside the actor's scope.
    /// The controller maps it to 403.
    /// </summary>
    public const string ScopeForbiddenError = "You do not have permission to manage on-duty assignments for this user";

    public OnDutyApiService(AppDbContext context, ILogger<OnDutyApiService> logger, IOnDutyService onDutyService,
        IOnCallBroadcaster? onCallBroadcaster = null)
    {
        _context = context;
        _logger = logger;
        _onDutyService = onDutyService;
        _onCallBroadcaster = onCallBroadcaster;
    }

    /// <summary>
    /// Lists on-duty assignments with pagination and filtering.
    /// NOTE: On-duty is global, so results are not filtered by company.
    /// </summary>
    public async Task<(List<OnDutyDto> OnDuties, int TotalCount)> ListOnDutiesAsync(
        int page = 1,
        int pageSize = 50,
        int? userId = null,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        string? type = null,
        bool includeRelated = false,
        bool includeCanceled = false)
    {
        // Validate pagination
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 50;
        if (pageSize > 100) pageSize = 100;

        // On-duty is global, use IgnoreQueryFilters to bypass company filtering
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; re-filtered by userId/date/type/canceled parameters
        var query = _context.OnDuties.IgnoreQueryFilters().AsQueryable();

        // Filter by canceled status
        if (!includeCanceled)
        {
            query = query.Where(od => od.CanceledAt == null);
        }

        // Filter by user
        if (userId.HasValue)
        {
            query = query.Where(od => od.UserId == userId.Value);
        }

        // Filter by date range
        if (startDate.HasValue)
        {
            query = query.Where(od => od.Date >= startDate.Value);
        }

        if (endDate.HasValue)
        {
            query = query.Where(od => od.Date <= endDate.Value);
        }

        // Filter by type
        if (!string.IsNullOrEmpty(type) && Enum.TryParse<OnDutyType>(type, true, out var typeEnum))
        {
            query = query.Where(od => od.Type == typeEnum);
        }

        // Get total count
        var totalCount = await query.CountAsync();

        // Apply pagination
        var onDuties = await query
            .OrderBy(od => od.Date)
            .ThenBy(od => od.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        // Map to DTOs
        var dtos = new List<OnDutyDto>();
        foreach (var onDuty in onDuties)
        {
            var dto = await MapToDto(onDuty, includeRelated);
            dtos.Add(dto);
        }

        return (dtos, totalCount);
    }

    /// <summary>
    /// Gets a single on-duty assignment by ID.
    /// NOTE: On-duty is global, so no company filtering.
    /// </summary>
    public async Task<OnDutyDto?> GetOnDutyAsync(int onDutyId, bool includeRelated = true)
    {
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by specific onDutyId
        var onDuty = await _context.OnDuties
            .IgnoreQueryFilters()
            .Where(od => od.Id == onDutyId)
            .FirstOrDefaultAsync();

        if (onDuty == null)
        {
            return null;
        }

        return await MapToDto(onDuty, includeRelated);
    }

    /// <summary>
    /// Creates a new on-duty assignment. <paramref name="actorUserId"/> is the acting user (the API key's owner,
    /// from the <c>UserId</c> claim); P0-07: refused with <see cref="ScopeForbiddenError"/> when the actor may not
    /// manage the target user (same per-target rule as every other duty writer).
    /// </summary>
    public async Task<(OnDutyDto? OnDuty, string? Error)> CreateOnDutyAsync(
        int actorUserId,
        CreateOnDutyDto dto)
    {
        // Validate user exists (use IgnoreQueryFilters since on-duty is cross-company)
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by specific userId from DTO
        var user = await _context.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == dto.UserId)
            .FirstOrDefaultAsync();

        if (user == null)
        {
            return (null, "User not found");
        }

        // P0-07 (DEF-ODX): the actor must be allowed to manage THIS target user. (The controller logs the
        // refusal: OnDutyController LogOnDutyWriteForbidden, EventId 14020.)
        if (!await _onDutyService.CanManageDutyForUserAsync(actorUserId, dto.UserId))
        {
            return (null, ScopeForbiddenError);
        }

        // Parse date
        if (!DateOnly.TryParse(dto.Date, out var date))
        {
            return (null, "Invalid date format. Use yyyy-MM-dd");
        }

        // Parse type
        if (!Enum.TryParse<OnDutyType>(dto.Type, true, out var type))
        {
            return (null, "Invalid type. Must be 'Hakam' or 'Lead'");
        }

        // Check for existing active on-duty assignment of the same type on the same day
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by date + type
        var existingOnDuty = await _context.OnDuties
            .IgnoreQueryFilters()
            .Where(od => od.Date == date &&
                        od.Type == type &&
                        od.CanceledAt == null)
            .FirstOrDefaultAsync();

        if (existingOnDuty != null)
        {
            return (null, $"An active {type} on-duty assignment already exists for this date");
        }

        // Create on-duty assignment
        var onDuty = new OnDuty
        {
            UserId = dto.UserId,
            Date = date,
            Type = type,
            Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
            CreatedBy = actorUserId,
            CreatedAt = DateTime.UtcNow
        };

        _context.OnDuties.Add(onDuty);
        await _context.SaveChangesAsync();

        _logger.LogInformation("On-duty assignment created: Id={Id}, UserId={UserId}, Date={Date}, Type={Type}",
            onDuty.Id, dto.UserId, date, type);

        await BroadcastAsync(onDuty, OnCallChange.Assigned);

        var result = await GetOnDutyAsync(onDuty.Id);
        return (result, null);
    }

    /// <summary>
    /// Updates an existing on-duty assignment. P0-07: takes the acting user and refuses with
    /// <see cref="ScopeForbiddenError"/> when the actor may not manage the duty's person.
    /// </summary>
    public async Task<(OnDutyDto? OnDuty, string? Error)> UpdateOnDutyAsync(
        int actorUserId,
        int onDutyId,
        UpdateOnDutyDto dto)
    {
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by specific onDutyId
        var onDuty = await _context.OnDuties
            .IgnoreQueryFilters()
            .Where(od => od.Id == onDutyId)
            .FirstOrDefaultAsync();

        if (onDuty == null)
        {
            return (null, "On-duty assignment not found");
        }

        // P0-07 (DEF-ODX): row loaded first (404), then the per-target rule (403; logged by the controller).
        if (!await _onDutyService.CanManageDutyForUserAsync(actorUserId, onDuty.UserId))
        {
            return (null, ScopeForbiddenError);
        }

        if (onDuty.CanceledAt != null)
        {
            return (null, "Cannot update a canceled on-duty assignment");
        }

        // Update notes
        if (dto.Notes != null)
        {
            onDuty.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
        }

        await _context.SaveChangesAsync();

        _logger.LogInformation("On-duty assignment updated: Id={Id}", onDutyId);

        await BroadcastAsync(onDuty, OnCallChange.Updated);

        var result = await GetOnDutyAsync(onDutyId);
        return (result, null);
    }

    /// <summary>
    /// Deletes (cancels) an on-duty assignment as <paramref name="actorUserId"/>. P0-07: returns
    /// <see cref="OnDutyDeleteResult.Forbidden"/> when the actor may not manage the duty's person.
    /// </summary>
    public async Task<OnDutyDeleteResult> DeleteOnDutyAsync(int onDutyId, int actorUserId)
    {
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by specific onDutyId
        var onDuty = await _context.OnDuties
            .IgnoreQueryFilters()
            .Where(od => od.Id == onDutyId)
            .FirstOrDefaultAsync();

        if (onDuty == null)
        {
            return OnDutyDeleteResult.NotFound;
        }

        // P0-07 (DEF-ODX): row loaded first (404), then the per-target rule (403; logged by the controller).
        if (!await _onDutyService.CanManageDutyForUserAsync(actorUserId, onDuty.UserId))
        {
            return OnDutyDeleteResult.Forbidden;
        }

        if (onDuty.CanceledAt != null)
        {
            return OnDutyDeleteResult.NotFound; // Already canceled
        }

        // Soft delete
        onDuty.CanceledAt = DateTime.UtcNow;
        onDuty.CanceledBy = actorUserId;

        await _context.SaveChangesAsync();

        _logger.LogInformation("On-duty assignment canceled: Id={Id}, CanceledBy={CanceledBy}", onDutyId, actorUserId);

        await BroadcastAsync(onDuty, OnCallChange.Unassigned);

        return OnDutyDeleteResult.Deleted;
    }

    /// <summary>
    /// OD-02: one <c>OnCallChanged</c> for a duty write that has just been saved (switch-gated, best effort, no notes in the event:
    /// <see cref="IOnCallBroadcaster"/>). The REST response is built from the stored row and is not touched by it.
    /// </summary>
    private Task BroadcastAsync(OnDuty onDuty, string changeType)
        => _onCallBroadcaster is null ? Task.CompletedTask : _onCallBroadcaster.NotifyDutyAsync(onDuty, changeType);

    /// <summary>
    /// Maps OnDuty entity to DTO with optional related data.
    /// </summary>
    private async Task<OnDutyDto> MapToDto(OnDuty onDuty, bool includeRelated)
    {
        var dto = new OnDutyDto
        {
            Id = onDuty.Id,
            UserId = onDuty.UserId,
            Date = onDuty.Date.ToString("yyyy-MM-dd"),
            Type = onDuty.Type.ToString(),
            Notes = onDuty.Notes,
            CreatedBy = onDuty.CreatedBy,
            CreatedAt = onDuty.CreatedAt,
            CanceledAt = onDuty.CanceledAt,
            CanceledBy = onDuty.CanceledBy,
            IsActive = onDuty.IsActive
        };

        if (includeRelated)
        {
            // Load related entities
            await _context.Entry(onDuty).Reference(od => od.User).LoadAsync();
            await _context.Entry(onDuty).Reference(od => od.Creator).LoadAsync();

            if (onDuty.CanceledBy.HasValue)
            {
                await _context.Entry(onDuty).Reference(od => od.Canceler).LoadAsync();
            }

            // Map users
            dto.User = onDuty.User != null ? MapUserDto(onDuty.User) : null;
            dto.Creator = onDuty.Creator != null ? MapUserDto(onDuty.Creator) : null;
            dto.Canceler = onDuty.Canceler != null ? MapUserDto(onDuty.Canceler) : null;
        }

        return dto;
    }

    private UserDto MapUserDto(AppUser user)
    {
        return new UserDto
        {
            Id = user.Id,
            Email = user.Email,
            DisplayName = user.DisplayName,
            Role = user.Role.ToString(),
            IsActive = user.IsActive
        };
    }
}
