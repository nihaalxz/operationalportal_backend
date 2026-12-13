using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using MimeKit;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Interfaces.Email;
using TexasOperationalPortal.Contracts.Email;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.Email;

public sealed class GmailApiEmailClient : IEmailProviderClient
{
    private const string GmailBase = "https://gmail.googleapis.com/gmail/v1/users/me";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IEmailCredentialProtector _protector;
    private readonly IOperationalDbContext _db;
    private readonly IConfiguration _config;

    public GmailApiEmailClient(
        IHttpClientFactory httpClientFactory,
        IEmailCredentialProtector protector,
        IOperationalDbContext db,
        IConfiguration config)
    {
        _httpClientFactory = httpClientFactory;
        _protector = protector;
        _db = db;
        _config = config;
    }

    private async Task<HttpClient> CreateAuthorizedClientAsync(UserEmailAccount account, CancellationToken ct)
    {
        var accessToken = !string.IsNullOrEmpty(account.EncryptedAccessToken)
            ? _protector.Unprotect(account.EncryptedAccessToken)
            : string.Empty;

        if (string.IsNullOrEmpty(accessToken) ||
            (account.TokenExpiresAtUtc.HasValue && account.TokenExpiresAtUtc.Value <= DateTime.UtcNow.AddMinutes(2)))
        {
            accessToken = await RefreshAccessTokenAsync(account, ct);
        }

        var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private async Task<string> RefreshAccessTokenAsync(UserEmailAccount account, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(account.EncryptedRefreshToken))
            throw new InvalidOperationException("Google session expired. Please reconnect your Google account.");

        var refreshToken = _protector.Unprotect(account.EncryptedRefreshToken);
        var clientId = _config["EmailIntegration:Google:ClientId"] ?? throw new InvalidOperationException("Google OAuth ClientId is not configured.");
        var clientSecret = _config["EmailIntegration:Google:ClientSecret"] ?? throw new InvalidOperationException("Google OAuth ClientSecret is not configured.");

        var http = _httpClientFactory.CreateClient();
        var res = await http.PostAsync(
            "https://oauth2.googleapis.com/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token"
            }),
            ct);

        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Failed to refresh Google access token. Please reconnect your Google account. ({err})");
        }

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var newAccess = doc.RootElement.GetProperty("access_token").GetString() ?? "";
        var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var expProp) ? expProp.GetInt32() : 3500;

        account.EncryptedAccessToken = _protector.Protect(newAccess);
        account.TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn);
        account.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return newAccess;
    }

    private static string MapFolderToLabel(string folder) => (folder ?? "inbox").Trim().ToLowerInvariant() switch
    {
        "starred" => "STARRED",
        "sent" => "SENT",
        "drafts" => "DRAFT",
        "trash" => "TRASH",
        _ => "INBOX"
    };

    public async Task<EmailFoldersResponse> GetFoldersAsync(UserEmailAccount account, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);

        var inboxTask = http.GetAsync($"{GmailBase}/labels/INBOX", ct);
        var draftsTask = http.GetAsync($"{GmailBase}/labels/DRAFT", ct);
        await Task.WhenAll(inboxTask, draftsTask);

        int inboxUnread = 0;
        if (inboxTask.Result.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(await inboxTask.Result.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("messagesUnread", out var u)) inboxUnread = u.GetInt32();
        }

        int draftsCount = 0;
        if (draftsTask.Result.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(await draftsTask.Result.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("messagesTotal", out var t)) draftsCount = t.GetInt32();
        }

        return new EmailFoldersResponse(inboxUnread, draftsCount);
    }

    public async Task<EmailMessageListResponse> ListMessagesAsync(UserEmailAccount account, string folder, int page, int pageSize, string? query, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);
        var label = MapFolderToLabel(folder);
        var maxResults = Math.Clamp(page * pageSize, 1, 250);

        var url = $"{GmailBase}/messages?labelIds={Uri.EscapeDataString(label)}&maxResults={maxResults}";
        if (!string.IsNullOrWhiteSpace(query))
        {
            url += $"&q={Uri.EscapeDataString(query.Trim())}";
        }

        var listRes = await http.GetAsync(url, ct);
        listRes.EnsureSuccessStatusCode();

        using var listDoc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync(ct));
        var totalEstimate = listDoc.RootElement.TryGetProperty("resultSizeEstimate", out var est) ? est.GetInt32() : 0;

        if (!listDoc.RootElement.TryGetProperty("messages", out var msgsProp) || msgsProp.ValueKind != JsonValueKind.Array)
        {
            return new EmailMessageListResponse(Array.Empty<EmailMessageSummary>(), page, pageSize, 0, false);
        }

        var allIds = msgsProp.EnumerateArray()
            .Select(m => m.GetProperty("id").GetString()!)
            .ToList();

        var skip = Math.Max(0, (page - 1) * pageSize);
        var pageIds = allIds.Skip(skip).Take(pageSize).ToList();

        var detailTasks = pageIds.Select(id => FetchMetadataSummaryAsync(http, id, folder, ct));
        var summaries = (await Task.WhenAll(detailTasks)).Where(x => x != null).Cast<EmailMessageSummary>().ToList();

        var hasMore = allIds.Count > skip + pageSize || listDoc.RootElement.TryGetProperty("nextPageToken", out _);
        return new EmailMessageListResponse(summaries, page, pageSize, Math.Max(totalEstimate, allIds.Count), hasMore);
    }

    private static async Task<EmailMessageSummary?> FetchMetadataSummaryAsync(HttpClient http, string id, string folder, CancellationToken ct)
    {
        var res = await http.GetAsync($"{GmailBase}/messages/{Uri.EscapeDataString(id)}?format=metadata&metadataHeaders=From&metadataHeaders=To&metadataHeaders=Subject&metadataHeaders=Date", ct);
        if (!res.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var threadId = root.TryGetProperty("threadId", out var t) ? t.GetString() : null;
        var snippet = root.TryGetProperty("snippet", out var s) ? System.Net.WebUtility.HtmlDecode(s.GetString() ?? "") : "";

        var labels = root.TryGetProperty("labelIds", out var lbls) && lbls.ValueKind == JsonValueKind.Array
            ? lbls.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool isRead = !labels.Contains("UNREAD");
        bool isStarred = labels.Contains("STARRED");

        string fromRaw = "", toRaw = "", subject = "(No Subject)", dateStr = "";
        if (root.TryGetProperty("payload", out var payload) && payload.TryGetProperty("headers", out var headers))
        {
            foreach (var h in headers.EnumerateArray())
            {
                var name = h.GetProperty("name").GetString() ?? "";
                var val = h.GetProperty("value").GetString() ?? "";
                if (name.Equals("From", StringComparison.OrdinalIgnoreCase)) fromRaw = val;
                else if (name.Equals("To", StringComparison.OrdinalIgnoreCase)) toRaw = val;
                else if (name.Equals("Subject", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val)) subject = val;
                else if (name.Equals("Date", StringComparison.OrdinalIgnoreCase)) dateStr = val;
            }
        }

        var (fromName, fromEmail) = ParseAddress(fromRaw);
        var dateUtc = ParseDateUtc(dateStr, root);
        bool hasAttachments = HasAttachmentsInPayload(root.TryGetProperty("payload", out var p) ? p : default);

        return new EmailMessageSummary(
            Id: id,
            ThreadId: threadId,
            From: fromEmail,
            FromName: fromName,
            To: toRaw,
            Subject: subject,
            Snippet: snippet,
            DateUtc: dateUtc,
            IsRead: isRead,
            IsStarred: isStarred,
            HasAttachments: hasAttachments,
            Folder: folder
        );
    }

    public async Task<EmailMessageDetailResponse?> GetMessageAsync(UserEmailAccount account, string folder, string messageId, bool markAsRead, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);
        var res = await http.GetAsync($"{GmailBase}/messages/{Uri.EscapeDataString(messageId)}?format=full", ct);
        if (!res.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;

        var threadId = root.TryGetProperty("threadId", out var t) ? t.GetString() : null;
        var labels = root.TryGetProperty("labelIds", out var lbls) && lbls.ValueKind == JsonValueKind.Array
            ? lbls.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool isRead = !labels.Contains("UNREAD");
        bool isStarred = labels.Contains("STARRED");

        if (markAsRead && !isRead)
        {
            await UpdateFlagsAsync(account, folder, messageId, new UpdateEmailFlagsRequest(IsRead: true), ct);
            isRead = true;
        }

        string fromRaw = "", toRaw = "", ccRaw = "", bccRaw = "", subject = "(No Subject)", dateStr = "", msgIdHeader = "";
        var payload = root.GetProperty("payload");
        if (payload.TryGetProperty("headers", out var headers))
        {
            foreach (var h in headers.EnumerateArray())
            {
                var name = h.GetProperty("name").GetString() ?? "";
                var val = h.GetProperty("value").GetString() ?? "";
                if (name.Equals("From", StringComparison.OrdinalIgnoreCase)) fromRaw = val;
                else if (name.Equals("To", StringComparison.OrdinalIgnoreCase)) toRaw = val;
                else if (name.Equals("Cc", StringComparison.OrdinalIgnoreCase)) ccRaw = val;
                else if (name.Equals("Bcc", StringComparison.OrdinalIgnoreCase)) bccRaw = val;
                else if (name.Equals("Subject", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val)) subject = val;
                else if (name.Equals("Date", StringComparison.OrdinalIgnoreCase)) dateStr = val;
                else if (name.Equals("Message-ID", StringComparison.OrdinalIgnoreCase)) msgIdHeader = val;
            }
        }

        var (fromName, fromEmail) = ParseAddress(fromRaw);
        var dateUtc = ParseDateUtc(dateStr, root);

        string? htmlBody = null;
        string? textBody = null;
        var attachments = new List<EmailAttachmentDto>();
        ExtractBodyAndAttachments(payload, ref htmlBody, ref textBody, attachments);

        return new EmailMessageDetailResponse(
            Id: messageId,
            ThreadId: threadId,
            From: fromEmail,
            FromName: fromName,
            To: toRaw,
            Cc: string.IsNullOrWhiteSpace(ccRaw) ? null : ccRaw,
            Bcc: string.IsNullOrWhiteSpace(bccRaw) ? null : bccRaw,
            Subject: subject,
            HtmlBody: htmlBody,
            TextBody: textBody,
            DateUtc: dateUtc,
            IsRead: isRead,
            IsStarred: isStarred,
            Folder: folder,
            MessageIdHeader: string.IsNullOrWhiteSpace(msgIdHeader) ? null : msgIdHeader,
            Attachments: attachments
        );
    }

    public async Task<(byte[] Content, string FileName, string ContentType)?> GetAttachmentAsync(UserEmailAccount account, string folder, string messageId, string attachmentId, CancellationToken ct = default)
    {
        var detail = await GetMessageAsync(account, folder, messageId, markAsRead: false, ct);
        var meta = detail?.Attachments.FirstOrDefault(a => a.Id == attachmentId);

        var http = await CreateAuthorizedClientAsync(account, ct);
        var res = await http.GetAsync($"{GmailBase}/messages/{Uri.EscapeDataString(messageId)}/attachments/{Uri.EscapeDataString(attachmentId)}", ct);
        if (!res.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var data = doc.RootElement.GetProperty("data").GetString() ?? "";
        var bytes = DecodeBase64Url(data);
        return (bytes, meta?.FileName ?? "attachment.bin", meta?.ContentType ?? "application/octet-stream");
    }

    public async Task SendMessageAsync(UserEmailAccount account, SendEmailCommandRequest request, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);
        var mime = BuildMimeMessage(account, request.To, request.Cc, request.Bcc, request.Subject, request.HtmlBody, request.TextBody, request.InReplyTo, request.Attachments, requireRecipient: true);

        using var ms = new MemoryStream();
        await mime.WriteToAsync(ms, ct);
        var raw = EncodeBase64Url(ms.ToArray());

        var payload = new Dictionary<string, object?> { ["raw"] = raw };
        if (!string.IsNullOrWhiteSpace(request.ThreadId)) payload["threadId"] = request.ThreadId;

        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var res = await http.PostAsync($"{GmailBase}/messages/send", content, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Failed to send email via Gmail: {err}");
        }

        if (!string.IsNullOrWhiteSpace(request.DraftIdToDelete))
        {
            try
            {
                await DeleteDraftByMessageIdAsync(http, request.DraftIdToDelete, ct);
            }
            catch
            {
            }
        }
    }

    public async Task<string> SaveDraftAsync(UserEmailAccount account, SaveDraftCommandRequest request, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);
        var mime = BuildMimeMessage(account, request.To ?? "", request.Cc, request.Bcc, request.Subject ?? "", request.HtmlBody, request.TextBody, null, request.Attachments, requireRecipient: false);

        using var ms = new MemoryStream();
        await mime.WriteToAsync(ms, ct);
        var raw = EncodeBase64Url(ms.ToArray());

        var payload = JsonSerializer.Serialize(new { message = new { raw } });
        var content = new StringContent(payload, Encoding.UTF8, "application/json");

        var res = await http.PostAsync($"{GmailBase}/drafts", content, ct);
        res.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.TryGetProperty("message", out var msg) && msg.TryGetProperty("id", out var msgId))
            return msgId.GetString() ?? "";
        return doc.RootElement.GetProperty("id").GetString() ?? "";
    }

    public async Task UpdateFlagsAsync(UserEmailAccount account, string folder, string messageId, UpdateEmailFlagsRequest request, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);
        var add = new List<string>();
        var remove = new List<string>();

        if (request.IsRead.HasValue)
        {
            if (request.IsRead.Value) remove.Add("UNREAD");
            else add.Add("UNREAD");
        }
        if (request.IsStarred.HasValue)
        {
            if (request.IsStarred.Value) add.Add("STARRED");
            else remove.Add("STARRED");
        }

        if (add.Count == 0 && remove.Count == 0) return;

        var body = JsonSerializer.Serialize(new { addLabelIds = add, removeLabelIds = remove });
        var res = await http.PostAsync($"{GmailBase}/messages/{Uri.EscapeDataString(messageId)}/modify", new StringContent(body, Encoding.UTF8, "application/json"), ct);
        res.EnsureSuccessStatusCode();
    }

    public async Task MoveToTrashAsync(UserEmailAccount account, string folder, string messageId, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);
        var res = await http.PostAsync($"{GmailBase}/messages/{Uri.EscapeDataString(messageId)}/trash", new StringContent("{}", Encoding.UTF8, "application/json"), ct);
        res.EnsureSuccessStatusCode();
    }

    public async Task DeletePermanentlyAsync(UserEmailAccount account, string folder, string messageId, CancellationToken ct = default)
    {
        var http = await CreateAuthorizedClientAsync(account, ct);
        var res = await http.DeleteAsync($"{GmailBase}/messages/{Uri.EscapeDataString(messageId)}", ct);
        res.EnsureSuccessStatusCode();
    }

    private static async Task DeleteDraftByMessageIdAsync(HttpClient http, string messageId, CancellationToken ct)
    {
        var listRes = await http.GetAsync($"{GmailBase}/drafts", ct);
        if (!listRes.IsSuccessStatusCode) return;

        using var doc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("drafts", out var drafts)) return;
        foreach (var d in drafts.EnumerateArray())
        {
            var mId = d.TryGetProperty("message", out var m) && m.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
            if (mId == messageId)
            {
                var draftId = d.GetProperty("id").GetString();
                if (!string.IsNullOrEmpty(draftId))
                {
                    await http.DeleteAsync($"{GmailBase}/drafts/{Uri.EscapeDataString(draftId)}", ct);
                }
                break;
            }
        }
    }

    private static void AddParsedAddresses(InternetAddressList target, string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var normalized = raw.Replace(';', ',');
        try
        {
            foreach (var addr in InternetAddressList.Parse(normalized))
                target.Add(addr);
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Invalid email address in {fieldName}: {ex.Message}", ex);
        }
    }

    internal static MimeMessage BuildMimeMessage(
        UserEmailAccount account,
        string to,
        string? cc,
        string? bcc,
        string subject,
        string? htmlBody,
        string? textBody,
        string? inReplyTo,
        IReadOnlyList<EmailAttachmentUpload> attachments,
        bool requireRecipient = false)
    {
        var msg = new MimeMessage();
        var displayName = string.IsNullOrWhiteSpace(account.DisplayName) ? account.EmailAddress : account.DisplayName.Trim();
        msg.From.Add(new MailboxAddress(displayName, account.EmailAddress));

        AddParsedAddresses(msg.To, to, "To");
        AddParsedAddresses(msg.Cc, cc, "Cc");
        AddParsedAddresses(msg.Bcc, bcc, "Bcc");
        if (requireRecipient && msg.To.Count == 0 && msg.Cc.Count == 0 && msg.Bcc.Count == 0)
            throw new ArgumentException("Please enter at least one valid recipient email address.");

        msg.Subject = subject ?? "";
        if (!string.IsNullOrWhiteSpace(inReplyTo))
            msg.InReplyTo = inReplyTo;

        var builder = new BodyBuilder
        {
            HtmlBody = string.IsNullOrWhiteSpace(htmlBody) ? null : htmlBody,
            TextBody = !string.IsNullOrWhiteSpace(textBody) ? textBody : (string.IsNullOrWhiteSpace(htmlBody) ? "" : null)
        };

        foreach (var att in attachments)
        {
            var ct = ContentType.TryParse(att.ContentType, out var parsed) ? parsed : new ContentType("application", "octet-stream");
            builder.Attachments.Add(att.FileName, att.Content, ct);
        }

        msg.Body = builder.ToMessageBody();
        return msg;
    }

    private static (string Name, string Email) ParseAddress(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ("Unknown", "");
        if (MailboxAddress.TryParse(raw, out var mb))
        {
            return (string.IsNullOrWhiteSpace(mb.Name) ? mb.Address : mb.Name, mb.Address);
        }
        return (raw, raw);
    }

    private static DateTime ParseDateUtc(string dateHeader, JsonElement root)
    {
        if (!string.IsNullOrWhiteSpace(dateHeader) && DateTimeOffset.TryParse(dateHeader, out var dto))
            return dto.UtcDateTime;
        if (root.TryGetProperty("internalDate", out var idate) && long.TryParse(idate.GetString(), out var ms))
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        return DateTime.UtcNow;
    }

    private static bool HasAttachmentsInPayload(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return false;
        if (payload.TryGetProperty("filename", out var fn) && !string.IsNullOrWhiteSpace(fn.GetString()) &&
            payload.TryGetProperty("body", out var b) && b.TryGetProperty("attachmentId", out _))
            return true;
        if (payload.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            return parts.EnumerateArray().Any(HasAttachmentsInPayload);
        return false;
    }

    private static void ExtractBodyAndAttachments(JsonElement part, ref string? htmlBody, ref string? textBody, List<EmailAttachmentDto> attachments)
    {
        var mimeType = part.TryGetProperty("mimeType", out var mt) ? (mt.GetString() ?? "") : "";
        var filename = part.TryGetProperty("filename", out var fn) ? (fn.GetString() ?? "") : "";

        if (part.TryGetProperty("body", out var body))
        {
            if (!string.IsNullOrWhiteSpace(filename) && body.TryGetProperty("attachmentId", out var attIdProp))
            {
                var size = body.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                attachments.Add(new EmailAttachmentDto(attIdProp.GetString() ?? "", filename, mimeType, size));
            }
            else if (body.TryGetProperty("data", out var dataProp))
            {
                var decoded = Encoding.UTF8.GetString(DecodeBase64Url(dataProp.GetString() ?? ""));
                if (mimeType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && htmlBody == null)
                    htmlBody = decoded;
                else if (mimeType.Equals("text/plain", StringComparison.OrdinalIgnoreCase) && textBody == null)
                    textBody = decoded;
            }
        }

        if (part.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in parts.EnumerateArray())
            {
                ExtractBodyAndAttachments(child, ref htmlBody, ref textBody, attachments);
            }
        }
    }

    private static string EncodeBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] DecodeBase64Url(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Convert.FromBase64String(s);
    }
}
