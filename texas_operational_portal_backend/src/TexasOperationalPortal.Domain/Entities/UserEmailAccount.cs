using System;

namespace TexasOperationalPortal.Domain.Entities;

public class UserEmailAccount
{
    public long Id { get; set; }
    public long UserId { get; set; }
    public string Provider { get; set; } = null!; // "Google" | "ImapSmtp"
    public string Preset { get; set; } = null!;   // "google_oauth" | "company_mail" | "gmail_app" | "custom"
    public string EmailAddress { get; set; } = null!;
    public string? DisplayName { get; set; }

    // Encrypted OAuth tokens (Option A: Google)
    public string? EncryptedAccessToken { get; set; }
    public string? EncryptedRefreshToken { get; set; }
    public DateTime? TokenExpiresAtUtc { get; set; }

    // IMAP / SMTP settings & encrypted password (Option B: Company Mail / App Password / Custom)
    public string? ImapHost { get; set; }
    public int? ImapPort { get; set; }
    public bool ImapUseSsl { get; set; } = true;
    public string? SmtpHost { get; set; }
    public int? SmtpPort { get; set; }
    public bool SmtpUseSsl { get; set; } = true;
    public string? EncryptedPassword { get; set; }

    public bool IsDefault { get; set; } = false;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public OperationalUser User { get; set; } = null!;
}
