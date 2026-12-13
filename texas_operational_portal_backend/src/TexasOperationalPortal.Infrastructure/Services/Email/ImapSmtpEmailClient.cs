using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using TexasOperationalPortal.Application.Common.Interfaces.Email;
using TexasOperationalPortal.Contracts.Email;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.Email;

public sealed class ImapSmtpEmailClient : IEmailProviderClient
{
    private const int ClientTimeoutMs = 25_000;
    private readonly IEmailCredentialProtector _protector;
    private readonly ILogger<ImapSmtpEmailClient> _logger;

    public ImapSmtpEmailClient(IEmailCredentialProtector protector, ILogger<ImapSmtpEmailClient> logger)
    {
        _protector = protector;
        _logger = logger;
    }

    private async Task<ImapClient> ConnectImapAsync(UserEmailAccount account, CancellationToken ct)
    {
        var password = _protector.Unprotect(account.EncryptedPassword ?? "");
        var client = new ImapClient { Timeout = ClientTimeoutMs };
        var port = account.ImapPort ?? 993;
        var sslOption = account.ImapUseSsl
            ? (port == 143 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect)
            : SecureSocketOptions.StartTlsWhenAvailable;

        await client.ConnectAsync(account.ImapHost, port, sslOption, ct);
        await client.AuthenticateAsync(account.EmailAddress, password, ct);
        return client;
    }

    public async Task TestConnectionAsync(UserEmailAccount account, string plainPassword, CancellationToken ct = default)
    {
        using var imap = new ImapClient { Timeout = ClientTimeoutMs };
        var imapPort = account.ImapPort ?? 993;
        var imapSsl = account.ImapUseSsl
            ? (imapPort == 143 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect)
            : SecureSocketOptions.StartTlsWhenAvailable;
        await imap.ConnectAsync(account.ImapHost, imapPort, imapSsl, ct);
        await imap.AuthenticateAsync(account.EmailAddress, plainPassword, ct);
        await imap.DisconnectAsync(true, ct);

        using var smtp = new SmtpClient { Timeout = ClientTimeoutMs };
        var smtpPort = account.SmtpPort ?? 465;
        var smtpSsl = account.SmtpUseSsl
            ? (smtpPort == 587 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect)
            : SecureSocketOptions.StartTlsWhenAvailable;
        await smtp.ConnectAsync(account.SmtpHost, smtpPort, smtpSsl, ct);
        await smtp.AuthenticateAsync(account.EmailAddress, plainPassword, ct);
        await smtp.DisconnectAsync(true, ct);
    }

    private static IMailFolder? TryGetSpecialFolder(ImapClient client, SpecialFolder specialFolder)
    {
        try
        {
            return client.GetFolder(specialFolder);
        }
        catch
        {
            return null;
        }
    }

    private static IMailFolder ResolveFolder(ImapClient client, string folder)
    {
        var norm = (folder ?? "inbox").Trim().ToLowerInvariant();
        if (norm == "sent")
            return TryGetSpecialFolder(client, SpecialFolder.Sent) ?? TryFindFolder(client, "Sent", "Sent Items", "Sent Messages", "INBOX.Sent") ?? client.Inbox;
        if (norm == "drafts")
            return TryGetSpecialFolder(client, SpecialFolder.Drafts) ?? TryFindFolder(client, "Drafts", "Draft", "INBOX.Drafts") ?? client.Inbox;
        if (norm == "trash")
            return TryGetSpecialFolder(client, SpecialFolder.Trash) ?? TryFindFolder(client, "Trash", "Deleted Items", "Bin", "Deleted", "INBOX.Trash") ?? client.Inbox;
        if (norm == "starred")
            return TryGetSpecialFolder(client, SpecialFolder.Flagged) ?? client.Inbox;
        return client.Inbox;
    }

