using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Exceptions;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Contracts.Dashboard;

namespace TexasOperationalPortal.Infrastructure.Services;

public sealed class SalesOperationsClient : ISalesOperationsClient
{
    private readonly HttpClient _client;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<SalesOperationsClient> _logger;
    private readonly string _accountsBaseUrl;

    public SalesOperationsClient(
        HttpClient client, 
        IConfiguration config,
        IHttpContextAccessor httpContextAccessor,
        ILogger<SalesOperationsClient> logger)
    {
        _client = client;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
        _accountsBaseUrl = (config["AccountsPortal:BaseUrl"] ?? "https://api-accounts.texastravels.cloud").TrimEnd('/');

        var apiKey = config["SalesPortal:ApiKey"] ?? "tx_ops_secure_888";
        _client.DefaultRequestHeaders.Add("X-OPS-KEY", apiKey);
        
        _client.Timeout = TimeSpan.FromSeconds(15);
    }

    private void AddCorrelationIdHeader()
    {
        var context = _httpContextAccessor.HttpContext;
        if (context != null && context.Request.Headers.TryGetValue("X-Correlation-ID", out var correlationId))
        {
            if (!_client.DefaultRequestHeaders.Contains("X-Correlation-ID"))
            {
                _client.DefaultRequestHeaders.Add("X-Correlation-ID", correlationId.ToString());
            }
        }
    }

