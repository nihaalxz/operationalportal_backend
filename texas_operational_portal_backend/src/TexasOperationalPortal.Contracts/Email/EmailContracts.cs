using System;
using System.Collections.Generic;

namespace TexasOperationalPortal.Contracts.Email;

public sealed record CompanyMailDefaultsDto(
    string ImapHost,
    int ImapPort,
    bool ImapUseSsl,
    string SmtpHost,
    int SmtpPort,
    bool SmtpUseSsl
);

public sealed record ConnectedEmailAccountDto(
    long Id,
    string Provider,
    string Preset,
    string EmailAddress,
    string? DisplayName,
    bool IsDefault
);

public sealed record EmailAccountStatusResponse(
    bool IsConnected,
    string? Provider,
    string? Preset,
    string? EmailAddress,
    string? DisplayName,
    bool GoogleOAuthConfigured,
    CompanyMailDefaultsDto CompanyMailDefaults,
    long? ActiveAccountId = null,
    IReadOnlyList<ConnectedEmailAccountDto>? Accounts = null
);

public sealed record ConnectImapAccountRequest(
    string Preset,
    string EmailAddress,
    string Password,
    string? DisplayName = null,
    string? ImapHost = null,
    int? ImapPort = null,
    bool? ImapUseSsl = null,
    string? SmtpHost = null,
    int? SmtpPort = null,
    bool? SmtpUseSsl = null
);

public sealed record GoogleOAuthStartResponse(string AuthUrl);

public sealed record EmailFoldersResponse(
    int InboxUnread,
    int DraftsCount
);

public sealed record EmailMessageSummary(
    string Id,
    string? ThreadId,
    string From,
    string FromName,
    string To,
    string Subject,
    string Snippet,
    DateTime DateUtc,
    bool IsRead,
    bool IsStarred,
    bool HasAttachments,
    string Folder
);

public sealed record EmailMessageListResponse(
    IReadOnlyList<EmailMessageSummary> Items,
    int Page,
    int PageSize,
    int TotalCount,
    bool HasMore
);

public sealed record EmailAttachmentDto(
    string Id,
    string FileName,
    string ContentType,
    long SizeBytes
);

public sealed record EmailMessageDetailResponse(
    string Id,
    string? ThreadId,
    string From,
    string FromName,
    string To,
    string? Cc,
    string? Bcc,
    string Subject,
    string? HtmlBody,
    string? TextBody,
    DateTime DateUtc,
    bool IsRead,
    bool IsStarred,
    string Folder,
    string? MessageIdHeader,
    IReadOnlyList<EmailAttachmentDto> Attachments
);

public sealed record UpdateEmailFlagsRequest(
    bool? IsRead = null,
    bool? IsStarred = null
);

public sealed record EmailAttachmentUpload(
    string FileName,
    string ContentType,
    byte[] Content
);

public sealed record SendEmailCommandRequest(
    string To,
    string? Cc,
    string? Bcc,
    string Subject,
    string? HtmlBody,
    string? TextBody,
    string? InReplyTo,
    string? ThreadId,
    string? DraftIdToDelete,
    IReadOnlyList<EmailAttachmentUpload> Attachments
);

public sealed record SaveDraftCommandRequest(
    string? DraftId,
    string? To,
    string? Cc,
    string? Bcc,
    string? Subject,
    string? HtmlBody,
    string? TextBody,
    IReadOnlyList<EmailAttachmentUpload> Attachments
);

public sealed record SaveDraftResponse(string DraftId);

public sealed record AiEmailStatusResponse(
    bool IsAvailable,
    string Endpoint,
    string ConfiguredModel,
    IReadOnlyList<string> AvailableModels,
    string? Error = null
);

public sealed record AiDraftEmailRequest(
    string Mode,
    string? Prompt = null,
    string? Tone = null,
    string? Language = null,
    string? CurrentSubject = null,
    string? CurrentBody = null,
    string? ReplyContext = null,
    string? RecipientName = null,
    string? SenderName = null,
    string? Model = null
);

public sealed record AiDraftEmailResponse(
    string Subject,
    string Body,
    string ModelUsed
);
