using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Route("api/internal/visa-status")]
[Produces("application/json")]
public sealed class InternalVisaStatusController : ControllerBase
{
    private readonly IInternalVisaStatusProjectionService _projectionService;
    private readonly IVisaAiService _visaAiService;
    private readonly IConfiguration _config;

    public InternalVisaStatusController(
        IInternalVisaStatusProjectionService projectionService,
        IVisaAiService visaAiService,
        IConfiguration config)
    {
        _projectionService = projectionService;
        _visaAiService = visaAiService;
        _config = config;
    }

    [HttpGet("{id:long}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(InternalVisaStatusProjectionDto), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> GetProjection([FromRoute] long id, CancellationToken ct = default)
    {
        var authOutcome = ValidateInternalCaller();
        if (authOutcome == InternalAuthResult.NotConfigured)
        {
            return StatusCode(503, new { message = "Internal visa status projection credentials are not configured." });
        }
        if (authOutcome != InternalAuthResult.Authorized)
        {
            return Unauthorized(new { message = "Missing or invalid X-SALES-KEY header." });
        }

        if (id <= 0)
        {
            return BadRequest(new { message = "Invalid visa application id." });
        }

        var projection = await _projectionService.GetVisaStatusProjectionAsync(id, ct);
        return Ok(projection);
    }

    [HttpGet("batch")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IReadOnlyList<InternalVisaStatusBatchItemDto>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> GetBatch([FromQuery] string? ids, CancellationToken ct = default)
    {
        var authOutcome = ValidateInternalCaller();
        if (authOutcome == InternalAuthResult.NotConfigured)
        {
            return StatusCode(503, new { message = "Internal visa status projection credentials are not configured." });
        }
        if (authOutcome != InternalAuthResult.Authorized)
        {
            return Unauthorized(new { message = "Missing or invalid X-SALES-KEY header." });
        }

        if (string.IsNullOrWhiteSpace(ids))
        {
            return Ok(Array.Empty<InternalVisaStatusBatchItemDto>());
        }

        var idList = new List<long>();
        foreach (var part in ids.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (long.TryParse(part.Trim(), out var parsed) && parsed > 0)
            {
                idList.Add(parsed);
            }
        }

        var items = await _projectionService.GetVisaStatusBatchAsync(idList, ct);
        return Ok(items);
    }

    [HttpPost("ai-complete")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(InternalVisaAssistantCompletionResponse), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> CompleteAssistantTurn(
        [FromBody] InternalVisaAssistantCompletionRequest? request,
        CancellationToken ct = default)
    {
        var authOutcome = ValidateInternalCaller();
        if (authOutcome == InternalAuthResult.NotConfigured)
        {
            return StatusCode(503, new { message = "Internal visa status projection credentials are not configured." });
        }
        if (authOutcome != InternalAuthResult.Authorized)
        {
            return Unauthorized(new { message = "Missing or invalid X-SALES-KEY header." });
        }

        if (request == null || string.IsNullOrWhiteSpace(request.SystemPrompt) || request.Messages == null || request.Messages.Count == 0)
        {
            return BadRequest(new { message = "Valid SystemPrompt and Messages are required." });
        }

        var response = await _visaAiService.CompleteSalesAssistantTurnAsync(request, ct);
        return Ok(response);
    }

    private enum InternalAuthResult
    {
        Authorized,
        Unauthorized,
        NotConfigured
    }

    private InternalAuthResult ValidateInternalCaller()
    {
        var expectedKey = _config["VisaAgent:InternalProjection:ApiKey"];
        if (string.IsNullOrWhiteSpace(expectedKey))
        {
            return InternalAuthResult.NotConfigured;
        }

        if (!Request.Headers.TryGetValue("X-SALES-KEY", out var headerValue) ||
            string.IsNullOrWhiteSpace(headerValue))
        {
            return InternalAuthResult.Unauthorized;
        }

        var suppliedBytes = Encoding.UTF8.GetBytes(headerValue.ToString());
        var expectedBytes = Encoding.UTF8.GetBytes(expectedKey);
        return suppliedBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes)
            ? InternalAuthResult.Authorized
            : InternalAuthResult.Unauthorized;
    }
}
