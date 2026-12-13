using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Interfaces.Email;
using TexasOperationalPortal.Contracts.Email;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.Email;

public sealed class EmailService : IEmailService
{
    private readonly IOperationalDbContext _db;
    private readonly IEmailCredentialProtector _protector;
    private readonly GmailApiEmailClient _gmailClient;
    private readonly ImapSmtpEmailClient _imapClient;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;

    public EmailService(
        IOperationalDbContext db,
        IEmailCredentialProtector protector,
        GmailApiEmailClient gmailClient,
        ImapSmtpEmailClient imapClient,
        IHttpClientFactory httpClientFactory,
        IConfiguration config)
    {
        _db = db;
        _protector = protector;
        _gmailClient = gmailClient;
        _imapClient = imapClient;
        _httpClientFactory = httpClientFactory;
        _config = config;
    }

    private CompanyMailDefaultsDto GetCompanyMailDefaults() => new(
        ImapHost: _config["EmailIntegration:CompanyMailDefaults:ImapHost"] ?? _config["Smtp:Server"] ?? "sales.texastravels.bh",
        ImapPort: int.TryParse(_config["EmailIntegration:CompanyMailDefaults:ImapPort"], out var ip) ? ip : 993,
        ImapUseSsl: !bool.TryParse(_config["EmailIntegration:CompanyMailDefaults:ImapUseSsl"], out var issl) || issl,
        SmtpHost: _config["EmailIntegration:CompanyMailDefaults:SmtpHost"] ?? _config["Smtp:Server"] ?? "sales.texastravels.bh",
        SmtpPort: int.TryParse(_config["EmailIntegration:CompanyMailDefaults:SmtpPort"], out var sp) ? sp : (int.TryParse(_config["Smtp:Port"], out var smtpP) ? smtpP : 465),
        SmtpUseSsl: !bool.TryParse(_config["EmailIntegration:CompanyMailDefaults:SmtpUseSsl"], out var sssl) || sssl
    );

    private bool IsGoogleOAuthConfigured() =>
        !string.IsNullOrWhiteSpace(_config["EmailIntegration:Google:ClientId"]) &&
        !string.IsNullOrWhiteSpace(_config["EmailIntegration:Google:ClientSecret"]);

    public async Task<EmailAccountStatusResponse> GetAccountStatusAsync(long userId, long? accountId = null, CancellationToken ct = default)
    {
        var accounts = await _db.UserEmailAccounts
            .AsNoTracking()
            .Where(x => x.UserId == userId && x.IsActive)
            .OrderByDescending(x => x.IsDefault)
            .ThenByDescending(x => x.UpdatedAt)
            .ThenByDescending(x => x.Id)
            .ToListAsync(ct);

        var active = accountId.HasValue
            ? accounts.FirstOrDefault(x => x.Id == accountId.Value) ?? accounts.FirstOrDefault()
            : accounts.FirstOrDefault();

        var accountDtos = accounts
            .Select(x => new ConnectedEmailAccountDto(
                Id: x.Id,
                Provider: x.Provider,
                Preset: x.Preset,
                EmailAddress: x.EmailAddress,
                DisplayName: x.DisplayName,
                IsDefault: x.IsDefault))
            .ToList();

        return new EmailAccountStatusResponse(
            IsConnected: active != null,
            Provider: active?.Provider,
            Preset: active?.Preset,
            EmailAddress: active?.EmailAddress,
            DisplayName: active?.DisplayName,
            GoogleOAuthConfigured: IsGoogleOAuthConfigured(),
            CompanyMailDefaults: GetCompanyMailDefaults(),
            ActiveAccountId: active?.Id,
            Accounts: accountDtos
        );
    }

