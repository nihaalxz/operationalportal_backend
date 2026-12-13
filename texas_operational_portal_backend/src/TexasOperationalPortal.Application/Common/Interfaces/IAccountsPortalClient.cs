using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Contracts.Auth;

namespace TexasOperationalPortal.Application.Common.Interfaces;

public interface IAccountsPortalClient
{
    Task<StaffSalaryWalletResponse?> GetStaffSalaryWalletAsync(
        long userId,
        string? email,
        int? month = null,
        int? year = null,
        string? type = null,
        CancellationToken ct = default);
}
