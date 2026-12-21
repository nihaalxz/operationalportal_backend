using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Features.ViewHistory;
using TexasOperationalPortal.Contracts.ViewHistory;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Route("api/view-history")]
[Authorize(Policy = "OperationalPortalAccess")]
[Produces("application/json")]
public sealed class ViewHistoryController : ControllerBase
{
    private readonly IViewHistoryService _viewHistoryService;

    public ViewHistoryController(IViewHistoryService viewHistoryService)
    {
        _viewHistoryService = viewHistoryService;
    }

    [HttpPost("track")]
    [ProducesResponseType(typeof(TrackApplicationViewResponse), 200)]
    [ProducesResponseType(400), ProducesResponseType(403)]
    public async Task<IActionResult> TrackView(
        [FromBody] TrackApplicationViewRequest request,
        CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0)
        {
            return Unauthorized();
        }

        if (!HasServiceViewAccess(request.ServiceType))
        {
            return Forbid();
        }

        try
        {
            var result = await _viewHistoryService.TrackViewAsync(userId, request, ct);
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(ViewHistorySummaryListResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> GetSummaries(
        [FromQuery] string? serviceType = null,
        [FromQuery] string? role = null,
        [FromQuery] long? viewerUserId = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] string? sort = "lastVisitedDesc",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
        {
            return BadRequest(new { message = "Invalid paging parameters." });
        }

        var result = await _viewHistoryService.GetSummaryListAsync(
            new ViewHistoryQueryFilter(serviceType, role, viewerUserId, search, fromDate, toDate, sort, page, pageSize),
            ct);
        return Ok(result);
    }

    [HttpGet("events")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(ViewHistoryEventsListResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> GetEvents(
        [FromQuery] string? serviceType = null,
        [FromQuery] string? role = null,
        [FromQuery] long? viewerUserId = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] string? eventType = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
        {
            return BadRequest(new { message = "Invalid paging parameters." });
        }

        var result = await _viewHistoryService.GetTimelineEventsAsync(
            new ViewHistoryQueryFilter(serviceType, role, viewerUserId, search, fromDate, toDate, "lastVisitedDesc", page, pageSize, eventType),
            ct);
        return Ok(result);
    }

    [HttpGet("{summaryId:long}/events")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(ViewHistoryDetailEventsResponse), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetSummaryEvents(
        [FromRoute] long summaryId,
        CancellationToken ct)
    {
        var result = await _viewHistoryService.GetSummaryEventsAsync(summaryId, ct);
        return result is null
            ? NotFound(new { message = $"View history entry #{summaryId} not found." })
            : Ok(result);
    }

    private long GetCurrentUserId()
    {
        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                       ?? User.FindFirst("sub")?.Value
                       ?? User.FindFirst("id")?.Value
                       ?? User.FindFirst("userId")?.Value;
        return long.TryParse(subClaim, out var userId) ? userId : 0;
    }

    private bool HasServiceViewAccess(string? serviceType)
    {
        if (User.IsInRole("Admin") || User.IsInRole("Receptionist"))
        {
            return true;
        }

        var perm = (serviceType ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "visa" or "visas" or "visa_application" => "visas",
            "vfs" or "vfs_appointment" or "vfs_appointments" => "vfs",
            "holiday" or "holidays" or "holiday_package" or "holiday_packages" => "holidays",
            _ => null
        };

        return perm != null && User.HasClaim(c => c.Type == "permission" && c.Value == perm);
    }
}