    private static IMailFolder? TryFindFolder(ImapClient client, params string[] names)
    {
        try
        {
            var candidates = new List<IMailFolder>();
            if (client.PersonalNamespaces.Count > 0)
            {
                var personal = client.GetFolder(client.PersonalNamespaces[0]);
                candidates.AddRange(personal.GetSubfolders(false));
            }
            if (client.Inbox != null)
            {
                candidates.AddRange(client.Inbox.GetSubfolders(false));
            }
            foreach (var name in names)
            {
                var match = candidates.FirstOrDefault(f =>
                    f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    f.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
        }
        catch { }
        return null;
    }

    public async Task<EmailFoldersResponse> GetFoldersAsync(UserEmailAccount account, CancellationToken ct = default)
    {
        using var client = await ConnectImapAsync(account, ct);

        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);
        var unreadUids = await client.Inbox.SearchAsync(SearchQuery.NotSeen, ct);
        int inboxUnread = unreadUids.Count;
        await client.Inbox.CloseAsync(false, ct);

        int draftsCount = 0;
        var draftsFolder = ResolveFolder(client, "drafts");
        if (draftsFolder != client.Inbox)
        {
            await draftsFolder.OpenAsync(FolderAccess.ReadOnly, ct);
            draftsCount = draftsFolder.Count;
            await draftsFolder.CloseAsync(false, ct);
        }

        await client.DisconnectAsync(true, ct);
        return new EmailFoldersResponse(inboxUnread, draftsCount);
    }

    public async Task<EmailMessageListResponse> ListMessagesAsync(UserEmailAccount account, string folder, int page, int pageSize, string? query, CancellationToken ct = default)
    {
        using var client = await ConnectImapAsync(account, ct);
        var targetFolder = ResolveFolder(client, folder);
        await targetFolder.OpenAsync(FolderAccess.ReadOnly, ct);

        SearchQuery searchQuery = SearchQuery.All;
        if (string.Equals(folder, "starred", StringComparison.OrdinalIgnoreCase) && targetFolder == client.Inbox)
        {
            searchQuery = SearchQuery.Flagged;
        }
        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            var textQuery = SearchQuery.SubjectContains(q)
                .Or(SearchQuery.FromContains(q))
                .Or(SearchQuery.BodyContains(q));
            searchQuery = searchQuery == SearchQuery.All ? textQuery : searchQuery.And(textQuery);
        }

        var uids = await targetFolder.SearchAsync(searchQuery, ct);
        var total = uids.Count;
        var skip = Math.Max(0, (page - 1) * pageSize);

        var pageUids = uids.Reverse().Skip(skip).Take(pageSize).ToList();
        var items = new List<EmailMessageSummary>();

        if (pageUids.Count > 0)
        {
            var summaries = await targetFolder.FetchAsync(pageUids, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure, ct);
            foreach (var s in summaries.OrderByDescending(x => x.Date))
            {
                var fromMb = s.Envelope?.From?.Mailboxes?.FirstOrDefault();
                var fromEmail = fromMb?.Address ?? "";
                var fromName = !string.IsNullOrWhiteSpace(fromMb?.Name) ? fromMb.Name : fromEmail;
                var toText = s.Envelope?.To != null ? string.Join(", ", s.Envelope.To.Mailboxes.Select(m => m.Address)) : "";
                var isRead = s.Flags?.HasFlag(MessageFlags.Seen) ?? false;
                var isStarred = s.Flags?.HasFlag(MessageFlags.Flagged) ?? false;
                var hasAttachments = s.Attachments?.Any() ?? false;

                items.Add(new EmailMessageSummary(
                    Id: s.UniqueId.Id.ToString(),
                    ThreadId: s.Envelope?.MessageId,
                    From: fromEmail,
                    FromName: fromName,
                    To: toText,
                    Subject: string.IsNullOrWhiteSpace(s.Envelope?.Subject) ? "(No Subject)" : s.Envelope.Subject,
                    Snippet: "",
                    DateUtc: s.Date.UtcDateTime,
                    IsRead: isRead,
                    IsStarred: isStarred,
                    HasAttachments: hasAttachments,
                    Folder: folder
                ));
            }
        }

        await targetFolder.CloseAsync(false, ct);
        await client.DisconnectAsync(true, ct);

        return new EmailMessageListResponse(items, page, pageSize, total, total > skip + pageSize);
    }

