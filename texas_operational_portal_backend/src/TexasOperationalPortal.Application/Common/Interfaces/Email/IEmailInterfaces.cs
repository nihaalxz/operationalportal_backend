using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Contracts.Email;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Application.Common.Interfaces.Email;

public interface IEmailCredentialProtector
{
    string Protect(string plainText);
    string Unprotect(string cipherText);
}

public interface IEmailProviderClient
{
    Task<EmailFoldersResponse> GetFoldersAsync(UserEmailAccount account, CancellationToken ct = default);
    Task<EmailMessageListResponse> ListMessagesAsync(UserEmailAccount account, string folder, int page, int pageSize, string? query, CancellationToken ct = default);
    Task<EmailMessageDetailResponse?> GetMessageAsync(UserEmailAccount account, string folder, string messageId, bool markAsRead, CancellationToken ct = default);
    Task<(byte[] Content, string FileName, string ContentType)?> GetAttachmentAsync(UserEmailAccount account, string folder, string messageId, string attachmentId, CancellationToken ct = default);
    Task SendMessageAsync(UserEmailAccount account, SendEmailCommandRequest request, CancellationToken ct = default);
    Task<string> SaveDraftAsync(UserEmailAccount account, SaveDraftCommandRequest request, CancellationToken ct = default);
    Task UpdateFlagsAsync(UserEmailAccount account, string folder, string messageId, UpdateEmailFlagsRequest request, CancellationToken ct = default);
    Task MoveToTrashAsync(UserEmailAccount account, string folder, string messageId, CancellationToken ct = default);
    Task DeletePermanentlyAsync(UserEmailAccount account, string folder, string messageId, CancellationToken ct = default);
}

public interface IEmailService
{
    Task<EmailAccountStatusResponse> GetAccountStatusAsync(long userId, long? accountId = null, CancellationToken ct = default);
    Task<EmailAccountStatusResponse> SetDefaultAccountAsync(long userId, long accountId, CancellationToken ct = default);
    Task<GoogleOAuthStartResponse> StartGoogleOAuthAsync(long userId, string? frontendOrigin, CancellationToken ct = default);
    Task<string> HandleGoogleOAuthCallbackAsync(string code, string state, CancellationToken ct = default);
    Task<EmailAccountStatusResponse> ConnectImapAccountAsync(long userId, ConnectImapAccountRequest request, CancellationToken ct = default);
    Task DisconnectAccountAsync(long userId, long? accountId = null, CancellationToken ct = default);
    Task<EmailFoldersResponse> GetFoldersAsync(long userId, long? accountId = null, CancellationToken ct = default);
    Task<EmailMessageListResponse> ListMessagesAsync(long userId, string folder, int page, int pageSize, string? query, long? accountId = null, CancellationToken ct = default);
    Task<EmailMessageDetailResponse?> GetMessageAsync(long userId, string folder, string messageId, bool markAsRead = true, long? accountId = null, CancellationToken ct = default);
    Task<(byte[] Content, string FileName, string ContentType)?> GetAttachmentAsync(long userId, string folder, string messageId, string attachmentId, long? accountId = null, CancellationToken ct = default);
    Task SendMessageAsync(long userId, SendEmailCommandRequest request, long? accountId = null, CancellationToken ct = default);
    Task<SaveDraftResponse> SaveDraftAsync(long userId, SaveDraftCommandRequest request, long? accountId = null, CancellationToken ct = default);
    Task UpdateFlagsAsync(long userId, string folder, string messageId, UpdateEmailFlagsRequest request, long? accountId = null, CancellationToken ct = default);
    Task MoveToTrashAsync(long userId, string folder, string messageId, long? accountId = null, CancellationToken ct = default);
    Task DeletePermanentlyAsync(long userId, string folder, string messageId, long? accountId = null, CancellationToken ct = default);
}

public interface IAiEmailDraftService
{
    Task<AiEmailStatusResponse> GetStatusAsync(CancellationToken ct = default);
    Task<AiDraftEmailResponse> GenerateDraftAsync(AiDraftEmailRequest request, string? defaultSenderName = null, CancellationToken ct = default);
}