    private async Task<T> SendWithRetryAsync<T>(string url, HttpMethod method, CancellationToken ct) where T : class
    {
        AddCorrelationIdHeader();

        var maxRetries = 3;
        var delay = TimeSpan.FromMilliseconds(200);

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var request = new HttpRequestMessage(method, url);
                _logger.LogInformation("Sending downstream request. Method: {Method}, URL: {Url}, Attempt: {Attempt}", method, url, attempt);

                var response = await _client.SendAsync(request, ct);

                if (response.IsSuccessStatusCode)
                {
                    var content = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
                    return content ?? throw new DownstreamException("Received empty response from Sales API.");
                }

                var status = (int)response.StatusCode;
                if (status == 404)
                {
                    throw new DownstreamException(404, "Requested booking detail resource not found on Sales Portal.");
                }

                if (status is 400 or 401 or 403 or 409 or 422)
                {
                    throw new DownstreamException(status, $"Sales API returned HTTP error {status}.");
                }

                if (method != HttpMethod.Get)
                {
                    throw new DownstreamException(status, $"Sales API returned server error {status} on unsafe request.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not DownstreamException)
            {
                if (attempt == maxRetries || method != HttpMethod.Get)
                {
                    var statusCode = ex switch
                    {
                        TimeoutException => 504,
                        TaskCanceledException => 504,
                        _ => 503
                    };
                    throw new DownstreamException(statusCode, "Failed to connect to Sales Portal service.", ex);
                }
            }

            if (method == HttpMethod.Get)
            {
                _logger.LogWarning("Downstream request failed. Retrying in {Delay}ms...", delay.TotalMilliseconds * attempt);
                await Task.Delay(delay * attempt, ct);
            }
            else
            {
                break;
            }
        }

        throw new DownstreamException(503, "Downstream query failed after multiple retry attempts.");
    }

    public async Task<OperationalStatusCountsResponse> GetOperationalStatusCountsAsync(CancellationToken ct)
    {
        var url = "api/internal/operations/dashboard/operational-counts";
        return await SendWithRetryAsync<OperationalStatusCountsResponse>(url, HttpMethod.Get, ct);
    }

    public async Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(
        int page, int pageSize, string? status, string? search, CancellationToken ct)
    {
        var url = $"api/internal/operations/visas?page={page}&pageSize={pageSize}&status={status ?? ""}&search={search ?? ""}";
        return await SendWithRetryAsync<PagedResponse<VisaApplicationSummaryResponse>>(url, HttpMethod.Get, ct);
    }

    public async Task<VisaApplicationDetailResponse?> GetVisaApplicationDetailsAsync(
        long id, CancellationToken ct)
    {
        var url = $"api/internal/operations/visas/{id}";
        try
        {
            return await SendWithRetryAsync<VisaApplicationDetailResponse>(url, HttpMethod.Get, ct);
        }
        catch (DownstreamException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    public async Task<PagedResponse<VfsAppointmentSummaryResponse>> GetVfsAppointmentsAsync(
        int page, int pageSize, string? status, string? search, CancellationToken ct)
    {
        var url = $"api/internal/operations/vfs-appointments?page={page}&pageSize={pageSize}&status={status ?? ""}&search={search ?? ""}";
        return await SendWithRetryAsync<PagedResponse<VfsAppointmentSummaryResponse>>(url, HttpMethod.Get, ct);
    }

    public async Task<VfsAppointmentDetailResponse?> GetVfsAppointmentDetailsAsync(
        long id, CancellationToken ct)
    {
        var url = $"api/internal/operations/vfs-appointments/{id}";
        try
        {
            return await SendWithRetryAsync<VfsAppointmentDetailResponse>(url, HttpMethod.Get, ct);
        }
        catch (DownstreamException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    public async Task<PagedResponse<HolidayPackageSummaryResponse>> GetHolidayPackagesAsync(
        int page, int pageSize, string? status, string? search, CancellationToken ct)
    {
        var url = $"api/internal/operations/holiday-packages?page={page}&pageSize={pageSize}&status={status ?? ""}&search={search ?? ""}";
        return await SendWithRetryAsync<PagedResponse<HolidayPackageSummaryResponse>>(url, HttpMethod.Get, ct);
    }

    public async Task<HolidayPackageDetailResponse?> GetHolidayPackageDetailsAsync(
        long id, CancellationToken ct)
    {
        var url = $"api/internal/operations/holiday-packages/{id}";
        try
        {
            return await SendWithRetryAsync<HolidayPackageDetailResponse>(url, HttpMethod.Get, ct);
        }
        catch (DownstreamException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    private void AddFileToMultipart(MultipartFormDataContent multipart, FileStreamInput? file, string name)
    {
        if (file == null || file.Stream == null) return;
        var streamContent = new StreamContent(file.Stream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.ContentType);
        multipart.Add(streamContent, name, file.FileName);
    }

    // ─── Visa Client Actions ───

    public async Task<bool> UpdateVisaIdAsync(long firstApplicantId, string visaAppId, decimal? govtFeeAmount, string? govtFeeTransactionNo, FileStreamInput? govtFeePaymentProof, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, bool isAdditive = false, CancellationToken ct = default)
    {
        var result = await UpdateVisaIdWithResultAsync(
            firstApplicantId, visaAppId, govtFeeAmount, govtFeeTransactionNo, govtFeePaymentProof, govtFees, govtFeeProofs, processedBy, isAdditive, ct);
        return result.Success;
    }

    public async Task<ProcessVisaResult> UpdateVisaIdWithResultAsync(long firstApplicantId, string visaAppId, decimal? govtFeeAmount, string? govtFeeTransactionNo, FileStreamInput? govtFeePaymentProof, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, bool isAdditive = false, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applicants/{firstApplicantId}/update-visa-id";
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(visaAppId), "visaAppId");
        multipart.Add(new StringContent(processedBy.ToString()), "processedBy");
        if (isAdditive)
            multipart.Add(new StringContent("true"), "isAdditive");
        if (govtFeeAmount.HasValue)
            multipart.Add(new StringContent(govtFeeAmount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), "govtFeeAmount");
        if (govtFeeTransactionNo != null)
            multipart.Add(new StringContent(govtFeeTransactionNo), "govtFeeTransactionNo");

        AddFileToMultipart(multipart, govtFeePaymentProof, "govtFeePaymentProof");

        AddGovtFeesToMultipart(multipart, govtFees, govtFeeProofs);

        var response = await _client.PostAsync(url, multipart, ct);
        if (response.IsSuccessStatusCode)
        {
            return new ProcessVisaResult(true, (int)response.StatusCode, null);
        }

        var errMsg = await ReadErrorMessageAsync(response, ct);
        return new ProcessVisaResult(false, (int)response.StatusCode, errMsg ?? $"Sales service returned {(int)response.StatusCode}");
    }

    public async Task<bool> EditVisaIdAsync(long firstApplicantId, string visaAppId, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applicants/{firstApplicantId}/edit-visa-id";
        var response = await _client.PostAsJsonAsync(url, new { visaAppId, processedBy }, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> ApproveVisaAsync(long id, FileStreamInput? visaDoc, string? note, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/approve";
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(processedBy.ToString()), "processedBy");
        if (note != null) multipart.Add(new StringContent(note), "descNote");
        AddFileToMultipart(multipart, visaDoc, "visaDocument");

        var response = await _client.PostAsync(url, multipart, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> MarkVisaRejectPendingAsync(long id, string note, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/reject-pending";
        var response = await _client.PostAsJsonAsync(url, new { descNote = note, processedBy }, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> RejectVisaAsync(long id, FileStreamInput? rejectionDoc, string note, string? refundNote, decimal rejectionFee, decimal? payableAmount, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/reject";
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(processedBy.ToString()), "processedBy");
        multipart.Add(new StringContent(note ?? "Rejected by operational staff"), "descNote");
        if (refundNote != null) multipart.Add(new StringContent(refundNote), "refundNote");
        multipart.Add(new StringContent(rejectionFee.ToString(System.Globalization.CultureInfo.InvariantCulture)), "rejectionFee");
        if (payableAmount.HasValue)
            multipart.Add(new StringContent(payableAmount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), "payableAmount");
        AddFileToMultipart(multipart, rejectionDoc, "rejectionDocument");

        var response = await _client.PostAsync(url, multipart, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> RequestVisaDocumentUpdateAsync(long id, string note, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/request-document-update";
        var response = await _client.PostAsJsonAsync(url, new { requestNote = note, processedBy }, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<OperatorCompleteVisaWorkResult> CompleteOperatorVisaWorkAsync(long id, long processedBy, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/operator-complete";
        var response = await _client.PostAsJsonAsync(url, new { processedBy }, ct);
        if (response.IsSuccessStatusCode)
        {
            return new OperatorCompleteVisaWorkResult(true, (int)response.StatusCode, null);
        }

        var message = await ReadErrorMessageAsync(response, ct);
        return new OperatorCompleteVisaWorkResult(false, (int)response.StatusCode, message ?? $"Sales service returned {(int)response.StatusCode}");
    }

    public async Task<MarkVisaGovtPortalProcessingResult> MarkVisaGovtPortalProcessingAsync(long id, long processedBy, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/govt-portal-processing";
        var response = await _client.PostAsJsonAsync(url, new { processedBy }, ct);
        if (response.IsSuccessStatusCode)
        {
            return new MarkVisaGovtPortalProcessingResult(true, (int)response.StatusCode, null);
        }

        var message = await ReadErrorMessageAsync(response, ct);
        return new MarkVisaGovtPortalProcessingResult(false, (int)response.StatusCode, message ?? $"Sales service returned {(int)response.StatusCode}");
    }

    public async Task<MarkVisaPrintedResult> MarkVisaPrintedAsync(long id, string? note, long processedBy, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/printed";
        var response = await _client.PostAsJsonAsync(url, new { descNote = note, processedBy }, ct);
        if (response.IsSuccessStatusCode)
        {
            return new MarkVisaPrintedResult(true, (int)response.StatusCode, null);
        }

        var message = await ReadErrorMessageAsync(response, ct);
        return new MarkVisaPrintedResult(false, (int)response.StatusCode, message ?? $"Sales service returned {(int)response.StatusCode}");
    }

    public async Task<MarkVisaNeedsCorrectionResult> MarkVisaNeedsCorrectionAsync(long id, string? note, long processedBy, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/needs-correction";
        var response = await _client.PostAsJsonAsync(url, new { descNote = note, processedBy }, ct);
        if (response.IsSuccessStatusCode)
        {
            return new MarkVisaNeedsCorrectionResult(true, (int)response.StatusCode, null);
        }

        var message = await ReadErrorMessageAsync(response, ct);
        return new MarkVisaNeedsCorrectionResult(false, (int)response.StatusCode, message ?? $"Sales service returned {(int)response.StatusCode}");
    }

    public async Task<bool> UpdateVisaPayableAmountAsync(long id, decimal payableAmount, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applications/{id}/payable-amount";
        var response = await _client.PostAsJsonAsync(url, new { payableAmount }, ct);
        return response.IsSuccessStatusCode;
    }

    // ─── VFS Client Actions ───

    public async Task<bool> ProcessVfsAsync(long id, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, bool isAdditive = false, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/vfs-appointments/{id}/process";
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(processedBy.ToString()), "processedBy");
        if (isAdditive)
            multipart.Add(new StringContent("true"), "isAdditive");

        AddGovtFeesToMultipart(multipart, govtFees, govtFeeProofs);

        var response = await _client.PostAsync(url, multipart, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdateVfsScheduleAsync(long id, System.DateTime appointmentDate, string appointmentTime, string? description, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/vfs-appointments/{id}/update";
        var response = await _client.PostAsJsonAsync(url, new { appointmentDate, appointmentTime, description, processedBy }, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdateVfsRefAsync(long id, string vfsAppId, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/vfs-appointments/{id}/update-vfs-ref";
        var response = await _client.PostAsJsonAsync(url, new { vfsAppId, processedBy }, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdateVfsStatusAsync(long id, string status, FileStreamInput? vfsDoc, FileStreamInput? verifiedReceipt, FileStreamInput? rejectedReceipt, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/vfs-appointments/{id}/status";
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(status), "status");
        multipart.Add(new StringContent(processedBy.ToString()), "processedBy");
        AddFileToMultipart(multipart, vfsDoc, "vfsDoc");
        AddFileToMultipart(multipart, verifiedReceipt, "verifiedReceipt");
        AddFileToMultipart(multipart, rejectedReceipt, "rejectedReceipt");

        var response = await _client.PostAsync(url, multipart, ct);
        return response.IsSuccessStatusCode;
    }

    // ─── Holiday Client Actions ───

    public async Task<bool> ProcessHolidayAsync(long id, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/holiday-packages/{id}/process";
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(processedBy.ToString()), "processedBy");

        AddGovtFeesToMultipart(multipart, govtFees, govtFeeProofs);

        var response = await _client.PostAsync(url, multipart, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdateHolidayStatusAsync(long id, string status, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/holiday-packages/{id}/status";
        var response = await _client.PostAsJsonAsync(url, new { status, processedBy }, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UpdateHolidayRefAsync(long id, long processedBy, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/holiday-packages/{id}/update-holiday-id";
        var response = await _client.PostAsJsonAsync(url, new { processedBy }, ct);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> UploadHolidayDocsAsync(long id, List<KeyValuePair<string, FileStreamInput>> documents, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/holiday-packages/{id}/documents";
        using var multipart = new MultipartFormDataContent();
        for (int i = 0; i < documents.Count; i++)
        {
            var kvp = documents[i];
            multipart.Add(new StringContent(kvp.Key), $"Documents[{i}].ServiceName");
            multipart.Add(new StringContent(kvp.Key), $"documents[{i}][serviceName]");
            AddFileToMultipart(multipart, kvp.Value, $"Documents[{i}].File");
        }

        var response = await _client.PostAsync(url, multipart, ct);
        return response.IsSuccessStatusCode;
    }

    private void AddGovtFeesToMultipart(MultipartFormDataContent multipart, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs)
    {
        for (int i = 0; i < govtFees.Count; i++)
        {
            var kvp = govtFees[i];
            multipart.Add(new StringContent(kvp.Value), kvp.Key);

            var match = System.Text.RegularExpressions.Regex.Match(kvp.Key, @"govt_fees\[(\d+)\]\[([^\]]+)\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success)
            {
                var idx = match.Groups[1].Value;
                var prop = match.Groups[2].Value.ToLower();
                string canonicalProp = prop switch
                {
                    "amount" => "Amount",
                    "supplier_id" or "supplierid" => "SupplierId",
                    "supplier_name" or "suppliername" => "SupplierName",
                    "source_bank_id" or "sourcebankid" => "SourceBankId",
                    "source_bank_name" or "sourcebankname" => "SourceBankName",
                    "pay_immediately_from_bank" or "payimmediatelyfrombank" => "PayImmediatelyFromBank",
                    "transaction_no" or "transactionno" => "TransactionNo",
                    "govt_fee_description" or "govtfeedescription" or "description" => "GovtFeeDescription",
                    "existing_payment_proof" or "existingpaymentproof" => "ExistingPaymentProof",
                    "row_key" or "rowkey" => "RowKey",
                    _ => prop
                };
                multipart.Add(new StringContent(kvp.Value), $"GovtFees[{idx}].{canonicalProp}");
            }
        }

        for (int i = 0; i < govtFeeProofs.Count; i++)
        {
            var proof = govtFeeProofs[i];
            AddFileToMultipart(multipart, proof, $"GovtFees[{i}].PaymentProof");
            AddFileToMultipart(multipart, proof, $"govt_fees[{i}][payment_proof]");
        }
    }

    public async Task<List<SupplierResponse>> GetSuppliersAsync(CancellationToken ct)
    {
        try
        {
            var directRes = await _client.GetFromJsonAsync<List<SupplierResponse>>($"{_accountsBaseUrl}/api/Supplier?activeOnly=true", ct);
            if (directRes != null && directRes.Count > 0) return directRes;
        }
        catch { }

        try
        {
            return await SendWithRetryAsync<List<SupplierResponse>>("api/internal/operations/suppliers", HttpMethod.Get, ct) ?? new List<SupplierResponse>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch suppliers from sales service.");
            return new List<SupplierResponse>();
        }
    }

    public async Task<List<OperationsBankResponse>> GetOperationsBanksAsync(CancellationToken ct)
    {
        try
        {
            return await SendWithRetryAsync<List<OperationsBankResponse>>("api/internal/operations/banks/operations", HttpMethod.Get, ct)
                ?? new List<OperationsBankResponse>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch operations banks from sales service.");
            return new List<OperationsBankResponse>();
        }
    }

    private async Task<bool> CloseBookingOperationAsync(string serviceType, long id, CancellationToken ct)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/bookings/{serviceType}/{id}/operation-closed";
        var response = await _client.PostAsJsonAsync(url, new { operationClosed = true }, ct);
        return response.IsSuccessStatusCode;
    }

    public Task<bool> CloseVisaOperationAsync(long id, CancellationToken ct = default)
        => CloseBookingOperationAsync("visa", id, ct);

    public Task<bool> CloseVfsOperationAsync(long id, CancellationToken ct = default)
        => CloseBookingOperationAsync("vfs", id, ct);

    public Task<bool> CloseHolidayOperationAsync(long id, CancellationToken ct = default)
        => CloseBookingOperationAsync("holiday", id, ct);

    public async Task<DealCancelExecutionResult> ExecuteDealCancelAsync(string serviceType, long id, long processedByUserId, string? reason, decimal additionalDeduction = 0m, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var normType = serviceType.Trim().ToLowerInvariant() switch
        {
            "visa" or "visas" => "visa",
            "vfs" => "vfs",
            "holiday" or "holidays" => "holiday",
            _ => serviceType.Trim().ToLowerInvariant()
        };

        var url = $"api/internal/operations/bookings/{normType}/{id}/deal-cancel";
        var response = await _client.PostAsJsonAsync(url, new { processedByUserId, reason, additionalDeduction }, ct);
        if (response.IsSuccessStatusCode)
        {
            decimal approvedSupplierCost = 0m;
            decimal recreditedAmount = 0m;
            decimal appliedAdditionalDeduction = 0m;
            try
            {
                var okObj = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken: ct);
                if (okObj.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    if (okObj.TryGetProperty("approvedSupplierCost", out var supProp) && supProp.TryGetDecimal(out var supVal))
                        approvedSupplierCost = supVal;
                    if (okObj.TryGetProperty("recreditedAmount", out var recProp) && recProp.TryGetDecimal(out var recVal))
                        recreditedAmount = recVal;
                    if (okObj.TryGetProperty("additionalDeduction", out var dedProp) && dedProp.TryGetDecimal(out var dedVal))
                        appliedAdditionalDeduction = dedVal;
                }
            }
            catch { }

            return new DealCancelExecutionResult(true, (int)response.StatusCode, null, approvedSupplierCost, recreditedAmount, appliedAdditionalDeduction);
        }

        var message = await ReadErrorMessageAsync(response, ct);
        return new DealCancelExecutionResult(false, (int)response.StatusCode, message ?? $"Sales service returned {(int)response.StatusCode}");
    }

    private static async Task<string?> ReadErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var raw = (await response.Content.ReadAsStringAsync(ct)).Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                var errObj = doc.RootElement;
                if (errObj.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    if (errObj.TryGetProperty("message", out var msgProp) || errObj.TryGetProperty("Message", out msgProp))
                        return msgProp.GetString();
                    if (errObj.TryGetProperty("detail", out var detProp) || errObj.TryGetProperty("Detail", out detProp))
                        return detProp.GetString();
                    if (errObj.TryGetProperty("errors", out var errsProp) && errsProp.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        foreach (var prop in errsProp.EnumerateObject())
                        {
                            if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                            {
                                foreach (var item in prop.Value.EnumerateArray())
                                {
                                    var s = item.GetString();
                                    if (!string.IsNullOrWhiteSpace(s)) return s;
                                }
                            }
                        }
                    }
                    if (errObj.TryGetProperty("title", out var titleProp) || errObj.TryGetProperty("Title", out titleProp))
                        return titleProp.GetString();
                }
                else if (errObj.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    return errObj.GetString();
                }
            }
            catch
            {
                // Plain text response (e.g. BadRequest("..."))
                return raw.Trim('"');
            }
        }
        catch { }

        return null;
    }

    public async Task<bool> UpdateApplicantDetailsAsync(long applicantId, UpdateVisaApplicantDetailsRequest request, CancellationToken ct)
    {
        var result = await UpdateApplicantDetailsWithResultAsync(applicantId, request, ct);
        return result.Success;
    }

    public async Task<UpdateApplicantDetailsResult> UpdateApplicantDetailsWithResultAsync(
        long applicantId,
        UpdateVisaApplicantDetailsRequest request,
        CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applicants/{applicantId}";
        var response = await _client.PutAsJsonAsync(url, request, ct);
        if (!response.IsSuccessStatusCode)
        {
            return new UpdateApplicantDetailsResult(false);
        }

        long? visaApplicationId = null;
        try
        {
            var okObj = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken: ct);
            if (okObj.ValueKind == System.Text.Json.JsonValueKind.Object &&
                okObj.TryGetProperty("salesVisaApplicationId", out var visaProp) &&
                visaProp.TryGetInt64(out var parsedId) &&
                parsedId > 0)
            {
                visaApplicationId = parsedId;
            }
        }
        catch { }

        return new UpdateApplicantDetailsResult(true, visaApplicationId);
    }

    public async Task<ApplicantPassportScanResult> ScanApplicantPassportAsync(long applicantId, CancellationToken ct = default)
    {
        AddCorrelationIdHeader();
        var url = $"api/internal/operations/sales-visa/applicants/{applicantId}/scan-passport";
        var response = await _client.PostAsync(url, content: null, ct);
        if (!response.IsSuccessStatusCode)
        {
            var errMsg = await ReadErrorMessageAsync(response, ct);
            return new ApplicantPassportScanResult(
                false,
                (int)response.StatusCode,
                string.IsNullOrWhiteSpace(errMsg) ? "Failed to scan applicant passport copy." : errMsg);
        }

        var data = await response.Content.ReadFromJsonAsync<ApplicantPassportOcrResponse>(cancellationToken: ct);
        return data == null
            ? new ApplicantPassportScanResult(false, 502, "Passport scanner returned an empty response.")
            : new ApplicantPassportScanResult(true, (int)response.StatusCode, null, data);
    }

    public async Task<IReadOnlyList<BatchProcessingStatusItem>> GetBatchProcessingStatusesAsync(
        IReadOnlyList<BatchProcessingStatusLookupItem> items,
        CancellationToken ct = default)
    {
        if (items == null || items.Count == 0)
            return System.Array.Empty<BatchProcessingStatusItem>();

        AddCorrelationIdHeader();
        var response = await _client.PostAsJsonAsync("api/internal/operations/batch-processing-statuses", items, ct);
        if (!response.IsSuccessStatusCode)
            return System.Array.Empty<BatchProcessingStatusItem>();

        var result = await response.Content.ReadFromJsonAsync<List<BatchProcessingStatusItem>>(cancellationToken: ct);
        return result ?? new List<BatchProcessingStatusItem>();
    }

    public async Task<IReadOnlyList<long>> SearchVisaIdsByPassportAsync(
        string query,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return System.Array.Empty<long>();

        AddCorrelationIdHeader();
        var url = $"api/internal/operations/visas/search-ids-by-passport?query={System.Uri.EscapeDataString(query.Trim())}";
        var response = await _client.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            return System.Array.Empty<long>();

        var result = await response.Content.ReadFromJsonAsync<List<long>>(cancellationToken: ct);
        return result ?? new List<long>();
    }

}