    public async Task<EmailMessageDetailResponse?> GetMessageAsync(UserEmailAccount account, string folder, string messageId, bool markAsRead, CancellationToken ct = default)
    {
        if (!uint.TryParse(messageId, out var uidVal)) return null;
        var uid = new UniqueId(uidVal);

        using var client = await ConnectImapAsync(account, ct);
        var targetFolder = ResolveFolder(client, folder);
        await targetFolder.OpenAsync(markAsRead ? FolderAccess.ReadWrite : FolderAccess.ReadOnly, ct);

        var summaryList = await targetFolder.FetchAsync(new[] { uid }, MessageSummaryItems.Flags | MessageSummaryItems.UniqueId, ct);
        var summary = summaryList.FirstOrDefault();
        if (summary == null)
        {
            await targetFolder.CloseAsync(false, ct);
            await client.DisconnectAsync(true, ct);
            return null;
        }

        var mime = await targetFolder.GetMessageAsync(uid, ct);
        bool isRead = summary.Flags?.HasFlag(MessageFlags.Seen) ?? false;
        bool isStarred = summary.Flags?.HasFlag(MessageFlags.Flagged) ?? false;

        if (markAsRead && !isRead)
        {
            await targetFolder.AddFlagsAsync(uid, MessageFlags.Seen, true, ct);
            isRead = true;
        }

        var fromMb = mime.From.Mailboxes.FirstOrDefault();
        var fromEmail = fromMb?.Address ?? "";
        var fromName = !string.IsNullOrWhiteSpace(fromMb?.Name) ? fromMb.Name : fromEmail;

        var attachments = new List<EmailAttachmentDto>();
        int idx = 0;
        foreach (var att in mime.Attachments)
        {
            var fileName = att.ContentDisposition?.FileName ?? att.ContentType?.Name ?? $"attachment-{idx}";
            long size = 0;
            if (att is MimePart part && part.Content != null)
            {
                using var ms = new MemoryStream();
                await part.Content.DecodeToAsync(ms, ct);
                size = ms.Length;
            }
            attachments.Add(new EmailAttachmentDto(idx.ToString(), fileName, att.ContentType?.MimeType ?? "application/octet-stream", size));
            idx++;
        }

        await targetFolder.CloseAsync(false, ct);
        await client.DisconnectAsync(true, ct);

        return new EmailMessageDetailResponse(
            Id: messageId,
            ThreadId: mime.MessageId,
            From: fromEmail,
            FromName: fromName,
            To: string.Join(", ", mime.To.Mailboxes.Select(m => m.Address)),
            Cc: mime.Cc.Count > 0 ? string.Join(", ", mime.Cc.Mailboxes.Select(m => m.Address)) : null,
            Bcc: mime.Bcc.Count > 0 ? string.Join(", ", mime.Bcc.Mailboxes.Select(m => m.Address)) : null,
            Subject: string.IsNullOrWhiteSpace(mime.Subject) ? "(No Subject)" : mime.Subject,
            HtmlBody: mime.HtmlBody,
            TextBody: mime.TextBody,
            DateUtc: mime.Date.UtcDateTime,
            IsRead: isRead,
            IsStarred: isStarred,
            Folder: folder,
            MessageIdHeader: mime.MessageId,
            Attachments: attachments
        );
    }

    public async Task<(byte[] Content, string FileName, string ContentType)?> GetAttachmentAsync(UserEmailAccount account, string folder, string messageId, string attachmentId, CancellationToken ct = default)
    {
        if (!uint.TryParse(messageId, out var uidVal)) return null;
        if (!int.TryParse(attachmentId, out var attIdx)) return null;

        using var client = await ConnectImapAsync(account, ct);
        var targetFolder = ResolveFolder(client, folder);
        await targetFolder.OpenAsync(FolderAccess.ReadOnly, ct);

        var mime = await targetFolder.GetMessageAsync(new UniqueId(uidVal), ct);
        var att = mime.Attachments.ElementAtOrDefault(attIdx);
        if (att == null)
        {
            await targetFolder.CloseAsync(false, ct);
            await client.DisconnectAsync(true, ct);
            return null;
        }

        var fileName = att.ContentDisposition?.FileName ?? att.ContentType?.Name ?? $"attachment-{attIdx}";
        var contentType = att.ContentType?.MimeType ?? "application/octet-stream";

        using var ms = new MemoryStream();
        if (att is MimePart part && part.Content != null)
            await part.Content.DecodeToAsync(ms, ct);
        else
            await att.WriteToAsync(ms, ct);

        await targetFolder.CloseAsync(false, ct);
        await client.DisconnectAsync(true, ct);
        return (ms.ToArray(), fileName, contentType);
    }