    public async Task<EmailAccountStatusResponse> SetDefaultAccountAsync(long userId, long accountId, CancellationToken ct = default)
    {
        var accounts = await _db.UserEmailAccounts
            .Where(x => x.UserId == userId && x.IsActive)
            .ToListAsync(ct);

        var target = accounts.FirstOrDefault(x => x.Id == accountId)
            ?? throw new InvalidOperationException("Selected email account was not found.");

        foreach (var acc in accounts)
        {
            acc.IsDefault = acc.Id == accountId;
            if (acc.Id == accountId)
                acc.UpdatedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        return await GetAccountStatusAsync(userId, target.Id, ct);
    }

    public Task<GoogleOAuthStartResponse> StartGoogleOAuthAsync(long userId, string? frontendOrigin, CancellationToken ct = default)
    {
        if (!IsGoogleOAuthConfigured())
            throw new InvalidOperationException("Google OAuth is not configured on the server yet. Please use Gmail App Password or Company Mail, or configure EmailIntegration:Google:ClientId and ClientSecret.");

        var clientId = _config["EmailIntegration:Google:ClientId"]!;
        var redirectUri = _config["EmailIntegration:Google:RedirectUri"]
            ?? throw new InvalidOperationException("EmailIntegration:Google:RedirectUri is not configured.");

        var origin = !string.IsNullOrWhiteSpace(frontendOrigin)
            ? frontendOrigin.TrimEnd('/')
            : (_config["EmailIntegration:Google:FrontendReturnUrl"] ?? "http://localhost:8005");

        var statePayload = JsonSerializer.Serialize(new
        {
            uid = userId,
            origin,
            exp = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds()
        });
        var stateToken = SignState(statePayload);

        var scopes = string.Join(" ", new[]
        {
            "https://www.googleapis.com/auth/gmail.modify",
            "https://www.googleapis.com/auth/gmail.send",
            "https://www.googleapis.com/auth/userinfo.email",
            "https://www.googleapis.com/auth/userinfo.profile"
        });

        var authUrl = "https://accounts.google.com/o/oauth2/v2/auth"
            + $"?client_id={Uri.EscapeDataString(clientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}"
            + "&response_type=code"
            + $"&scope={Uri.EscapeDataString(scopes)}"
            + "&access_type=offline"
            + "&prompt=consent"
            + $"&state={Uri.EscapeDataString(stateToken)}";

        return Task.FromResult(new GoogleOAuthStartResponse(authUrl));
    }

    public async Task<string> HandleGoogleOAuthCallbackAsync(string code, string state, CancellationToken ct = default)
    {
        var (userId, frontendOrigin) = VerifyState(state);

        var clientId = _config["EmailIntegration:Google:ClientId"] ?? throw new InvalidOperationException("Google ClientId missing.");
        var clientSecret = _config["EmailIntegration:Google:ClientSecret"] ?? throw new InvalidOperationException("Google ClientSecret missing.");
        var redirectUri = _config["EmailIntegration:Google:RedirectUri"] ?? throw new InvalidOperationException("Google RedirectUri missing.");

        var http = _httpClientFactory.CreateClient();
        var tokenRes = await http.PostAsync(
            "https://oauth2.googleapis.com/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code"
            }),
            ct);

        if (!tokenRes.IsSuccessStatusCode)
        {
            var err = await tokenRes.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Google token exchange failed: {err}");
        }

        using var tokenDoc = JsonDocument.Parse(await tokenRes.Content.ReadAsStringAsync(ct));
        var accessToken = tokenDoc.RootElement.GetProperty("access_token").GetString() ?? "";
        var refreshToken = tokenDoc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        var expiresIn = tokenDoc.RootElement.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3500;

        var profileReq = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
        profileReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var profileRes = await http.SendAsync(profileReq, ct);
        profileRes.EnsureSuccessStatusCode();

        using var profileDoc = JsonDocument.Parse(await profileRes.Content.ReadAsStringAsync(ct));
        var email = (profileDoc.RootElement.GetProperty("email").GetString() ?? "").Trim();
        var name = profileDoc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : email;

        var userAccounts = await _db.UserEmailAccounts
            .Where(x => x.UserId == userId)
            .ToListAsync(ct);

        foreach (var acc in userAccounts)
            acc.IsDefault = false;

