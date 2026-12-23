using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Application.Features.VisaAgent;

public interface IInternalVisaStatusProjectionService
{
    Task<InternalVisaStatusProjectionDto> GetVisaStatusProjectionAsync(long entityId, CancellationToken ct = default);

    Task<IReadOnlyList<InternalVisaStatusBatchItemDto>> GetVisaStatusBatchAsync(
        IReadOnlyCollection<long> entityIds,
        CancellationToken ct = default);
}