    public async Task SendMessageAsync(UserEmailAccount account, SendEmailCommandRequest request, CancellationToken ct = default)
    {
        var password = _protector.Unprotect(account.EncryptedPassword ?? "");
        var mime = GmailApiEmailClient.BuildMimeMessage(account, request.To, request.Cc, request.Bcc, request.Subject, request.HtmlBody, request.TextBody, request.InReplyTo, request.Attachments);

        using var smtp = new SmtpClient { Timeout = ClientTimeoutMs };
        var smtpPort = account.SmtpPort ?? 465;
        var smtpSsl = account.SmtpUseSsl
            ? (smtpPort == 587 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect)
            : SecureSocketOptions.StartTlsWhenAvailable;

        await smtp.ConnectAsync(account.SmtpHost, smtpPort, smtpSsl, ct);
        await smtp.AuthenticateAsync(account.EmailAddress, password, ct);
        await smtp.SendAsync(mime, ct);
        await smtp.DisconnectAsync(true, ct);

        bool isGmail = (account.SmtpHost ?? "").Contains("gmail.com", StringComparison.OrdinalIgnoreCase);
        if (!isGmail || !string.IsNullOrWhiteSpace(request.DraftIdToDelete))
        {
            try
            {
                using var imap = await ConnectImapAsync(account, ct);
                if (!isGmail)
                {
                    var sentFolder = ResolveFolder(imap, "sent");
                    if (sentFolder != imap.Inbox)
                    {
                        await sentFolder.OpenAsync(FolderAccess.ReadWrite, ct);
                        await sentFolder.AppendAsync(mime, MessageFlags.Seen, ct);
                        await sentFolder.CloseAsync(false, ct);
                    }
                }
                if (!string.IsNullOrWhiteSpace(request.DraftIdToDelete) && uint.TryParse(request.DraftIdToDelete, out var draftUid))
                {
                    var drafts = ResolveFolder(imap, "drafts");
                    if (drafts != imap.Inbox)
                    {
                        await drafts.OpenAsync(FolderAccess.ReadWrite, ct);
                        await drafts.AddFlagsAsync(new UniqueId(draftUid), MessageFlags.Deleted, true, ct);
                        await drafts.ExpungeAsync(ct);
                        await drafts.CloseAsync(false, ct);
                    }
                }
                await imap.DisconnectAsync(true, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SMTP message sent for {Email}, but post-send IMAP Sent/Draft sync failed.", account.EmailAddress);
            }
        }
    }

    public async Task<string> SaveDraftAsync(UserEmailAccount account, SaveDraftCommandRequest request, CancellationToken ct = default)
    {
        var mime = GmailApiEmailClient.BuildMimeMessage(account, request.To ?? "", request.Cc, request.Bcc, request.Subject ?? "", request.HtmlBody, request.TextBody, null, request.Attachments);

        using var client = await ConnectImapAsync(account, ct);
        var drafts = ResolveFolder(client, "drafts");
        await drafts.OpenAsync(FolderAccess.ReadWrite, ct);

        if (!string.IsNullOrWhiteSpace(request.DraftId) && uint.TryParse(request.DraftId, out var oldUid))
        {
            await drafts.AddFlagsAsync(new UniqueId(oldUid), MessageFlags.Deleted, true, ct);
            await drafts.ExpungeAsync(ct);
        }

        var appendedUid = await drafts.AppendAsync(mime, MessageFlags.Draft | MessageFlags.Seen, ct);
        await drafts.CloseAsync(false, ct);
        await client.DisconnectAsync(true, ct);

        return appendedUid?.Id.ToString() ?? "";
    }

    public async Task UpdateFlagsAsync(UserEmailAccount account, string folder, string messageId, UpdateEmailFlagsRequest request, CancellationToken ct = default)
    {
        if (!uint.TryParse(messageId, out var uidVal)) return;
        var uid = new UniqueId(uidVal);

        using var client = await ConnectImapAsync(account, ct);
        var targetFolder = ResolveFolder(client, folder);
        await targetFolder.OpenAsync(FolderAccess.ReadWrite, ct);

        if (request.IsRead.HasValue)
        {
            if (request.IsRead.Value) await targetFolder.AddFlagsAsync(uid, MessageFlags.Seen, true, ct);
            else await targetFolder.RemoveFlagsAsync(uid, MessageFlags.Seen, true, ct);
        }
        if (request.IsStarred.HasValue)
        {
            if (request.IsStarred.Value) await targetFolder.AddFlagsAsync(uid, MessageFlags.Flagged, true, ct);
            else await targetFolder.RemoveFlagsAsync(uid, MessageFlags.Flagged, true, ct);
        }

        await targetFolder.CloseAsync(false, ct);
        await client.DisconnectAsync(true, ct);
    }

    public async Task MoveToTrashAsync(UserEmailAccount account, string folder, string messageId, CancellationToken ct = default)
    {
        if (!uint.TryParse(messageId, out var uidVal)) return;
        var uid = new UniqueId(uidVal);

        using var client = await ConnectImapAsync(account, ct);
        var sourceFolder = ResolveFolder(client, folder);
        var trashFolder = ResolveFolder(client, "trash");

        await sourceFolder.OpenAsync(FolderAccess.ReadWrite, ct);
        if (trashFolder != sourceFolder && trashFolder != client.Inbox)
        {
            await sourceFolder.MoveToAsync(uid, trashFolder, ct);
        }
        else
        {
            await sourceFolder.AddFlagsAsync(uid, MessageFlags.Deleted, true, ct);
            await sourceFolder.ExpungeAsync(ct);
        }
        await sourceFolder.CloseAsync(false, ct);
        await client.DisconnectAsync(true, ct);
    }

    public async Task DeletePermanentlyAsync(UserEmailAccount account, string folder, string messageId, CancellationToken ct = default)
    {
        if (!uint.TryParse(messageId, out var uidVal)) return;
        var uid = new UniqueId(uidVal);

        using var client = await ConnectImapAsync(account, ct);
        var targetFolder = ResolveFolder(client, folder);
        await targetFolder.OpenAsync(FolderAccess.ReadWrite, ct);
        await targetFolder.AddFlagsAsync(uid, MessageFlags.Deleted, true, ct);
        await targetFolder.ExpungeAsync(ct);
        await targetFolder.CloseAsync(false, ct);
        await client.DisconnectAsync(true, ct);
    }
}
