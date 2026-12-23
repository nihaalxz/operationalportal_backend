using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent.AI;

public sealed class VisaOllamaConcurrencyGate
{
    public SemaphoreSlim Gate { get; }

    public VisaOllamaConcurrencyGate(IOptions<VisaAgentOptions> options)
    {
        var max = Math.Clamp(options.Value.Ollama.MaxConcurrentRequests, 1, 8);
        Gate = new SemaphoreSlim(max, max);
    }
}

public sealed class OllamaVisaService : IVisaAiService
{
    public const string HttpClientName = "VisaAgentOllama";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<VisaAgentOptions> _optionsMonitor;
    private readonly VisaOllamaConcurrencyGate _concurrencyGate;
    private readonly ILogger<OllamaVisaService> _logger;

    public OllamaVisaService(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<VisaAgentOptions> optionsMonitor,
        VisaOllamaConcurrencyGate concurrencyGate,
        ILogger<OllamaVisaService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _optionsMonitor = optionsMonitor;
        _concurrencyGate = concurrencyGate;
        _logger = logger;
    }

    public async Task<VisaAgentTestConnectionResponse> CheckConnectivityAsync(CancellationToken ct = default)
    {
        var opts = _optionsMonitor.CurrentValue;
        var baseUrl = NormalizeBaseUrl(opts.Ollama.BaseUrl);
        var configuredModel = string.IsNullOrWhiteSpace(opts.Ollama.Model) ? "gemma4:e2b" : opts.Ollama.Model.Trim();
        var sw = Stopwatch.StartNew();

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Min(opts.Ollama.TimeoutSeconds, 10)));

            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/tags");
            using var resp = await client.SendAsync(req, timeoutCts.Token);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
            {
                return new VisaAgentTestConnectionResponse(
                    Success: false,
                    AgentEnabled: opts.Enabled,
                    OllamaReachable: false,
                    ConfiguredModel: configuredModel,
                    ConfiguredModelAvailable: false,
                    AvailableModels: Array.Empty<string>(),
                    LatencyMs: sw.ElapsedMilliseconds,
                    Message: $"Ollama returned HTTP {(int)resp.StatusCode}.",
                    CheckedAtUtc: DateTime.UtcNow
                );
            }

            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            var models = ParseModels(json);
            var modelAvailable = IsModelPresent(configuredModel, models);

            var msg = !modelAvailable
                ? $"Ollama is reachable, but configured model '{configuredModel}' is not installed."
                : opts.Enabled
                    ? $"Connected to Ollama; model '{configuredModel}' is ready."
                    : $"Ollama is reachable and model '{configuredModel}' is ready (Visa Agent is currently disabled in configuration).";

            return new VisaAgentTestConnectionResponse(
                Success: modelAvailable,
                AgentEnabled: opts.Enabled,
                OllamaReachable: true,
                ConfiguredModel: configuredModel,
                ConfiguredModelAvailable: modelAvailable,
                AvailableModels: models,
                LatencyMs: sw.ElapsedMilliseconds,
                Message: msg,
                CheckedAtUtc: DateTime.UtcNow
            );
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new VisaAgentTestConnectionResponse(
                Success: false,
                AgentEnabled: opts.Enabled,
                OllamaReachable: false,
                ConfiguredModel: configuredModel,
                ConfiguredModelAvailable: false,
                AvailableModels: Array.Empty<string>(),
                LatencyMs: sw.ElapsedMilliseconds,
                Message: "Timed out while checking Ollama connectivity.",
                CheckedAtUtc: DateTime.UtcNow
            );
        }
        catch (Exception ex)
        {
            sw.Stop();
            var safeMsg = VisaSensitiveDataRedactor.RedactAndTruncate(ex.Message, 200);
            _logger.LogWarning("Ollama connectivity check failed: {Reason}", safeMsg);

            return new VisaAgentTestConnectionResponse(
                Success: false,
                AgentEnabled: opts.Enabled,
                OllamaReachable: false,
                ConfiguredModel: configuredModel,
                ConfiguredModelAvailable: false,
                AvailableModels: Array.Empty<string>(),
                LatencyMs: sw.ElapsedMilliseconds,
                Message: $"Unable to reach Ollama: {safeMsg}",
                CheckedAtUtc: DateTime.UtcNow
            );
        }
    }

    public async Task<VisaAiInterpretationResult> InterpretVisaOutcomeAsync(
        VisaAiInterpretationRequest request,
        CancellationToken ct = default)
    {
        var opts = _optionsMonitor.CurrentValue;
        if (!opts.Enabled)
        {
            return GracefulFailure("Visa AI agent is disabled in configuration.", aiUsed: false);
        }

        if (string.IsNullOrWhiteSpace(request.UntrustedContent))
        {
            return GracefulFailure("No content was provided for visa interpretation.", aiUsed: false);
        }

        var timeoutSec = Math.Clamp(opts.Ollama.TimeoutSeconds, 5, 600);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        bool lockAcquired = false;
        try
        {
            await _concurrencyGate.Gate.WaitAsync(timeoutCts.Token);
            lockAcquired = true;

            var baseUrl = NormalizeBaseUrl(opts.Ollama.BaseUrl);
            var configuredModel = string.IsNullOrWhiteSpace(opts.Ollama.Model) ? "gemma4:e2b" : opts.Ollama.Model.Trim();
            var client = _httpClientFactory.CreateClient(HttpClientName);

            using var tagsReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/tags");
            using var tagsResp = await client.SendAsync(tagsReq, timeoutCts.Token);
            if (!tagsResp.IsSuccessStatusCode)
            {
                return GracefulFailure($"Ollama unavailable (HTTP {(int)tagsResp.StatusCode}).", aiUsed: false);
            }

            var tagsJson = await tagsResp.Content.ReadAsStringAsync(timeoutCts.Token);
            var models = ParseModels(tagsJson);
            if (!IsModelPresent(configuredModel, models))
            {
                return GracefulFailure($"Configured model '{configuredModel}' is not available on Ollama.", aiUsed: false);
            }

            var userPrompt = VisaPromptBuilder.BuildUserPrompt(request, Math.Max(1000, opts.Ollama.ContextLength - 512));
            var payload = new
            {
                model = configuredModel,
                stream = false,
                format = "json",
                keep_alive = "10m",
                options = new
                {
                    temperature = opts.Ollama.Temperature,
                    num_ctx = opts.Ollama.ContextLength
                },
                messages = new[]
                {
                    new { role = "system", content = VisaPromptBuilder.SystemPrompt },
                    new { role = "user", content = userPrompt }
                }
            };

            using var chatReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/chat")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };

            using var chatResp = await client.SendAsync(chatReq, timeoutCts.Token);
            var rawChat = await chatResp.Content.ReadAsStringAsync(timeoutCts.Token);
            if (!chatResp.IsSuccessStatusCode)
            {
                var safeErr = VisaSensitiveDataRedactor.RedactAndTruncate(rawChat, 250);
                return GracefulFailure($"Ollama chat error ({(int)chatResp.StatusCode}): {safeErr}", aiUsed: true);
            }

            using var chatDoc = JsonDocument.Parse(rawChat);
            var contentText = chatDoc.RootElement
                .GetProperty("message")
                .GetProperty("content")
                .GetString();

            var (isValid, validated) = VisaResultValidator.ValidateRawJson(contentText);
            if (!isValid)
            {
                _logger.LogWarning(
                    "Visa AI returned invalid JSON schema for {ServiceType}#{EntityId}: {Reason}",
                    request.ServiceType, request.EntityId, validated.FailureReason);
            }

            return validated;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Visa AI inference timed out after {TimeoutSeconds}s for {ServiceType}#{EntityId}",
                timeoutSec, request.ServiceType, request.EntityId);
            return GracefulFailure($"Ollama inference timed out after {timeoutSec}s.", aiUsed: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var safeErr = VisaSensitiveDataRedactor.RedactAndTruncate(ex.Message, 250);
            _logger.LogWarning("Visa AI inference failed for {ServiceType}#{EntityId}: {Reason}",
                request.ServiceType, request.EntityId, safeErr);
            return GracefulFailure($"Ollama inference failed: {safeErr}", aiUsed: false);
        }
        finally
        {
            if (lockAcquired)
            {
                _concurrencyGate.Gate.Release();
            }
        }
    }

    private static string NormalizeBaseUrl(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? "http://localhost:11434" : raw.Trim().TrimEnd('/');

    private static List<string> ParseModels(string json)
    {
        var list = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name))
                        list.Add(name.Trim());
                }
            }
        }
        catch
        {
            // Return empty list if response wasn't expected tags schema
        }
        return list;
    }

    private static bool IsModelPresent(string configuredModel, IReadOnlyList<string> available) =>
        available.Any(m =>
            m.Equals(configuredModel, StringComparison.OrdinalIgnoreCase) ||
            (!configuredModel.Contains(':') && m.StartsWith(configuredModel + ":", StringComparison.OrdinalIgnoreCase)));

    private static VisaAiInterpretationResult GracefulFailure(string reason, bool aiUsed) => new(
        Success: false,
        AiUsed: aiUsed,
        DetectedStatus: "Unknown",
        RecommendedAction: "FlagManualReview",
        GovApplicationNo: null,
        ApplicantName: null,
        ConfidenceScore: 0m,
        Summary: reason,
        MissingRequirements: Array.Empty<string>(),
        FailureReason: reason
    );

    public async Task<InternalVisaAssistantCompletionResponse> CompleteSalesAssistantTurnAsync(
        InternalVisaAssistantCompletionRequest request,
        CancellationToken ct = default)
    {
        var opts = _optionsMonitor.CurrentValue;
        var configuredModel = string.IsNullOrWhiteSpace(opts.Ollama.Model) ? "gemma4:e2b" : opts.Ollama.Model.Trim();
        var sw = Stopwatch.StartNew();

        if (!opts.Enabled && !opts.SalesAssistant.Enabled)
        {
            sw.Stop();
            return new InternalVisaAssistantCompletionResponse(
                false, false, configuredModel, string.Empty,
                "Sales conversational AI is disabled in configuration.", sw.ElapsedMilliseconds);
        }

        if (string.IsNullOrWhiteSpace(request.SystemPrompt) || request.Messages is null || request.Messages.Count == 0)
        {
            sw.Stop();
            return new InternalVisaAssistantCompletionResponse(
                false, false, configuredModel, string.Empty,
                "Prompt and messages are required.", sw.ElapsedMilliseconds);
        }

        var timeoutSec = Math.Clamp(Math.Min(opts.Ollama.TimeoutSeconds, opts.SalesAssistant.TimeoutSeconds), 5, 180);
        var maxChars = Math.Clamp(opts.SalesAssistant.MaxPromptChars, 500, 16000);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        bool lockAcquired = false;
        try
        {
            await _concurrencyGate.Gate.WaitAsync(timeoutCts.Token);
            lockAcquired = true;

            var baseUrl = NormalizeBaseUrl(opts.Ollama.BaseUrl);
            var client = _httpClientFactory.CreateClient(HttpClientName);

            using var tagsReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/tags");
            using var tagsResp = await client.SendAsync(tagsReq, timeoutCts.Token);
            if (!tagsResp.IsSuccessStatusCode)
            {
                sw.Stop();
                return new InternalVisaAssistantCompletionResponse(
                    false, false, configuredModel, string.Empty,
                    $"Ollama unavailable (HTTP {(int)tagsResp.StatusCode}).", sw.ElapsedMilliseconds);
            }

            var tagsJson = await tagsResp.Content.ReadAsStringAsync(timeoutCts.Token);
            var models = ParseModels(tagsJson);
            if (!IsModelPresent(configuredModel, models))
            {
                sw.Stop();
                return new InternalVisaAssistantCompletionResponse(
                    false, false, configuredModel, string.Empty,
                    $"Configured model '{configuredModel}' is not available on Ollama.", sw.ElapsedMilliseconds);
            }

            var sanitizedMessages = new List<object>
            {
                new { role = "system", content = VisaSensitiveDataRedactor.RedactAndTruncate(request.SystemPrompt, maxChars) }
            };

            foreach (var msg in request.Messages.TakeLast(12))
            {
                var role = string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                    ? "assistant"
                    : "user";
                var safeContent = VisaSensitiveDataRedactor.RedactAndTruncate(msg.Content, maxChars);
                if (!string.IsNullOrWhiteSpace(safeContent))
                {
                    sanitizedMessages.Add(new { role, content = safeContent });
                }
            }

            object payload = request.ExpectJson
                ? new
                {
                    model = configuredModel,
                    stream = false,
                    format = "json",
                    keep_alive = "10m",
                    options = new
                    {
                        temperature = opts.Ollama.Temperature,
                        num_ctx = opts.Ollama.ContextLength
                    },
                    messages = sanitizedMessages
                }
                : new
                {
                    model = configuredModel,
                    stream = false,
                    keep_alive = "10m",
                    options = new
                    {
                        temperature = opts.Ollama.Temperature,
                        num_ctx = opts.Ollama.ContextLength
                    },
                    messages = sanitizedMessages
                };

            using var chatReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/chat")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };

            using var chatResp = await client.SendAsync(chatReq, timeoutCts.Token);
            var rawChat = await chatResp.Content.ReadAsStringAsync(timeoutCts.Token);
            sw.Stop();

            if (!chatResp.IsSuccessStatusCode)
            {
                var safeErr = VisaSensitiveDataRedactor.RedactAndTruncate(rawChat, 250);
                return new InternalVisaAssistantCompletionResponse(
                    false, true, configuredModel, string.Empty,
                    $"Ollama chat error ({(int)chatResp.StatusCode}): {safeErr}", sw.ElapsedMilliseconds);
            }

            using var chatDoc = JsonDocument.Parse(rawChat);
            var contentText = chatDoc.RootElement
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? string.Empty;

            return new InternalVisaAssistantCompletionResponse(
                true, true, configuredModel, contentText, null, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogWarning("Sales AI assistant Ollama inference timed out after {TimeoutSeconds}s", timeoutSec);
            return new InternalVisaAssistantCompletionResponse(
                false, true, configuredModel, string.Empty,
                $"Ollama inference timed out after {timeoutSec}s.", sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            var safeErr = VisaSensitiveDataRedactor.RedactAndTruncate(ex.Message, 250);
            _logger.LogWarning("Sales AI assistant Ollama inference failed: {Reason}", safeErr);
            return new InternalVisaAssistantCompletionResponse(
                false, false, configuredModel, string.Empty,
                $"Ollama inference failed: {safeErr}", sw.ElapsedMilliseconds);
        }
        finally
        {
            if (lockAcquired)
            {
                _concurrencyGate.Gate.Release();
            }
        }
    }
}
