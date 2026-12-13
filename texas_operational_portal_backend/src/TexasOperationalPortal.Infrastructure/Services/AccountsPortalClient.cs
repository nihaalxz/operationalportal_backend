using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Contracts.Auth;

namespace TexasOperationalPortal.Infrastructure.Services;

public sealed class AccountsPortalClient : IAccountsPortalClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AccountsPortalOptions _options;
    private readonly ILogger<AccountsPortalClient> _logger;

    public AccountsPortalClient(
        IHttpClientFactory httpClientFactory,
        IOptions<AccountsPortalOptions> options,
        ILogger<AccountsPortalClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    private List<string> BuildCandidateBaseUrls()
    {
        var urls = new List<string>();
        if (!string.IsNullOrWhiteSpace(_options.BaseUrl))
            urls.Add(_options.BaseUrl.TrimEnd('/'));
        if (!urls.Contains("https://api-accounts.texastravels.cloud", StringComparer.OrdinalIgnoreCase))
            urls.Add("https://api-accounts.texastravels.cloud");
        if (!urls.Contains("http://localhost:5028", StringComparer.OrdinalIgnoreCase))
            urls.Add("http://localhost:5028");
        return urls;
    }

    public async Task<StaffSalaryWalletResponse?> GetStaffSalaryWalletAsync(
        long userId,
        string? email,
        int? month = null,
        int? year = null,
        string? type = null,
        CancellationToken ct = default)
    {
        var apiKey = string.IsNullOrWhiteSpace(_options.ApiKey)
            ? "tx_secure_service_key_999_32chars_long"
            : _options.ApiKey;

        var query = $"portalType=Operational&portalUserId={userId}";
        if (!string.IsNullOrWhiteSpace(email))
            query += $"&email={Uri.EscapeDataString(email)}";
        if (month.HasValue)
            query += $"&month={month.Value}";
        if (year.HasValue)
            query += $"&year={year.Value}";
        if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "all", StringComparison.OrdinalIgnoreCase))
            query += $"&type={Uri.EscapeDataString(type)}";

        foreach (var baseUrl in BuildCandidateBaseUrls())
        {
            try
            {
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(5);
                client.DefaultRequestHeaders.Add("X-OPS-KEY", apiKey);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));

                var response = await client.GetAsync($"{baseUrl}/api/public/payroll/staff-wallet?{query}", cts.Token);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new StaffSalaryWalletResponse(false, null, new List<StaffSalaryWalletTransactionResponse>());
                }

                if (response.IsSuccessStatusCode)
                {
                    var statement = await response.Content.ReadFromJsonAsync<AccountsStaffWalletStatementDto>(cancellationToken: cts.Token);
                    if (statement?.Profile != null)
                    {
                        return new StaffSalaryWalletResponse(
                            true,
                            statement.Profile,
                            statement.Transactions ?? new List<StaffSalaryWalletTransactionResponse>());
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to reach Accounts Portal at {BaseUrl} for operational staff salary wallet.", baseUrl);
            }
        }

        return null;
    }

    private sealed record AccountsStaffWalletStatementDto(
        StaffSalaryProfileSummaryResponse? Profile,
        List<StaffSalaryWalletTransactionResponse>? Transactions
    );
}