        var existing = userAccounts.FirstOrDefault(x => x.EmailAddress.Equals(email, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            existing = new UserEmailAccount { UserId = userId, CreatedAt = DateTime.UtcNow };
            _db.UserEmailAccounts.Add(existing);
        }

        existing.Provider = "Google";
        existing.Preset = "google_oauth";
        existing.EmailAddress = email;
        existing.DisplayName = name;
        existing.EncryptedAccessToken = _protector.Protect(accessToken);
        if (!string.IsNullOrWhiteSpace(refreshToken))
            existing.EncryptedRefreshToken = _protector.Protect(refreshToken);
        existing.TokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn);
        existing.EncryptedPassword = null;
        existing.ImapHost = null;
        existing.SmtpHost = null;
        existing.IsDefault = true;
        existing.IsActive = true;
        existing.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        return $"{frontendOrigin.TrimEnd('/')}/email?connected=google&accountId={existing.Id}";
    }

    public async Task<EmailAccountStatusResponse> ConnectImapAccountAsync(long userId, ConnectImapAccountRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.EmailAddress) || string.IsNullOrWhiteSpace(request.Password))
            throw new ArgumentException("Email address and password are required.");

        var preset = (request.Preset ?? "custom").Trim().ToLowerInvariant();
        var defaults = GetCompanyMailDefaults();

        string imapHost, smtpHost;
        int imapPort, smtpPort;
        bool imapSsl, smtpSsl;

        if (preset == "gmail_app")
        {
            imapHost = request.ImapHost ?? "imap.gmail.com";
            imapPort = request.ImapPort ?? 993;
            imapSsl = request.ImapUseSsl ?? true;
            smtpHost = request.SmtpHost ?? "smtp.gmail.com";
            smtpPort = request.SmtpPort ?? 465;
            smtpSsl = request.SmtpUseSsl ?? true;
        }
        else if (preset == "company_mail")
        {
            imapHost = !string.IsNullOrWhiteSpace(request.ImapHost) ? request.ImapHost.Trim() : defaults.ImapHost;
            imapPort = request.ImapPort ?? defaults.ImapPort;
            imapSsl = request.ImapUseSsl ?? defaults.ImapUseSsl;
            smtpHost = !string.IsNullOrWhiteSpace(request.SmtpHost) ? request.SmtpHost.Trim() : defaults.SmtpHost;
            smtpPort = request.SmtpPort ?? defaults.SmtpPort;
            smtpSsl = request.SmtpUseSsl ?? defaults.SmtpUseSsl;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.ImapHost) || string.IsNullOrWhiteSpace(request.SmtpHost))
                throw new ArgumentException("IMAP and SMTP server hosts are required for custom email setup.");

            imapHost = request.ImapHost.Trim();
            imapPort = request.ImapPort ?? 993;
            imapSsl = request.ImapUseSsl ?? true;
            smtpHost = request.SmtpHost.Trim();
            smtpPort = request.SmtpPort ?? 465;
            smtpSsl = request.SmtpUseSsl ?? true;
        }

        var candidate = new UserEmailAccount
        {
            UserId = userId,
            Provider = "ImapSmtp",
            Preset = preset,
            EmailAddress = request.EmailAddress.Trim(),
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? request.EmailAddress.Trim() : request.DisplayName.Trim(),
            ImapHost = imapHost,
            ImapPort = imapPort,
            ImapUseSsl = imapSsl,
            SmtpHost = smtpHost,
            SmtpPort = smtpPort,
            SmtpUseSsl = smtpSsl
        };

        await _imapClient.TestConnectionAsync(candidate, request.Password, ct);

        var userAccounts = await _db.UserEmailAccounts
            .Where(x => x.UserId == userId)
            .ToListAsync(ct);

        foreach (var acc in userAccounts)
            acc.IsDefault = false;

        var existing = userAccounts.FirstOrDefault(x => x.EmailAddress.Equals(candidate.EmailAddress, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            existing = new UserEmailAccount { UserId = userId, CreatedAt = DateTime.UtcNow };
            _db.UserEmailAccounts.Add(existing);
        }

        existing.Provider = candidate.Provider;
        existing.Preset = candidate.Preset;
        existing.EmailAddress = candidate.EmailAddress;
        existing.DisplayName = candidate.DisplayName;
        existing.ImapHost = candidate.ImapHost;
        existing.ImapPort = candidate.ImapPort;
        existing.ImapUseSsl = candidate.ImapUseSsl;
        existing.SmtpHost = candidate.SmtpHost;
        existing.SmtpPort = candidate.SmtpPort;
        existing.SmtpUseSsl = candidate.SmtpUseSsl;
        existing.EncryptedPassword = _protector.Protect(request.Password);
        existing.EncryptedAccessToken = null;
        existing.EncryptedRefreshToken = null;
        existing.TokenExpiresAtUtc = null;
        existing.IsDefault = true;
        existing.IsActive = true;
        existing.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        return await GetAccountStatusAsync(userId, existing.Id, ct);
    }

    public async Task DisconnectAccountAsync(long userId, long? accountId = null, CancellationToken ct = default)
    {
        var accounts = await _db.UserEmailAccounts
            .Where(x => x.UserId == userId)
            .OrderByDescending(x => x.IsDefault)
            .ThenByDescending(x => x.UpdatedAt)
            .ToListAsync(ct);

        var target = accountId.HasValue
            ? accounts.FirstOrDefault(x => x.Id == accountId.Value)
            : accounts.FirstOrDefault();

        if (target == null) return;

        var wasDefault = target.IsDefault;
        _db.UserEmailAccounts.Remove(target);

        if (wasDefault)
        {
            var next = accounts.FirstOrDefault(x => x.Id != target.Id);
            if (next != null) next.IsDefault = true;
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task<(UserEmailAccount Account, IEmailProviderClient Client)> ResolveOwnedAccountAsync(long userId, long? accountId, CancellationToken ct)
    {
        var query = _db.UserEmailAccounts.Where(x => x.UserId == userId && x.IsActive);

        var account = accountId.HasValue
            ? await query.FirstOrDefaultAsync(x => x.Id == accountId.Value, ct)
            : await query
                .OrderByDescending(x => x.IsDefault)
                .ThenByDescending(x => x.UpdatedAt)
                .ThenByDescending(x => x.Id)
                .FirstOrDefaultAsync(ct);

        if (account == null)
            throw new InvalidOperationException(accountId.HasValue
                ? "Selected email account was not found."
                : "No email account connected. Please connect your Gmail or Company Mail first.");

        IEmailProviderClient client = account.Provider == "Google" ? _gmailClient : _imapClient;
        return (account, client);
    }

    public async Task<EmailFoldersResponse> GetFoldersAsync(long userId, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        return await client.GetFoldersAsync(account, ct);
    }

    public async Task<EmailMessageListResponse> ListMessagesAsync(long userId, string folder, int page, int pageSize, string? query, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        return await client.ListMessagesAsync(account, folder, page, pageSize, query, ct);
    }

    public async Task<EmailMessageDetailResponse?> GetMessageAsync(long userId, string folder, string messageId, bool markAsRead = true, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        return await client.GetMessageAsync(account, folder, messageId, markAsRead, ct);
    }

    public async Task<(byte[] Content, string FileName, string ContentType)?> GetAttachmentAsync(long userId, string folder, string messageId, string attachmentId, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        return await client.GetAttachmentAsync(account, folder, messageId, attachmentId, ct);
    }

    public async Task SendMessageAsync(long userId, SendEmailCommandRequest request, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        await client.SendMessageAsync(account, request, ct);
    }

    public async Task<SaveDraftResponse> SaveDraftAsync(long userId, SaveDraftCommandRequest request, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        var draftId = await client.SaveDraftAsync(account, request, ct);
        return new SaveDraftResponse(draftId);
    }

    public async Task UpdateFlagsAsync(long userId, string folder, string messageId, UpdateEmailFlagsRequest request, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        await client.UpdateFlagsAsync(account, folder, messageId, request, ct);
    }

    public async Task MoveToTrashAsync(long userId, string folder, string messageId, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        await client.MoveToTrashAsync(account, folder, messageId, ct);
    }

    public async Task DeletePermanentlyAsync(long userId, string folder, string messageId, long? accountId = null, CancellationToken ct = default)
    {
        var (account, client) = await ResolveOwnedAccountAsync(userId, accountId, ct);
        await client.DeletePermanentlyAsync(account, folder, messageId, ct);
    }

    private string SignState(string payloadJson)
    {
        var secret = _config["Jwt:Key"] ?? "TexasPortalStateSigningFallbackSecret!";
        var payloadB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadJson));
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var sigB64 = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(payloadB64)));
        return $"{payloadB64}.{sigB64}";
    }

    private (long UserId, string Origin) VerifyState(string state)
    {
        var parts = (state ?? "").Split('.');
        if (parts.Length != 2) throw new InvalidOperationException("Invalid OAuth state.");

        var secret = _config["Jwt:Key"] ?? "TexasPortalStateSigningFallbackSecret!";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expectedSig = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(parts[0])));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedSig), Encoding.UTF8.GetBytes(parts[1])))
            throw new InvalidOperationException("OAuth state signature verification failed.");

        var json = Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]));
        using var doc = JsonDocument.Parse(json);
        var exp = doc.RootElement.GetProperty("exp").GetInt64();
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp)
            throw new InvalidOperationException("OAuth state expired. Please try connecting again.");

        var uid = doc.RootElement.GetProperty("uid").GetInt64();
        var origin = doc.RootElement.GetProperty("origin").GetString() ?? "http://localhost:8005";
        return (uid, origin);
    }
}
