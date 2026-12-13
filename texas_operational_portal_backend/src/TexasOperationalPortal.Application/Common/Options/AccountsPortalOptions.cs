namespace TexasOperationalPortal.Application.Common.Options;

public sealed class AccountsPortalOptions
{
    public const string SectionName = "AccountsPortal";

    public string BaseUrl { get; set; } = "https://api-accounts.texastravels.cloud";
    public string ApiKey { get; set; } = "tx_secure_service_key_999_32chars_long";
}
