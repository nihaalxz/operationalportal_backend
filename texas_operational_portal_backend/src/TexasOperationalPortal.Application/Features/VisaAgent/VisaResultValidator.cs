using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Application.Features.VisaAgent;

public static class VisaResultValidator
{
    public static readonly IReadOnlySet<string> AllowedStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Approved", "Rejected", "Processing", "NeedsDocuments", "Unknown"
    };

    public static readonly IReadOnlySet<string> AllowedActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ProposeStatusUpdate", "ProposeDocRequest", "FlagManualReview", "NoAction"
    };

    public static (bool IsValid, VisaAiInterpretationResult Result) ValidateRawJson(string? rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
        {
            return (false, InvalidResult("Empty AI response."));
        }

        var trimmed = rawResponse.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = trimmed.IndexOf('\n');
            if (firstNl >= 0) trimmed = trimmed[(firstNl + 1)..];
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) trimmed = trimmed[..lastFence];
            trimmed = trimmed.Trim();
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (false, InvalidResult("AI response root must be a JSON object."));
            }

            if (!root.TryGetProperty("detectedStatus", out var statusEl) || statusEl.ValueKind != JsonValueKind.String)
                return (false, InvalidResult("Missing string field 'detectedStatus'."));

            var rawStatus = (statusEl.GetString() ?? string.Empty).Trim();
            var canonicalStatus = AllowedStatuses.FirstOrDefault(s => s.Equals(rawStatus, StringComparison.OrdinalIgnoreCase));
            if (canonicalStatus == null)
                return (false, InvalidResult($"Disallowed detectedStatus '{rawStatus}'."));

            if (!root.TryGetProperty("recommendedAction", out var actionEl) || actionEl.ValueKind != JsonValueKind.String)
                return (false, InvalidResult("Missing string field 'recommendedAction'."));

            var rawAction = (actionEl.GetString() ?? string.Empty).Trim();
            var canonicalAction = AllowedActions.FirstOrDefault(a => a.Equals(rawAction, StringComparison.OrdinalIgnoreCase));
            if (canonicalAction == null)
                return (false, InvalidResult($"Disallowed recommendedAction '{rawAction}'."));

            if (!root.TryGetProperty("confidenceScore", out var confEl) || confEl.ValueKind != JsonValueKind.Number || !confEl.TryGetDecimal(out var confidence))
                return (false, InvalidResult("Missing numeric field 'confidenceScore'."));

            if (confidence < 0m || confidence > 1m)
                return (false, InvalidResult("confidenceScore must be between 0.0 and 1.0."));

            if (!root.TryGetProperty("summary", out var summaryEl) || summaryEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(summaryEl.GetString()))
                return (false, InvalidResult("Missing non-empty string field 'summary'."));

            var summary = VisaSensitiveDataRedactor.RedactAndTruncate(summaryEl.GetString(), 500);

            string? govAppNo = null;
            if (root.TryGetProperty("govApplicationNo", out var govEl) && govEl.ValueKind == JsonValueKind.String)
            {
                var candidate = (govEl.GetString() ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(candidate))
                    govAppNo = candidate.Length > 64 ? candidate[..64] : candidate;
            }

            string? applicantName = null;
            if (root.TryGetProperty("applicantName", out var appEl) && appEl.ValueKind == JsonValueKind.String)
            {
                var candidate = (appEl.GetString() ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(candidate))
                    applicantName = candidate.Length > 150 ? candidate[..150] : candidate;
            }

            var missingList = new List<string>();
            if (root.TryGetProperty("missingRequirements", out var reqEl))
            {
                if (reqEl.ValueKind != JsonValueKind.Array && reqEl.ValueKind != JsonValueKind.Null)
                    return (false, InvalidResult("Field 'missingRequirements' must be an array."));

                if (reqEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in reqEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        {
                            missingList.Add(VisaSensitiveDataRedactor.RedactAndTruncate(item.GetString(), 120));
                            if (missingList.Count >= 10) break;
                        }
                    }
                }
            }

            return (true, new VisaAiInterpretationResult(
                Success: true,
                AiUsed: true,
                DetectedStatus: canonicalStatus,
                RecommendedAction: canonicalAction,
                GovApplicationNo: govAppNo,
                ApplicantName: applicantName,
                ConfidenceScore: Math.Round(confidence, 4),
                Summary: summary,
                MissingRequirements: missingList
            ));
        }
        catch (JsonException)
        {
            return (false, InvalidResult("AI response was not valid JSON."));
        }
    }

    private static VisaAiInterpretationResult InvalidResult(string reason) => new(
        Success: false,
        AiUsed: true,
        DetectedStatus: "Unknown",
        RecommendedAction: "FlagManualReview",
        GovApplicationNo: null,
        ApplicantName: null,
        ConfidenceScore: 0m,
        Summary: reason,
        MissingRequirements: Array.Empty<string>(),
        FailureReason: reason
    );
}
