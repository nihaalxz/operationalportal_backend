using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Features.ViewHistory;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Application.Features.Visas;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.Bookings;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Route("api/visas")]
[Authorize(Policy = "CanViewVisas")]
[Produces("application/json")]
public sealed class VisasController : ControllerBase
{
    private readonly GetVisaQueueUseCase _getQueueUseCase;
    private readonly GetVisaDetailsUseCase _getDetailsUseCase;
    private readonly ISalesOperationsClient _salesClient;
    private readonly TexasOperationalPortal.Application.Features.Assignments.IAssignmentService _assignmentService;
    private readonly IViewHistoryService _viewHistoryService;

    public VisasController(
        GetVisaQueueUseCase getQueueUseCase,
        GetVisaDetailsUseCase getDetailsUseCase,
        ISalesOperationsClient salesClient,
        TexasOperationalPortal.Application.Features.Assignments.IAssignmentService assignmentService,
        IViewHistoryService viewHistoryService)
    {
        _getQueueUseCase = getQueueUseCase;
        _getDetailsUseCase = getDetailsUseCase;
        _salesClient = salesClient;
        _assignmentService = assignmentService;
        _viewHistoryService = viewHistoryService;
    }

    [HttpGet]
    [ProducesResponseType(typeof(PagedResponse<VisaApplicationSummaryResponse>), 200)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> GetQueue(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] string? status = null, [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100) return BadRequest("Invalid paging parameters.");

        var result = await _getQueueUseCase.ExecuteAsync(page, pageSize, status, search, ct);
        return Ok(result);
    }

    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(VisaApplicationDetailResponse), 200)]
    [ProducesResponseType(401), ProducesResponseType(404)]
    public async Task<IActionResult> GetDetails([FromRoute] long id, CancellationToken ct)
    {
        var result = await _getDetailsUseCase.ExecuteAsync(id, ct);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("{id:long}/process")]
    [Authorize(Policy = "CanModifyOperations")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> ProcessVisa([FromRoute] long id, CancellationToken ct)
    {
        var form = HttpContext.Request.Form;
        var govAppNo = form["gov_application_no"].ToString();
        if (string.IsNullOrWhiteSpace(govAppNo)) return BadRequest("gov_application_no is required.");

        var details = await _getDetailsUseCase.ExecuteAsync(id, ct);
        if (details == null || details.Applicants.Count == 0)
            return NotFound("Visa application or applicants not found.");

        var firstApplicantId = details.Applicants[0].Id;
        var govtFees = new List<KeyValuePair<string, string>>();
        var govtFeeProofs = new List<FileStreamInput>();

        foreach (var key in form.Keys)
        {
            if (key.StartsWith("govt_fees["))
            {
                govtFees.Add(new KeyValuePair<string, string>(key, form[key].ToString()));
            }
        }

        foreach (var file in form.Files)
        {
            if (file.Name.StartsWith("govt_fees["))
            {
                var mapped = MapFile(file);
                if (mapped != null) govtFeeProofs.Add(mapped);
            }
        }

        var isAdditive = form["is_additive"].ToString().Equals("true", System.StringComparison.OrdinalIgnoreCase) ||
                         form["isAdditive"].ToString().Equals("true", System.StringComparison.OrdinalIgnoreCase);

        if (isAdditive)
        {
            return BadRequest(new { message = "Operations only records the initial government fee payment. Subsequent payments must be added in the Accounts Portal." });
        }

        var distinctFeeIndices = new HashSet<string>();
        foreach (var kv in govtFees)
        {
            var closeIdx = kv.Key.IndexOf(']');
            if (closeIdx > "govt_fees[".Length)
                distinctFeeIndices.Add(kv.Key.Substring("govt_fees[".Length, closeIdx - "govt_fees[".Length));
        }
        if (distinctFeeIndices.Count > 1)
        {
            return BadRequest(new { message = "Operations only records a single initial government fee payment. Subsequent payments must be added in the Accounts Portal." });
        }

        try
        {
            await _assignmentService.ClaimOperationAsync(
                new TexasOperationalPortal.Contracts.Assignments.ClaimAssignmentRequest("Visa", id, details.DocumentNumber, "Auto-claimed on processing"),
                GetCurrentUserId(), ct);
        }
        catch (TexasOperationalPortal.Application.Common.Exceptions.AssignmentConflictException)
        {
            // Ignore if already assigned to operator
        }

        var result = await _salesClient.UpdateVisaIdWithResultAsync(
            firstApplicantId, govAppNo, null, null, null, govtFees, govtFeeProofs, GetCurrentUserId(), false, ct);

        if (!result.Success)
        {
            return StatusCode(result.StatusCode > 0 ? result.StatusCode : 500, new
            {
                message = result.Message ?? "Failed to update visa processing state on sales service."
            });
        }

        var isDirectBankSubmission = govtFees.Any(kv =>
            (kv.Key.Contains("pay_immediately_from_bank", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(kv.Value, "true", StringComparison.OrdinalIgnoreCase)) ||
            (kv.Key.Contains("source_bank_id", StringComparison.OrdinalIgnoreCase) &&
             long.TryParse(kv.Value, out var bid) && bid > 0));

        if (isDirectBankSubmission)
        {
            var userId = GetCurrentUserId();
            try
            {
                await _assignmentService.CompleteOperationAsync("Visa", id, userId, ct);
            }
            catch { }

            try
            {
                await _viewHistoryService.RecordActionAsync(
                    userId,
                    "Visa",
                    id,
                    "OperatorWorkComplete",
                    processingStatus: "Operator Work Complete",
                    ct: ct);
            }
            catch { }
        }

        return Ok();
    }

    [HttpPost("{id:long}/operator-complete")]
    [Authorize(Policy = "CanModifyOperations")]
    public async Task<IActionResult> CompleteOperatorWork([FromRoute] long id, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        var result = await _salesClient.CompleteOperatorVisaWorkAsync(id, userId, ct);
        if (!result.Success)
        {
            return StatusCode(result.StatusCode > 0 ? result.StatusCode : 500, new
            {
                message = result.Message ?? "Failed to mark operator work complete."
            });
        }

        try
        {
            await _assignmentService.CompleteOperationAsync("Visa", id, userId, ct);
        }
        catch { }

        try
        {
            await _viewHistoryService.RecordActionAsync(
                userId,
                "Visa",
                id,
                "OperatorWorkComplete",
                processingStatus: "Operator Work Complete",
                ct: ct);
        }
        catch { }

        return Ok(new { message = "Operator work completed. Visa is ready for Receptionist approval/rejection." });
    }

    [HttpPost("{id:long}/update-gov-ref")]
    [Authorize(Policy = "CanModifyOperations")]
    public async Task<IActionResult> UpdateGovRef([FromRoute] long id, [FromBody] Dictionary<string, string> body, CancellationToken ct)
    {
        if (!body.TryGetValue("gov_application_no", out var govAppNo) || string.IsNullOrWhiteSpace(govAppNo))
            return BadRequest("gov_application_no is required.");

        var details = await _getDetailsUseCase.ExecuteAsync(id, ct);
        if (details == null || details.Applicants.Count == 0)
            return NotFound("Visa application not found.");

        var firstApplicantId = details.Applicants[0].Id;
        var success = await _salesClient.EditVisaIdAsync(firstApplicantId, govAppNo, GetCurrentUserId(), ct);

        return success ? Ok() : StatusCode(500, "Failed to update gov reference on sales service.");
    }

    [HttpPost("{id:long}/approve")]
    [Authorize(Policy = "CanDecideVisa")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> ApproveVisa([FromRoute] long id, [FromForm] string? desc_note, CancellationToken ct)
    {
        var details = await _getDetailsUseCase.ExecuteAsync(id, ct);
        if (details == null) return NotFound("Visa application not found.");

        var normStatus = (details.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");
        if (normStatus != "operator work complete" && normStatus != "govt portal processing" && normStatus != "approved")
        {
            return BadRequest(new { message = $"Visa can only be approved after Operator Work Complete or while Govt Portal Processing (current status: {details.ProcessingStatus})." });
        }

        // Visa document upload is handled in the Accounts Portal
        var userId = GetCurrentUserId();
        var success = await _salesClient.ApproveVisaAsync(id, null, desc_note, userId, ct);
        if (success)
        {
            try
            {
                await _assignmentService.CompleteOperationAsync("Visa", id, userId, ct);
            }
            catch { }

            try
            {
                var customerName = !string.IsNullOrWhiteSpace(details.HeadName) ? details.HeadName : details.Agent;
                await _viewHistoryService.RecordActionAsync(
                    userId,
                    "Visa",
                    id,
                    "Approved",
                    details.DocumentNumber,
                    customerName,
                    "approved",
                    ct);
            }
            catch { }

            return Ok();
        }
        return StatusCode(500, "Failed to approve visa on sales service.");
    }

    [HttpPost("{id:long}/govt-portal-processing")]
    [Authorize(Policy = "CanDecideVisa")]
    public async Task<IActionResult> MarkGovtPortalProcessing([FromRoute] long id, CancellationToken ct)
    {
        var details = await _getDetailsUseCase.ExecuteAsync(id, ct);
        if (details == null) return NotFound("Visa application not found.");

        var normStatus = (details.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");
        if (normStatus != "operator work complete" && normStatus != "govt portal processing")
        {
            return BadRequest(new { message = $"Visa can only be moved to Govt Portal Processing after Operator Work Complete (current status: {details.ProcessingStatus})." });
        }

        var userId = GetCurrentUserId();
        var isFirstTransition = normStatus == "operator work complete";

        if (isFirstTransition)
        {
            var result = await _salesClient.MarkVisaGovtPortalProcessingAsync(id, userId, ct);
            if (!result.Success)
            {
                return StatusCode(result.StatusCode > 0 ? result.StatusCode : 500, new
                {
                    message = result.Message ?? "Failed to update visa status to Govt Portal Processing."
                });
            }
        }

        var customerName = !string.IsNullOrWhiteSpace(details.HeadName) ? details.HeadName : details.Agent;
        var checkResult = await _viewHistoryService.RecordPortalCheckAsync(
            userId,
            "Visa",
            id,
            details.DocumentNumber,
            customerName,
            "Govt Portal Processing",
            bypassCooldown: isFirstTransition,
            ct);

        if (!checkResult.Recorded)
        {
            return StatusCode(checkResult.StatusCode > 0 ? checkResult.StatusCode : 429, new
            {
                message = checkResult.Message ?? "Govt Portal Processing check is on a 2-hour cooldown.",
                lastCheckedAtUtc = checkResult.LastCheckedAtUtc,
                nextCheckAvailableAtUtc = checkResult.NextCheckAvailableAtUtc
            });
        }

        return Ok(new
        {
            message = isFirstTransition
                ? "Visa status updated to Govt Portal Processing."
                : "Govt Portal Processing check recorded.",
            lastCheckedAtUtc = checkResult.LastCheckedAtUtc,
            nextCheckAvailableAtUtc = checkResult.NextCheckAvailableAtUtc,
            portalCheckCount = checkResult.PortalCheckCount
        });
    }

    public record RejectVisaPendingBody(string? desc_note, string? descNote);

    [HttpPost("{id:long}/reject")]
    [Authorize(Policy = "CanDecideVisa")]
    public async Task<IActionResult> RejectVisa(
        [FromRoute] long id,
        [FromBody] RejectVisaPendingBody? body,
        CancellationToken ct)
    {
        var details = await _getDetailsUseCase.ExecuteAsync(id, ct);
        if (details == null) return NotFound("Visa application not found.");

        var normStatus = (details.ProcessingStatus ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");
        if (normStatus != "operator work complete" && normStatus != "govt portal processing" && normStatus != "reject pending" && normStatus != "rejected")
        {
            return BadRequest(new { message = $"Visa can only be rejected after Operator Work Complete or while Govt Portal Processing (current status: {details.ProcessingStatus})." });
        }

        var rawNote = !string.IsNullOrWhiteSpace(body?.desc_note) ? body.desc_note : body?.descNote;
        var note = !string.IsNullOrWhiteSpace(rawNote) ? rawNote.Trim() : "Rejected by Receptionist";
        var userId = GetCurrentUserId();

        var success = await _salesClient.MarkVisaRejectPendingAsync(id, note, userId, ct);

        if (success)
        {
            try
            {
                await _assignmentService.CompleteOperationAsync("Visa", id, userId, ct);
            }
            catch { }

            try
            {
                var customerName = !string.IsNullOrWhiteSpace(details.HeadName) ? details.HeadName : details.Agent;
                await _viewHistoryService.RecordActionAsync(
                    userId,
                    "Visa",
                    id,
                    "Rejected",
                    details.DocumentNumber,
                    customerName,
                    "reject pending",
                    ct);
            }
            catch { }

            return Ok(new { message = "Visa marked Reject Pending. Accounts Portal will finalize settlement and rejection letter." });
        }
        return StatusCode(500, "Failed to mark visa Reject Pending on sales service.");
    }

    public record RequestDocUpdateBody(string? request_note, string? requestNote);

    [HttpPost("{id:long}/request-document-update")]
    [Authorize(Policy = "CanModifyOperations")]
    public async Task<IActionResult> RequestDocumentUpdate([FromRoute] long id, [FromBody] RequestDocUpdateBody body, CancellationToken ct)
    {
        var note = !string.IsNullOrWhiteSpace(body.request_note) ? body.request_note : body.requestNote;
        if (string.IsNullOrWhiteSpace(note)) return BadRequest("request_note is required.");

        var userId = GetCurrentUserId();
        var success = await _salesClient.RequestVisaDocumentUpdateAsync(id, note, userId, ct);
        if (success)
        {
            try
            {
                await _viewHistoryService.RecordActionAsync(
                    userId,
                    "Visa",
                    id,
                    "DocUpdateRequested",
                    processingStatus: "document update requested",
                    ct: ct);
            }
            catch { }
            return Ok();
        }
        return StatusCode(500, "Failed to request document update on sales service.");
    }

    public class UpdatePayableAmountDto
    {
        public decimal? PayableAmount { get; set; }
        public decimal? Payable_Amount { get; set; }
    }

    [HttpPut("{id:long}/payable-amount")]
    [HttpPost("{id:long}/payable-amount")]
    [Authorize(Policy = "CanModifyOperations")]
    public async Task<IActionResult> UpdatePayableAmount([FromRoute] long id, [FromBody] UpdatePayableAmountDto dto, CancellationToken ct)
    {
        var amount = dto?.PayableAmount ?? dto?.Payable_Amount;
        if (!amount.HasValue || amount.Value < 0) return BadRequest("payable_amount cannot be negative.");

        var success = await _salesClient.UpdateVisaPayableAmountAsync(id, amount.Value, ct);
        if (success) return Ok(new { Message = "Payable amount updated successfully." });
        return StatusCode(500, "Failed to update payable amount on sales service.");
    }

    private long GetCurrentUserId()
    {
        var subClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                       ?? User.FindFirst("sub")?.Value
                       ?? User.FindFirst("id")?.Value
                       ?? User.FindFirst("userId")?.Value
                       ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value;

        return long.TryParse(subClaim, out var userId) ? userId : 0;
    }

    private static FileStreamInput? MapFile(IFormFile? file)
    {
        if (file == null || file.Length == 0) return null;
        return new FileStreamInput
        {
            Stream = file.OpenReadStream(),
            FileName = file.FileName,
            ContentType = file.ContentType
        };
    }

    [HttpPost("{id:long}/close")]
    [Authorize(Policy = "CanModifyOperations")]
    public async Task<IActionResult> CloseVisa([FromRoute] long id, CancellationToken ct)
    {
        var success = await _salesClient.CloseVisaOperationAsync(id, ct);
        if (!success) return StatusCode(500, "Failed to close visa operation on sales service.");

        try
        {
            await _assignmentService.CompleteOperationAsync("Visa", id, GetCurrentUserId(), ct);
        }
        catch { }

        return Ok(new { message = "Visa operation closed successfully." });
    }

    [HttpPut("applicants/{applicantId:long}")]
    [Authorize(Policy = "CanModifyOperations")]
    public async Task<IActionResult> UpdateApplicantDetails(
        [FromRoute] long applicantId,
        [FromBody] TexasOperationalPortal.Contracts.Bookings.UpdateVisaApplicantDetailsRequest request,
        [FromQuery] long? visaId = null,
        [FromQuery] bool resetNextCheck = true,
        CancellationToken ct = default)
    {
        var result = await _salesClient.UpdateApplicantDetailsWithResultAsync(applicantId, request, ct);
        if (!result.Success)
        {
            return StatusCode(500, "Failed to update applicant details on sales service.");
        }

        int resetRows = 0;
        if (resetNextCheck)
        {
            var resolvedVisaId = visaId is > 0 ? visaId : result.VisaApplicationId;
            var portalSync = HttpContext?.RequestServices.GetService<IVisaPortalSyncService>();
            if (resolvedVisaId is > 0 && portalSync != null)
            {
                resetRows = await portalSync.ResetMonitoringCooldownForVisaAsync(resolvedVisaId.Value, applicantId, ct);
            }
        }

        return Ok(new
        {
            message = "Applicant details updated.",
            resetNextCheckApplied = resetRows > 0,
            resetMonitoringRows = resetRows
        });
    }

    [HttpPost("applicants/{applicantId:long}/scan-passport")]
    [Authorize(Policy = "CanModifyOperations")]
    [ProducesResponseType(typeof(ApplicantPassportOcrResponse), 200)]
    public async Task<IActionResult> ScanApplicantPassport([FromRoute] long applicantId, CancellationToken ct)
    {
        var result = await _salesClient.ScanApplicantPassportAsync(applicantId, ct);
        if (!result.Success || result.Data == null)
        {
            var code = result.StatusCode is >= 400 and <= 599 ? result.StatusCode : 502;
            return StatusCode(code, new { message = result.Message ?? "Failed to scan applicant passport." });
        }

        return Ok(result.Data);
    }

}