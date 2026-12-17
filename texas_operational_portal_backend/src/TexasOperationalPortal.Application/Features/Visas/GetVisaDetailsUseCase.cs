using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Features.ViewHistory;
using TexasOperationalPortal.Contracts.Bookings;

namespace TexasOperationalPortal.Application.Features.Visas;

public sealed class GetVisaDetailsUseCase
{
    private readonly ISalesOperationsClient _salesClient;
    private readonly IViewHistoryService? _viewHistoryService;

    public GetVisaDetailsUseCase(ISalesOperationsClient salesClient, IViewHistoryService? viewHistoryService = null)
    {
        _salesClient = salesClient;
        _viewHistoryService = viewHistoryService;
    }

    public async Task<VisaApplicationDetailResponse?> ExecuteAsync(long id, CancellationToken ct)
    {
        var details = await _salesClient.GetVisaApplicationDetailsAsync(id, ct);
        if (details == null || _viewHistoryService == null)
        {
            return details;
        }

        var check = await _viewHistoryService.GetLatestPortalCheckAsync("Visa", id, ct);
        return details with
        {
            LastPortalCheckedAtUtc = check.LastCheckedAtUtc,
            LastPortalCheckedByName = check.LastCheckedByName,
            NextPortalCheckAtUtc = check.NextCheckAvailableAtUtc,
            CanLogGovtPortalCheck = check.CanCheckNow
        };
    }
}
