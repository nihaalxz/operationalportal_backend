using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using TexasOperationalPortal.Application.Common.Interfaces.Email;
using TexasOperationalPortal.Contracts.Email;

namespace TexasOperationalPortal.Infrastructure.Services.Email;

public sealed class OllamaEmailDraftService : IAiEmailDraftService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;

    public OllamaEmailDraftService(IHttpClientFactory httpClientFactory, IConfiguration config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
    }

    private string BaseUrl =>
        (_config["AiEmail:Ollama:BaseUrl"] ?? "http://localhost:11434").TrimEnd('/');

    private string ConfiguredModel =>
        string.IsNullOrWhiteSpace(_config["AiEmail:Ollama:Model"]) ? "llama3.2" : _config["AiEmail:Ollama:Model"]!.Trim();

    private int TimeoutSeconds =>
        int.TryParse(_config["AiEmail:Ollama:TimeoutSeconds"], out var t) && t > 0 ? t : 180;

    private HttpClient CreateClient(int timeoutSec)
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(timeoutSec);
        var apiKey = _config["AiEmail:Ollama:ApiKey"];
        if (!string.IsNullOrWhiteSpace(apiKey))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return client;
    }

    public async Task<AiEmailStatusResponse> GetStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var models = await FetchAvailableModelsAsync(ct);
            var activeModel = ResolveModel(null, models);
            return new AiEmailStatusResponse(
                IsAvailable: models.Count > 0,
                Endpoint: BaseUrl,
                ConfiguredModel: activeModel,
                AvailableModels: models,
                Error: models.Count == 0
                    ? "Texas AI is running, but no AI model is installed yet."
                    : null
            );
        }
        catch (Exception ex)
        {
            return new AiEmailStatusResponse(
                IsAvailable: false,
                Endpoint: BaseUrl,
                ConfiguredModel: "Texas AI",
                AvailableModels: Array.Empty<string>(),
                Error: $"Cannot reach Texas AI: {ex.Message}"
            );
        }
    }

    public async Task<AiDraftEmailResponse> GenerateDraftAsync(
        AiDraftEmailRequest request,
        string? defaultSenderName = null,
        CancellationToken ct = default)
    {
        var mode = (request.Mode ?? "draft").Trim().ToLowerInvariant();
        if (mode is "draft" or "reply" && string.IsNullOrWhiteSpace(request.Prompt))
            throw new InvalidOperationException("Please enter a short prompt describing what you want the email to say.");

        if (mode is "polish" or "shorten" or "grammar" or "translate_ar" or "translate_en"
            && string.IsNullOrWhiteSpace(request.CurrentBody))
        {
            throw new InvalidOperationException("Please write some email text first before using rewrite or translate.");
        }

        List<string> models;
        try
        {
            models = await FetchAvailableModelsAsync(ct);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Texas AI is currently unavailable. Please ensure the AI service is running. Details: {ex.Message}");
        }

        if (models.Count == 0)
            throw new InvalidOperationException("No Texas AI models are installed on the AI server.");

        var modelToUse = ResolveModel(request.Model, models);
        var sender = string.IsNullOrWhiteSpace(request.SenderName) ? (defaultSenderName ?? "Texas Travels Operations Team") : request.SenderName.Trim();
        var tone = string.IsNullOrWhiteSpace(request.Tone) ? "professional" : request.Tone.Trim();
        var language = string.IsNullOrWhiteSpace(request.Language) ? "English" : request.Language.Trim();

        var systemPrompt =
            "You are a helpful email writing assistant for Texas Travels, a Bahrain-based travel agency (visas, flight tickets, hotels, holiday packages, VFS appointments, transportation, visa & operational processing). " +
            "Return ONLY a valid JSON object with exact keys \"subject\" and \"body\" (both strings, no markdown fences). " +
            "Keep the email clear, courteous, concise, and ready to send without placeholder brackets like [Date] unless unknown details were not provided. " +
            $"Sign off naturally with the sender name: {sender}.";

        var userPrompt = BuildUserPrompt(mode, request, tone, language);

        var payload = new
        {
            model = modelToUse,
            stream = false,
            format = "json",
            keep_alive = "15m",
            options = new { temperature = 0.4 },
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            }
        };

        using var client = CreateClient(TimeoutSeconds);
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        string raw;
        try
        {
            resp = await client.PostAsync($"{BaseUrl}/api/chat", content, ct);
            raw = await resp.Content.ReadAsStringAsync(ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Texas AI timed out after {TimeoutSeconds}s while warming up. Please try again.");
        }
        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Texas AI error ({(int)resp.StatusCode}): {raw}");
        }

        using var doc = JsonDocument.Parse(raw);
        var messageText = doc.RootElement
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "";

        var (subject, body) = ParseSubjectAndBody(messageText, request.CurrentSubject);
        return new AiDraftEmailResponse(subject, body, modelToUse);
    }

    private async Task<List<string>> FetchAvailableModelsAsync(CancellationToken ct)
    {
        using var client = CreateClient(4);
        using var resp = await client.GetAsync($"{BaseUrl}/api/tags", ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);

        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name))
                    list.Add(name.Trim());
            }
        }
        return list;
    }

    private string ResolveModel(string? requestedModel, List<string> available)
    {
        if (available.Count == 0)
            return !string.IsNullOrWhiteSpace(requestedModel) ? requestedModel.Trim() : ConfiguredModel;

        if (!string.IsNullOrWhiteSpace(requestedModel))
        {
            var req = requestedModel.Trim();
            var match = available.FirstOrDefault(m => m.Equals(req, StringComparison.OrdinalIgnoreCase))
                ?? available.FirstOrDefault(m => m.StartsWith(req + ":", StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }

        var cfg = ConfiguredModel;
        var cfgMatch = available.FirstOrDefault(m => m.Equals(cfg, StringComparison.OrdinalIgnoreCase))
            ?? available.FirstOrDefault(m => m.StartsWith(cfg + ":", StringComparison.OrdinalIgnoreCase));

        return cfgMatch ?? available[0];
    }

    private static string BuildUserPrompt(string mode, AiDraftEmailRequest req, string tone, string language)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(req.RecipientName))
            sb.AppendLine($"Recipient: {req.RecipientName.Trim()}");
        if (!string.IsNullOrWhiteSpace(req.CurrentSubject))
            sb.AppendLine($"Current Subject: {req.CurrentSubject.Trim()}");

        switch (mode)
        {
            case "reply":
                sb.AppendLine($"Task: Write a {tone} reply in {language} based on the user's intent and the original message below.");
                sb.AppendLine($"User's Reply Intent: {req.Prompt?.Trim()}");
                if (!string.IsNullOrWhiteSpace(req.ReplyContext))
                    sb.AppendLine($"Original Email Context:\n{Truncate(req.ReplyContext, 2500)}");
                break;

            case "polish":
                sb.AppendLine($"Task: Rewrite the existing email body below to be more {tone}, clear, and professional (keep the same meaning and language).");
                sb.AppendLine($"Existing Body:\n{req.CurrentBody}");
                break;

            case "shorten":
                sb.AppendLine("Task: Make the existing email body below concise and brief while keeping all key facts.");
                sb.AppendLine($"Existing Body:\n{req.CurrentBody}");
                break;

            case "grammar":
                sb.AppendLine("Task: Fix spelling, grammar, and punctuation in the existing email body without changing its tone or structure.");
                sb.AppendLine($"Existing Body:\n{req.CurrentBody}");
                break;

            case "translate_ar":
                sb.AppendLine("Task: Translate both the subject (if present) and the email body into natural, polite business Arabic.");
                sb.AppendLine($"Existing Body:\n{req.CurrentBody}");
                break;

            case "translate_en":
                sb.AppendLine("Task: Translate both the subject (if present) and the email body into natural, polite business English.");
                sb.AppendLine($"Existing Body:\n{req.CurrentBody}");
                break;

            default:
                sb.AppendLine($"Task: Draft a new {tone} email in {language} from this instruction.");
                sb.AppendLine($"Instruction: {req.Prompt?.Trim()}");
                if (!string.IsNullOrWhiteSpace(req.CurrentBody))
                    sb.AppendLine($"Existing Notes / Body:\n{req.CurrentBody}");
                break;
        }

        return sb.ToString();
    }

    private static (string Subject, string Body) ParseSubjectAndBody(string rawContent, string? fallbackSubject)
    {
        var trimmed = rawContent.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = trimmed.IndexOf('\n');
            if (firstNewLine >= 0) trimmed = trimmed[(firstNewLine + 1)..];
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) trimmed = trimmed[..lastFence];
            trimmed = trimmed.Trim();
        }

        try
        {
            using var parsed = JsonDocument.Parse(trimmed);
            var root = parsed.RootElement;
            var subject = root.TryGetProperty("subject", out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString()?.Trim() ?? ""
                : (fallbackSubject ?? "");
            var body = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString()?.Trim() ?? ""
                : "";

            if (!string.IsNullOrWhiteSpace(body))
                return (string.IsNullOrWhiteSpace(subject) ? (fallbackSubject ?? "") : subject, body);
        }
        catch
        {
        }

        return (fallbackSubject ?? "", trimmed);
    }

    private static string Truncate(string input, int maxChars) =>
        input.Length <= maxChars ? input : input[..maxChars];
}
