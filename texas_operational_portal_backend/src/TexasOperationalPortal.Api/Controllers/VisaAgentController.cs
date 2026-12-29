using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Route("api/visa-agent")]
[Authorize(Policy = "OperationalPortalAccess")]
[Produces("application/json")]
public sealed class VisaAgentController : ControllerBase
{
    private readonly IVisaAgentHealthService _healthService;
    private readonly IVisaAgentQueryService _queryService;
    private readonly IVisaAgentAuditService _auditService;
    private readonly IVisaPortalSyncService _portalSyncService;
    private readonly IVisaAgentSettingsService _settingsService;

    public VisaAgentController(
        IVisaAgentHealthService healthService,
        IVisaAgentQueryService queryService,
        IVisaAgentAuditService auditService,
        IVisaPortalSyncService portalSyncService,
        IVisaAgentSettingsService settingsService)
    {
        _healthService = healthService;
        _queryService = queryService;
        _auditService = auditService;
        _portalSyncService = portalSyncService;
        _settingsService = settingsService;
    }

    [HttpGet("settings")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(VisaAgentSettingsResponse), 200)]
    public async Task<IActionResult> GetSettings(CancellationToken ct = default)
    {
        var settings = await _settingsService.GetSettingsAsync(ct);
        return Ok(settings);
    }

    [HttpPut("settings")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(VisaAgentSettingsResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> UpdateSettings(
        [FromBody] UpdateVisaAgentSettingsRequest request,
        CancellationToken ct = default)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var userId = GetCurrentUserId();
        try
        {
            var updated = await _settingsService.UpdateSettingsAsync(request, userId > 0 ? userId : null, ct);

            await _auditService.RecordAuditEventAsync(
                userId > 0 ? userId : null,
                "VisaAgentSettingsUpdated",
                $"PortalSyncEnabled={updated.PortalSyncEnabled}, ScheduledTurnOff={updated.ScheduledTurnOffAtUtc?.ToString("O") ?? "None"}, QuietHours={updated.DailyQuietHoursEnabled} ({updated.QuietHoursStartBahrain}-{updated.QuietHoursEndBahrain}), PollIntervalMinutes={updated.PollIntervalMinutes}, CooldownMinutes={updated.PerVisaCooldownMinutes}, BatchSize={updated.BatchSize}, DelayMs={updated.DelayBetweenChecksMs}, LiveTimeout={updated.LiveCheckerTimeoutSeconds}s",
                ct);

            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("settings/tracking-state")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(VisaAgentSettingsResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> UpdateTrackingState(
        [FromBody] UpdateVisaTrackingStateRequest request,
        CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        try
        {
            var updated = await _settingsService.SetTrackingStateAsync(
                request.Enabled,
                request.ScheduledTurnOffAtUtc,
                request.PreserveScheduledTurnOff,
                userId > 0 ? userId : null,
                ct);

            await _auditService.RecordAuditEventAsync(
                userId > 0 ? userId : null,
                updated.PortalSyncEnabled ? "VisaTrackingEnabled" : "VisaTrackingTurnedOff",
                $"PortalSyncEnabled={updated.PortalSyncEnabled}, ScheduledTurnOff={updated.ScheduledTurnOffAtUtc?.ToString("O") ?? "None"}",
                ct);

            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("settings/reset")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(VisaAgentSettingsResponse), 200)]
    public async Task<IActionResult> ResetSettings(CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var reset = await _settingsService.ResetToDefaultsAsync(userId > 0 ? userId : null, ct);

        await _auditService.RecordAuditEventAsync(
            userId > 0 ? userId : null,
            "VisaAgentSettingsReset",
            "Reset AI Agent and Bahrain Portal Sync settings to server defaults.",
            ct);

        return Ok(reset);
    }

    [HttpGet("health")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(VisaAgentHealthResponse), 200)]
    public async Task<IActionResult> GetHealth(CancellationToken ct = default)
    {
        var result = await _healthService.GetHealthAsync(ct);
        return Ok(result);
    }

    [HttpPost("test-connection")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(VisaAgentTestConnectionResponse), 200)]
    public async Task<IActionResult> TestConnection(CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var result = await _healthService.TestConnectionAsync(ct);
        await _auditService.RecordAuditEventAsync(
            userId > 0 ? userId : null,
            "VisaAgentTestConnection",
            $"Ollama connectivity test Success={result.Success}, Reachable={result.OllamaReachable}, ModelAvailable={result.ConfiguredModelAvailable}",
            ct);
        return Ok(result);
    }

    [HttpGet("statistics")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(VisaAgentStatisticsResponse), 200)]
    public async Task<IActionResult> GetStatistics(CancellationToken ct = default)
    {
        var stats = await _queryService.GetStatisticsAsync(ct);
        return Ok(stats);
    }

    [HttpGet("runs")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PagedResponse<VisaAgentRunDto>), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> GetRuns(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        [FromQuery] string? runType = null,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            return BadRequest(new { message = "Invalid paging parameters." });

        var res = await _queryService.GetRunsAsync(page, pageSize, status, runType, ct);
        return Ok(res);
    }

    [HttpGet("actions")]
    [Authorize(Policy = "CanViewVisas")]
    [ProducesResponseType(typeof(PagedResponse<VisaAgentActionDto>), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> GetActions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        [FromQuery] long? entityId = null,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            return BadRequest(new { message = "Invalid paging parameters." });

        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var res = await _queryService.GetActionsAsync(userId, HasUnscopedVisaAccess(), page, pageSize, status, entityId, ct);
        return Ok(res);
    }

    [HttpGet("actions/{id:long}")]
    [Authorize(Policy = "CanViewVisas")]
    [ProducesResponseType(typeof(VisaAgentActionDto), 200)]
    [ProducesResponseType(403), ProducesResponseType(404)]
    public async Task<IActionResult> GetActionById([FromRoute] long id, CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        try
        {
            var action = await _queryService.GetActionByIdAsync(id, userId, HasUnscopedVisaAccess(), ct);
            return action == null ? NotFound(new { message = "Agent action not found." }) : Ok(action);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpGet("visas/{id:long}/summary")]
    [Authorize(Policy = "CanViewVisas")]
    [ProducesResponseType(typeof(VisaAgentConsolidatedSummaryResponse), 200)]
    [ProducesResponseType(403), ProducesResponseType(404)]
    public async Task<IActionResult> GetVisaSummary([FromRoute] long id, CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        try
        {
            var summary = await _queryService.GetVisaSummaryAsync(id, userId, HasUnscopedVisaAccess(), ct);
            return summary == null ? NotFound(new { message = "Visa application not found." }) : Ok(summary);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpGet("visas/{id:long}/history")]
    [Authorize(Policy = "CanViewVisas")]
    [ProducesResponseType(typeof(PagedResponse<VisaStatusHistoryItemDto>), 200)]
    [ProducesResponseType(400), ProducesResponseType(403)]
    public async Task<IActionResult> GetVisaHistory(
        [FromRoute] long id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            return BadRequest(new { message = "Invalid paging parameters." });

        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        try
        {
            var history = await _queryService.GetVisaHistoryAsync(id, userId, HasUnscopedVisaAccess(), page, pageSize, ct);
            return Ok(history);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpGet("portal-sync/visas")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(SystemTrackedVisaListResponse), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> GetSystemTrackedVisas(
        [FromQuery] string? filter = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? salesman = null,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            return BadRequest(new { message = "Invalid paging parameters." });

        var res = await _queryService.GetSystemTrackedVisasAsync(filter, search, page, pageSize, ct, salesman);
        return Ok(res);
    }

    [HttpPost("portal-sync/run")]
    [Authorize(Roles = "Admin,Receptionist")]
    [ProducesResponseType(typeof(VisaPortalSyncBatchResult), 200)]
    public async Task<IActionResult> RunBahrainPortalSync(
        [FromQuery] int? maxBatchSize = null,
        CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var result = await _portalSyncService.RunDueBatchAsync(maxBatchSize, userId, ct);
        return Ok(result);
    }

    [HttpPost("visas/{id:long}/sync-check")]
    [Authorize(Policy = "CanViewVisas")]
    [ProducesResponseType(typeof(VisaPortalSyncItemResult), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SyncSingleBahrainVisa(
        [FromRoute] long id,
        CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var result = await _portalSyncService.SyncSingleVisaAsync(id, userId, ct);
        return result == null ? NotFound(new { message = "Visa application not found." }) : Ok(result);
    }

    private bool HasUnscopedVisaAccess() =>
        User.IsInRole("Admin") || User.IsInRole("Receptionist");

    private long GetCurrentUserId()
    {
        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                       ?? User.FindFirst("sub")?.Value
                       ?? User.FindFirst("id")?.Value
                       ?? User.FindFirst("userId")?.Value;
        return long.TryParse(subClaim, out var userId) ? userId : 0;
    }
}
