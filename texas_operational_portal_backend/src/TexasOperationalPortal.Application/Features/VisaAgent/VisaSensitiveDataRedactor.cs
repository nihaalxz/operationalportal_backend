using System;
using System.Text.RegularExpressions;

namespace TexasOperationalPortal.Application.Features.VisaAgent;

public static partial class VisaSensitiveDataRedactor
{
    [GeneratedRegex(@"[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}", RegexOptions.Compiled)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?i)(passport(?:\s*(?:no|number|num|#))?\s*[:=\-]?\s*)([A-Z0-9]{5,15})", RegexOptions.Compiled)]
    private static partial Regex LabeledPassportRegex();

    [GeneratedRegex(@"\b[A-Z]{1,2}\d{6,9}\b", RegexOptions.Compiled)]
    private static partial Regex StandalonePassportRegex();

    [GeneratedRegex(@"(?i)\b(bearer\s+|api[_-]?key\s*[:=]\s*|password\s*[:=]\s*)([^\s,;""']+)", RegexOptions.Compiled)]
    private static partial Regex SecretValueRegex();

    [GeneratedRegex(@"(https?://)([^/\s:@]+:[^/\s@]+@)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UrlCredentialsRegex();

    public static string Redact(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var s = input.Trim();
        s = UrlCredentialsRegex().Replace(s, "$1[REDACTED]@");
        s = SecretValueRegex().Replace(s, "$1[REDACTED]");
        s = EmailRegex().Replace(s, "[REDACTED_EMAIL]");
        s = LabeledPassportRegex().Replace(s, "$1[REDACTED_PASSPORT]");
        s = StandalonePassportRegex().Replace(s, "[REDACTED_PASSPORT]");
        return s;
    }

    public static string RedactAndTruncate(string? input, int maxLength = 500)
    {
        var redacted = Redact(input);
        if (redacted.Length <= maxLength)
            return redacted;
        return redacted[..maxLength];
    }

    public static string? MaskPassport(string? passportNo)
    {
        if (string.IsNullOrWhiteSpace(passportNo))
            return null;

        var trimmed = passportNo.Trim();
        if (trimmed.Length <= 4)
            return new string('*', trimmed.Length);

        return $"{new string('*', trimmed.Length - 4)}{trimmed[^4..]}";
    }

    public static string SanitizeEndpointDisplay(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return string.Empty;

        if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
            return $"{uri.Scheme}://{uri.Authority}";

        return RedactAndTruncate(rawUrl, 120);
    }
}
