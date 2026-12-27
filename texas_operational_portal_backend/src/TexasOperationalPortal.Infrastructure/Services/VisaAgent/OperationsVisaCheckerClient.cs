using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.VisaAgent;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

/// <summary>
/// Internal HTTP client calling texas-visa-checker (/internal/visa-check) from Operations.
/// Never logs raw passport numbers or DOBs and fails closed when unconfigured.
/// </summary>
public sealed class OperationsVisaCheckerClient : IOperationsVisaCheckerClient
{
    public const string HttpClientName = "OperationsVisaCheckerClient";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<VisaAgentOptions> _options;
    private readonly ILogger<OperationsVisaCheckerClient> _logger;
    private readonly IVisaAgentSettingsService? _settingsService;

    public OperationsVisaCheckerClient(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<VisaAgentOptions> options,
        ILogger<OperationsVisaCheckerClient> logger,
        IVisaAgentSettingsService? settingsService = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
        _settingsService = settingsService;
    }

    public async Task<OperationsVisaCheckResponse> CheckLiveAsync(
        OperationsVisaCheckRequest request,
        CancellationToken ct = default)
    {
        var syncOpts = _settingsService != null
            ? (await _settingsService.GetEffectiveOptionsAsync(ct)).PortalSync
            : _options.CurrentValue.PortalSync;
        var baseUrl = syncOpts.LiveCheckerBaseUrl?.Trim().TrimEnd('/');
        var apiKey = syncOpts.LiveCheckerApiKey;

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
        {
            return new OperationsVisaCheckResponse(
                false, "VerificationRequired", null, null,
                "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                DateTime.UtcNow, 0, true, false,
                "CHECKER_CREDENTIALS_MISSING",
                "Operations live visa checker BaseUrl or ApiKey is not configured.");
        }

        var timeoutSec = Math.Clamp(syncOpts.LiveCheckerTimeoutSeconds, 10, 300);

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/internal/visa-check");
            req.Headers.Add("X-INTERNAL-KEY", apiKey);
            req.Content = JsonContent.Create(request);

            using var resp = await client.SendAsync(req, timeoutCts.Token);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new OperationsVisaCheckResponse(
                    false, "RateLimited", null, null,
                    "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                    DateTime.UtcNow, 0, false, false, "RATE_LIMITED",
                    "Government visa portal rate-limited requests.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Operations visa checker HTTP {StatusCode} for {AppRef}",
                    (int)resp.StatusCode, request.ApplicationReference);
                return new OperationsVisaCheckResponse(
                    false, "WebsiteUnavailable", null, null,
                    "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                    DateTime.UtcNow, 0, false, false, $"HTTP_{(int)resp.StatusCode}",
                    $"Visa checker returned HTTP {(int)resp.StatusCode}.");
            }

            var parsed = await resp.Content.ReadFromJsonAsync<OperationsVisaCheckResponse>(JsonOptions, timeoutCts.Token);
            return parsed ?? new OperationsVisaCheckResponse(
                false, "UnrecognizedResponse", null, null,
                "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                DateTime.UtcNow, 0, false, false, "EMPTY_RESPONSE",
                "Visa checker returned an empty payload.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new OperationsVisaCheckResponse(
                false, "Timeout", null, null,
                "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                DateTime.UtcNow, timeoutSec * 1000L, false, false, "TIMEOUT",
                $"Visa checker timed out after {timeoutSec}s.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Operations visa checker connection error for {AppRef}", request.ApplicationReference);
            return new OperationsVisaCheckResponse(
                false, "WebsiteUnavailable", null, null,
                "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                DateTime.UtcNow, 0, false, false, "CONNECTION_ERROR",
                "Unable to reach visa checker service.");
        }
    }
}
