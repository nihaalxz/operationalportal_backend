using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Route("api/leave-requests")]
[Authorize(Policy = "OperationalPortalAccess")]
public sealed class LeaveRequestsController : ControllerBase
{
    private const string DefaultHrBaseUrl = "http://localhost:5030";
    private const string DefaultSyncKey = "730f173df8e40c2284961c1b7e1333610f4158e2a2954fc3c2cfd908b43ffb5b";
    private const string DefaultAccountsBaseUrl = "http://localhost:5028";
    private const string DefaultAccountsApiKey = "tx_secure_service_key_999_32chars_long";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly IOperationalDbContext _db;

    public LeaveRequestsController(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        IOperationalDbContext db)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _db = db;
    }

    [HttpGet("my-wallet")]
    public async Task<IActionResult> GetMySalaryWallet(CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);

        var baseUrl = _configuration["AccountsPortal:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = DefaultAccountsBaseUrl;
        var apiKey = _configuration["AccountsPortal:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey)) apiKey = DefaultAccountsApiKey;

        using var client = _httpClientFactory.CreateClient();
        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.Add("X-OPS-KEY", apiKey);

        var qs = $"portalType=Operational&portalUserId={userId}" +
                 (string.IsNullOrWhiteSpace(user?.Email) ? string.Empty : $"&email={Uri.EscapeDataString(user.Email)}");
        var res = await client.GetAsync($"api/public/payroll/staff-wallet?{qs}", ct);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
            return NotFound(new { Message = "No salary profile configured yet." });

        return await ForwardJsonResponseAsync(res, ct);
    }

    [HttpGet]
    public async Task<IActionResult> GetMyLeaveRequests(CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);

        using var client = CreateHrClient();
        var qs = $"portalType=Operational&portalUserId={userId}" +
                 (string.IsNullOrWhiteSpace(user?.Email) ? string.Empty : $"&staffEmail={Uri.EscapeDataString(user.Email)}");
        var res = await client.GetAsync($"api/internal/leave-requests?{qs}", ct);
        return await ForwardJsonResponseAsync(res, ct);
    }

    [HttpPost]
    [RequestSizeLimit(25 * 1024 * 1024)]
    public async Task<IActionResult> SubmitLeaveRequest(
        [FromForm] string leaveType,
        [FromForm] string durationType,
        [FromForm] string? halfDaySession,
        [FromForm] DateTime startDate,
        [FromForm] DateTime? endDate,
        [FromForm] decimal? totalDays,
        [FromForm] string description,
        [FromForm] List<IFormFile>? proofs,
        CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        var staffName = user?.Name
            ?? User.FindFirstValue(ClaimTypes.Name)
            ?? User.FindFirstValue("name")
            ?? $"Operational Staff #{userId}";
        var staffEmail = user?.Email
            ?? User.FindFirstValue(ClaimTypes.Email)
            ?? User.FindFirstValue("email")
            ?? string.Empty;

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("Operational"), "portalType");
        form.Add(new StringContent(userId.ToString()), "portalUserId");
        form.Add(new StringContent(staffName), "staffName");
        form.Add(new StringContent(staffEmail), "staffEmail");
        form.Add(new StringContent(leaveType ?? string.Empty), "leaveType");
        form.Add(new StringContent(durationType ?? string.Empty), "durationType");
        if (!string.IsNullOrWhiteSpace(halfDaySession))
            form.Add(new StringContent(halfDaySession), "halfDaySession");
        form.Add(new StringContent(startDate.ToString("yyyy-MM-dd")), "startDate");
        if (endDate.HasValue)
            form.Add(new StringContent(endDate.Value.ToString("yyyy-MM-dd")), "endDate");
        if (totalDays.HasValue)
            form.Add(new StringContent(totalDays.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), "totalDays");
        form.Add(new StringContent(description ?? string.Empty), "description");

        var disposables = new List<IDisposable>();
        try
        {
            if (proofs != null)
            {
                foreach (var file in proofs)
                {
                    if (file == null || file.Length <= 0) continue;
                    var stream = file.OpenReadStream();
                    disposables.Add(stream);
                    var content = new StreamContent(stream);
                    content.Headers.ContentType = new MediaTypeHeaderValue(
                        string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType);
                    form.Add(content, "proofs", file.FileName);
                }
            }

            using var client = CreateHrClient();
            var res = await client.PostAsync("api/internal/leave-requests", form, ct);
            return await ForwardJsonResponseAsync(res, ct);
        }
        finally
        {
            foreach (var d in disposables) d.Dispose();
        }
    }

    [HttpPut("{id:long}/cancel")]
    public async Task<IActionResult> CancelLeaveRequest([FromRoute] long id, CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);

        using var client = CreateHrClient();
        var res = await client.PutAsJsonAsync(
            $"api/internal/leave-requests/{id}/cancel",
            new { portalType = "Operational", portalUserId = userId, staffEmail = user?.Email },
            ct);
        return await ForwardJsonResponseAsync(res, ct);
    }

    [HttpGet("{id:long}/proofs/{proofId:long}")]
    public async Task<IActionResult> ViewProof([FromRoute] long id, [FromRoute] long proofId, CancellationToken ct = default)
    {
        using var client = CreateHrClient();
        var res = await client.GetAsync($"api/internal/leave-requests/{id}/proofs/{proofId}", ct);
        if (!res.IsSuccessStatusCode)
            return StatusCode((int)res.StatusCode);

        var bytes = await res.Content.ReadAsByteArrayAsync(ct);
        var contentType = res.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        var fileName = res.Content.Headers.ContentDisposition?.FileNameStar
            ?? res.Content.Headers.ContentDisposition?.FileName?.Trim('"')
            ?? $"proof-{proofId}";
        Response.Headers.Append("Content-Disposition", $"inline; filename=\"{fileName}\"");
        return File(bytes, contentType);
    }

    private long GetCurrentUserId()
    {
        var subClaim = User.FindFirstValue(ClaimTypes.NameIdentifier)
                       ?? User.FindFirstValue("sub")
                       ?? User.FindFirstValue("id")
                       ?? User.FindFirstValue("userId");

        return long.TryParse(subClaim, out var userId) ? userId : 0;
    }

    private HttpClient CreateHrClient()
    {
        var baseUrl = _configuration["HrPortal:BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = DefaultHrBaseUrl;
        var syncKey = _configuration["HrPortal:SyncKey"];
        if (string.IsNullOrWhiteSpace(syncKey)) syncKey = DefaultSyncKey;

        var client = _httpClientFactory.CreateClient();
        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Add("X-SYNC-KEY", syncKey);
        return client;
    }

    private async Task<IActionResult> ForwardJsonResponseAsync(HttpResponseMessage res, CancellationToken ct)
    {
        var raw = await res.Content.ReadAsStringAsync(ct);
        if (res.IsSuccessStatusCode)
        {
            if (string.IsNullOrWhiteSpace(raw)) return Ok();
            return Content(raw, "application/json");
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            return StatusCode((int)res.StatusCode, doc.RootElement.Clone());
        }
        catch
        {
            return StatusCode((int)res.StatusCode, new { Message = string.IsNullOrWhiteSpace(raw) ? $"Upstream returned HTTP {(int)res.StatusCode}" : raw });
        }
    }
}
